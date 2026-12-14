using System;

namespace FileFormat.Jpeg;

/// <summary>MSB-first bit reader with JPEG 0xFF/0x00 byte-stuffing and RST marker handling.</summary>
/// <remarks>
/// <para>
/// The reader keeps up to 64 bits in hand and tops them up a byte at a time to at least 57 whenever
/// a request would run short, so a symbol and its extra bits are almost always served from the
/// buffer without a call per byte. It used to fetch a byte whenever fewer than eight bits were left
/// and resolve codes through an eight-bit table, falling back to a bit at a time beyond that, which
/// made entropy decoding the slowest step of reading a photograph.
/// </para>
/// <para>
/// Reading ahead stops at a marker. From there on the buffer is filled with zero bits, as libjpeg
/// does, and the reader counts how many of the bits in hand are such padding: the stream is at its
/// end once only padding is left, not as soon as the read-ahead has met the marker — otherwise the
/// last symbols before every marker would be lost.
/// </para>
/// </remarks>
internal sealed class JpegBitReader {
  private readonly byte[] _data;
  private int _pos;
  private ulong _bitBuffer;
  private int _bitsLeft;
  private int _padBits;
  private bool _markerReached;

  public JpegBitReader(byte[] data, int offset) {
    this._data = data;
    this._pos = offset;
  }

  /// <summary>Where the read-ahead has got to in the data; the bits in hand were taken from before it.</summary>
  public int Position => this._pos;
  public int BitsLeft => this._bitsLeft;

  /// <summary>Whether every bit of entropy data before the marker that ends it has been used.</summary>
  public bool IsAtEnd => this._markerReached && this._bitsLeft <= this._padBits;

  public int ReadBits(int count) {
    if (count == 0)
      return 0;

    if (this._bitsLeft < count)
      this._Fill();

    this._Consume(count);
    return (int)(this._bitBuffer >> this._bitsLeft) & ((1 << count) - 1);
  }

  public int ReadBit() => ReadBits(1);

  /// <summary>Reads a signed value using JPEG's extend convention.</summary>
  public int Receive(int nbits) {
    if (nbits == 0)
      return 0;

    var value = ReadBits(nbits);
    return Extend(value, nbits);
  }

  /// <summary>JPEG extend function: if MSB is 0, value is negative.</summary>
  public static int Extend(int value, int nbits) {
    if (value < (1 << (nbits - 1)))
      value += (-1 << nbits) + 1;
    return value;
  }

  /// <summary>Decodes one Huffman symbol: the table's lookup for short codes, the code limits for long ones.</summary>
  /// <remarks>Past the end of the entropy data every symbol is 0, which ends a block and adds nothing to DC.</remarks>
  public int DecodeHuffman(JpegHuffmanTable table) {
    if (this._bitsLeft < 16)
      this._Fill();

    if (this.IsAtEnd)
      return 0;

    var lookup = table.LookupTable;
    if (lookup != null) {
      var entry = lookup[(int)(this._bitBuffer >> (this._bitsLeft - JpegHuffmanTable.LookupBits)) & ((1 << JpegHuffmanTable.LookupBits) - 1)];
      if (entry != 0) {
        this._Consume(entry >> 8);
        return entry & 0xFF;
      }
    }

    // A code longer than the lookup resolves: find its length from the largest code of each length.
    var maxCode = table.MaxCode;
    for (var len = 1; len <= 16; ++len) {
      var code = (int)(this._bitBuffer >> (this._bitsLeft - len)) & ((1 << len) - 1);
      if (code > maxCode[len])
        continue;

      this._Consume(len);
      var idx = code + table.ValOffset[len];
      return idx >= 0 && idx < table.Values.Length ? table.Values[idx] : 0;
    }

    this._Consume(16);
    return 0;
  }

  /// <summary>
  /// Decodes the AC coefficients <paramref name="start"/> to <paramref name="end"/> of a block in
  /// one go, as <see cref="JpegHuffmanDecoder.DecodeAcBlock"/> describes.
  /// </summary>
  /// <remarks>
  /// This is where a decode spends its time, so the symbol and the bits that follow it are both
  /// taken from one top-up of the buffer: a code is at most 16 bits and its value at most 15, and a
  /// top-up leaves at least 57.
  /// </remarks>
  public void DecodeAc(JpegHuffmanTable table, Span<short> coefficients, int start, int end) {
    var lookup = table.LookupTable;
    if (lookup == null) {
      this._DecodeAcSlowly(table, coefficients, start, end);
      return;
    }

    // The buffer is worked on in locals and written back before anything else can look at it.
    var buffer = this._bitBuffer;
    var bits = this._bitsLeft;
    for (var k = start; k <= end;) {
      if (bits < 32) {
        this._bitsLeft = bits;
        this._Fill();
        buffer = this._bitBuffer;
        bits = this._bitsLeft;
      }

      if (this._markerReached && bits <= this._padBits)
        break;

      int rs;
      var entry = lookup[(int)(buffer >> (bits - JpegHuffmanTable.LookupBits)) & ((1 << JpegHuffmanTable.LookupBits) - 1)];
      if (entry != 0) {
        bits -= entry >> 8;
        rs = entry & 0xFF;
      } else {
        this._bitsLeft = bits;
        rs = this.DecodeHuffman(table);
        bits = this._bitsLeft;
      }

      var r = rs >> 4;    // Run length of zeros
      var size = rs & 0x0F;  // Category (bit length)
      if (size == 0) {
        if (r != 15)
          break; // EOB: rest of block is zero

        k += 16; // ZRL: skip 16 zeros
        continue;
      }

      k += r;
      if (k > end)
        break;

      bits -= size;
      var value = (int)(buffer >> bits) & ((1 << size) - 1);
      coefficients[k] = (short)(value < 1 << (size - 1) ? value + (-1 << size) + 1 : value);
      ++k;
    }

    this._bitsLeft = bits;
  }

