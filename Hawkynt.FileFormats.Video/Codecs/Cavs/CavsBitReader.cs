using System.IO;

namespace FileFormat.Codecs.Cavs;

/// <summary>
/// A most-significant-bit-first reader over one picture's payload, reading zeros past its end.
/// </summary>
/// <remarks>
/// The zeros past the end are deliberate and match the decoder this one is converted from: FFmpeg
/// hands its bit reader a packet followed by zeroed padding, so a slice that runs out of data reads
/// zero bits rather than faulting, and its errors are raised by the syntax checks that follow. Reading
/// zeros keeps this decoder's diagnostics and its decoded pictures the same as that decoder's on
/// truncated input, and it can never read outside the buffer.
/// <para/>
/// A class rather than a struct, because the arithmetic decoder of AVS+ and the slice parser share
/// one reader and one position, as clause 8.4 describes them.
/// </remarks>
internal sealed class CavsBitReader {

  private byte[] _buffer = [];
  private int _length;
  private long _position;

  /// <summary>The bytes the reader currently walks.</summary>
  public byte[] Buffer => this._buffer;

  /// <summary>How many of <see cref="Buffer"/>'s bytes belong to the payload.</summary>
  public int Length => this._length;

  /// <summary>Whether <see cref="Buffer"/> is a payload with its Annex A pseudo start codes removed.</summary>
  public bool IsDeemulated { get; private set; }

  /// <summary>Bits consumed since the start of the buffer.</summary>
  public long Position {
    get => this._position;
    set => this._position = value;
  }

  /// <summary>Bits before the end of the payload; negative once reading has run past it.</summary>
  public long BitsLeft => (long)this._length * 8 - this._position;

  /// <summary>Points the reader at the start of <paramref name="length"/> bytes of <paramref name="buffer"/>.</summary>
  public void Reset(byte[] buffer, int length, bool deemulated) {
    this._buffer = buffer;
    this._length = length;
    this._position = 0;
    this.IsDeemulated = deemulated;
  }

  /// <summary>The byte at <paramref name="index"/>, or zero past the payload.</summary>
  public int ByteAt(long index) => index >= 0 && index < this._length ? this._buffer[index] : 0;

  /// <summary>Reads one bit.</summary>
  public int ReadBit() {
    var position = this._position++;
    return (this.ByteAt(position >> 3) >> (7 - (int)(position & 7))) & 1;
  }

  /// <summary>Reads <paramref name="count"/> bits, at most 32, as an unsigned number.</summary>
  public uint ReadBits(int count) {
    var value = this.PeekBits(count);
    this._position += count;
    return value;
  }

  /// <summary>Reads <paramref name="count"/> bits, at most 31.</summary>
  public int Read(int count) => (int)this.ReadBits(count);

  /// <summary>The next <paramref name="count"/> bits, at most 32, without consuming them.</summary>
  public uint PeekBits(int count) {
    var value = 0UL;
    var position = this._position;
    var remaining = count;
    while (remaining > 0) {
      var bitInByte = (int)(position & 7);
      var take = System.Math.Min(8 - bitInByte, remaining);
      var bits = (this.ByteAt(position >> 3) >> (8 - bitInByte - take)) & ((1 << take) - 1);
      value = (value << take) | (uint)bits;
      position += take;
      remaining -= take;
    }

    return (uint)value;
  }

  /// <summary>Skips <paramref name="count"/> bits.</summary>
  public void Skip(long count) => this._position += count;

  /// <summary>Moves to the next byte boundary.</summary>
  public void AlignToByte() => this._position = (this._position + 7) & ~7L;

  /// <summary>
  /// Reads an unsigned exp-Golomb code the way FFmpeg's <c>get_ue_golomb</c> does: codes with more
  /// than twelve leading zeros are an error, not a large number.
  /// </summary>
  public int ReadUnsignedGolomb() {
    var zeros = this._LeadingZeros();
    if (zeros > 12) {
      this._position += System.Math.Min(32, 2 * zeros + 1);
      throw new InvalidDataException("Chinese AVS: an exp-Golomb code is longer than this decoder's 25-bit limit.");
    }

    this._position += zeros + 1;
    return (int)((1u << zeros) - 1 + (zeros == 0 ? 0 : this.ReadBits(zeros)));
  }

  /// <summary>Reads a signed exp-Golomb code (clause 5.8.2.3); any length up to 32 bits.</summary>
  public int ReadSignedGolomb() {
    var zeros = this._LeadingZeros();
    if (zeros > 31)
      throw new InvalidDataException("Chinese AVS: a signed exp-Golomb code has no terminating one bit.");

    this._position += zeros + 1;
    var codeNumber = (1L << zeros) - 1 + (zeros == 0 ? 0 : this.ReadBits(zeros));
    return (codeNumber & 1) != 0 ? (int)((codeNumber + 1) >> 1) : -(int)(codeNumber >> 1);
  }

  /// <summary>Counts the zero bits before the next one bit, looking no further than 32 bits.</summary>
  private int _LeadingZeros() {
    var zeros = 0;
    var position = this._position;
    while (zeros < 32 && ((this.ByteAt(position >> 3) >> (7 - (int)(position & 7))) & 1) == 0) {
      ++zeros;
      ++position;
    }

    return zeros;
  }
}