  /// <summary>Reads one block's AC coefficients from <paramref name="start"/> to <paramref name="end"/> and discards them.</summary>
  /// <remarks>
  /// For a component of which only the DC coefficient is used: in a baseline scan the AC codes sit
  /// between one DC and the next, so they have to be read, but there is no need to keep them.
  /// </remarks>
  public void SkipAc(JpegHuffmanTable table, int start, int end) {
    Span<short> discard = stackalloc short[64];
    this.DecodeAc(table, discard, start, end);
  }

  private void _DecodeAcSlowly(JpegHuffmanTable table, Span<short> coefficients, int start, int end) {
    for (var k = start; k <= end;) {
      var rs = this.DecodeHuffman(table);
      var r = rs >> 4;
      var size = rs & 0x0F;
      if (size == 0) {
        if (r != 15)
          return;

        k += 16;
        continue;
      }

      k += r;
      if (k > end)
        return;

      coefficients[k] = (short)this.Receive(size);
      ++k;
    }
  }

  /// <summary>Aligns reader to byte boundary (discards remaining bits in current byte).</summary>
  public void AlignToByte() {
    this._bitsLeft = 0;
    this._bitBuffer = 0;
    this._padBits = 0;
  }

  /// <summary>
  /// Steps over a restart marker if one is where it should be, and says whether it was.
  /// </summary>
  /// <remarks>
  /// This used to align to a byte boundary before looking, which threw away the bits still in hand
  /// whether or not a marker turned up. A restart interval only says how often a marker may appear,
  /// and two files in the corpus state one and carry no markers at all — so on every interval the
  /// reader lost its place in a stream that was running on perfectly well.
  /// <para/>
  /// Nothing is touched now unless a marker is really there. Where the bits are given back, the
  /// position is right as it stands: an encoder pads to a byte boundary before writing a marker, so
  /// the reader never has whole bytes of the next symbol in hand at that point. That was checked over
  /// restart intervals of 1, 2, 3, 5, 7 and 11 at both samplings, all of which decode identically to
  /// ImageMagick with or without a rewind.
  /// </remarks>
  public bool TryConsumeRestart(int expectedRstIndex) {
    var at = this._pos;

    // Fill bytes may sit between the entropy data and the marker.
    while (at < this._data.Length - 1 && this._data[at] == 0xFF && this._data[at + 1] == 0xFF)
      ++at;

    if (at >= this._data.Length - 1 || this._data[at] != 0xFF || !JpegMarker.IsRst(this._data[at + 1]))
      return false;

    this._pos = at + 2;
    this._bitsLeft = 0;
    this._bitBuffer = 0;
    this._padBits = 0;
    this._markerReached = false;
    return (this._data[at + 1] & 0x07) == (expectedRstIndex & 0x07);
  }

  /// <remarks>
  /// The padding count is not lowered when padding is used up: it only matters for <see cref="IsAtEnd"/>,
  /// and the bits in hand fall to or below it the moment the first padding bit is taken either way.
  /// </remarks>
  private void _Consume(int count) => this._bitsLeft -= count;

  /// <summary>Tops the buffer up to at least 57 bits: data while there is any, zeros after a marker.</summary>
  private void _Fill() {
    var data = this._data;
    while (this._bitsLeft <= 56) {
      int b;
      if (this._markerReached) {
        b = 0;
        this._padBits += 8;
      } else if (this._pos >= data.Length) {
        this._markerReached = true;
        continue;
      } else {
        b = data[this._pos];
        if (b == 0xFF) {
          if (this._pos + 1 >= data.Length) {
            this._markerReached = true;
            continue;
          }

          var next = data[this._pos + 1];
          if (next == 0x00)
            ++this._pos; // Byte-stuffing: skip stuffed zero
          else if (next != 0xFF) {
            // A marker ends the entropy data; the position stays on it for the caller to find.
            this._markerReached = true;
            continue;
          }
        }

        ++this._pos;
      }

      this._bitBuffer = (this._bitBuffer << 8) | (uint)b;
      this._bitsLeft += 8;
    }
  }
}
