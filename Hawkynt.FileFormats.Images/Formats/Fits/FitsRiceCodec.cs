using System;
using System.IO;

namespace FileFormat.Fits;

/// <summary>The RICE_1 tile codec of the FITS tiled image compression convention.</summary>
/// <remarks>
/// Converted from CFITSIO's <c>ricecomp.c</c> (R. White, STScI; NASA licence, see
/// THIRD-PARTY-NOTICE.Cfitsio.txt). CFITSIO keeps three copies of each routine, one per pixel
/// width; they differ only in the width of the arithmetic and in the size of the split code, so
/// here one routine takes the width as a parameter. Pixels are differenced, the differences are
/// folded to non-negative values and each block of <c>blockSize</c> of them is Rice coded with the
/// split <c>fs</c> chosen from the block's mean; a block of zeros and a block too noisy to code
/// have their own escape codes.
/// </remarks>
internal static class FitsRiceCodec {

  /// <summary>Bits of the split code and the escape value for "no coding", by bytes a pixel.</summary>
  private static (int FsBits, int FsMax) _Parameters(int bytesPerPixel) => bytesPerPixel switch {
    1 => (3, 6),
    2 => (4, 14),
    4 => (5, 25),
    _ => throw new InvalidDataException($"RICE_1 supports 1, 2 or 4 bytes a pixel, not {bytesPerPixel}."),
  };

  /// <summary>Decodes one tile.</summary>
  /// <param name="input">The compressed bytes.</param>
  /// <param name="output">Receives the pixels: unsigned for one byte a pixel, sign-extended otherwise.</param>
  /// <param name="blockSize">Pixels a coding block (ZVAL1, usually 32).</param>
  /// <param name="bytesPerPixel">1, 2 or 4 (ZVAL2).</param>
  internal static void Decode(ReadOnlySpan<byte> input, Span<long> output, int blockSize, int bytesPerPixel) {
    var (fsBits, fsMax) = _Parameters(bytesPerPixel);
    if (blockSize < 1)
      throw new InvalidDataException("RICE_1 block size must be positive.");

    var bits = bytesPerPixel * 8;
    var mask = bits == 32 ? 0xFFFFFFFFu : (1u << bits) - 1;
    if (input.Length < bytesPerPixel)
      throw new InvalidDataException("RICE_1 tile is shorter than its first pixel.");

    // The first pixel is stored as it is, big-endian, and the first difference is then zero.
    var last = 0u;
    for (var i = 0; i < bytesPerPixel; ++i)
      last = last << 8 | input[i];

    var reader = new BitReader(input[bytesPerPixel..]);
    for (var i = 0; i < output.Length;) {
      var fs = reader.Read(fsBits) - 1;
      var end = Math.Min(i + blockSize, output.Length);
      if (fs < 0) {
        // Every difference in the block is zero.
        for (; i < end; ++i)
          output[i] = _Extend(last, bytesPerPixel);
      } else if (fs == fsMax) {
        // The differences are stored as they are, a full pixel width each.
        for (; i < end; ++i) {
          last = (_Unfold((uint)reader.Read(bits)) + last) & mask;
          output[i] = _Extend(last, bytesPerPixel);
        }
      } else if (fs > fsMax)
        throw new InvalidDataException($"RICE_1 split {fs} exceeds the maximum {fsMax}.");
      else {
        for (; i < end; ++i) {
          var top = reader.CountZeros();
          var low = fs == 0 ? 0u : (uint)reader.Read(fs);
          last = (_Unfold((uint)top << fs | low) + last) & mask;
          output[i] = _Extend(last, bytesPerPixel);
        }
      }
    }
  }

  /// <summary>Encodes one tile.</summary>
  /// <param name="pixels">The pixels; only the low <paramref name="bytesPerPixel"/> bytes of each are coded.</param>
  /// <param name="blockSize">Pixels a coding block.</param>
  /// <param name="bytesPerPixel">1, 2 or 4.</param>
  internal static byte[] Encode(ReadOnlySpan<long> pixels, int blockSize, int bytesPerPixel) {
    var (fsBits, fsMax) = _Parameters(bytesPerPixel);
    if (blockSize < 1)
      throw new ArgumentOutOfRangeException(nameof(blockSize));
    if (pixels.Length == 0)
      return [];

    var bits = bytesPerPixel * 8;
    var shift = 64 - bits;
    var writer = new BitWriter(pixels.Length * bytesPerPixel + pixels.Length / blockSize * 4 + 16);
    writer.Write((ulong)pixels[0], bits);

    var difference = new uint[blockSize];
    var last = pixels[0];
    for (var i = 0; i < pixels.Length; i += blockSize) {
      var count = Math.Min(blockSize, pixels.Length - i);

      // Differences wrap at the pixel width, as CFITSIO's narrow variables make them.
      var sum = 0.0;
      for (var j = 0; j < count; ++j) {
        var next = pixels[i + j];
        var delta = (next - last) << shift >> shift;
        difference[j] = (uint)(delta < 0 ? ~(delta << 1) : delta << 1);
        sum += difference[j];
        last = next;
      }

      var mean = (sum - count / 2 - 1) / count;
      if (mean < 0)
        mean = 0;
      var split = (ulong)mean >> 1;
      var fs = 0;
      for (; split > 0; ++fs)
        split >>= 1;

      if (fs >= fsMax) {
        writer.Write((ulong)(fsMax + 1), fsBits);
        for (var j = 0; j < count; ++j)
          writer.Write(difference[j], bits);
      } else if (fs == 0 && sum == 0)
        writer.Write(0, fsBits);
      else {
        writer.Write((ulong)(fs + 1), fsBits);
        var fsMask = (1u << fs) - 1;
        for (var j = 0; j < count; ++j) {
          var value = difference[j];
          writer.WriteZeros((int)(value >> fs));
          writer.Write(1, 1);
          if (fs > 0)
            writer.Write(value & fsMask, fs);
        }
      }
    }

    return writer.ToArray();
  }

  /// <summary>Undoes the folding of a signed difference onto the non-negative integers.</summary>
  private static uint _Unfold(uint value) => (value & 1) == 0 ? value >> 1 : ~(value >> 1);

  private static long _Extend(uint value, int bytesPerPixel) => bytesPerPixel switch {
    1 => value,
    2 => (short)value,
    _ => (int)value,
  };

  /// <summary>Reads bits most significant first; running off the end is an error.</summary>
  private ref struct BitReader(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private int _position;
    private ulong _buffer;
    private int _count;

    internal int Read(int bits) {
      while (this._count < bits) {
        if (this._position >= this._data.Length)
          throw new InvalidDataException("RICE_1 tile ends before its last pixel.");
        this._buffer = this._buffer << 8 | this._data[this._position++];
        this._count += 8;
      }

      this._count -= bits;
      return (int)(this._buffer >> this._count & ((1UL << bits) - 1));
    }

    /// <summary>Counts zero bits up to and including the next one bit; returns the zeros.</summary>
    internal int CountZeros() {
      var zeros = 0;
      while (true) {
        if (this._count == 0) {
          if (this._position >= this._data.Length)
            throw new InvalidDataException("RICE_1 tile ends before its last pixel.");
          this._buffer = this._data[this._position++];
          this._count = 8;
        }

        --this._count;
        if ((this._buffer >> this._count & 1) != 0)
          return zeros;
        ++zeros;
      }
    }
  }

  /// <summary>Writes bits most significant first, padding the last byte with zeros.</summary>
  private sealed class BitWriter(int capacity) {
    private byte[] _bytes = new byte[Math.Max(capacity, 16)];
    private int _length;
    private ulong _buffer;
    private int _count;

    internal void Write(ulong value, int bits) {
      for (var remaining = bits; remaining > 0;) {
        var take = Math.Min(remaining, 32);
        remaining -= take;
        this._buffer = this._buffer << take | (value >> remaining & ((1UL << take) - 1));
        this._count += take;
        while (this._count >= 8) {
          this._count -= 8;
          this._Put((byte)(this._buffer >> this._count));
        }
      }
    }

    internal void WriteZeros(int count) {
      for (; count >= 32; count -= 32)
        this.Write(0, 32);
      if (count > 0)
        this.Write(0, count);
    }

    internal byte[] ToArray() {
      if (this._count > 0)
        this._Put((byte)(this._buffer << (8 - this._count)));
      this._count = 0;
      return this._bytes.AsSpan(0, this._length).ToArray();
    }

    private void _Put(byte value) {
      if (this._length == this._bytes.Length)
        Array.Resize(ref this._bytes, this._bytes.Length * 2);
      this._bytes[this._length++] = value;
    }
  }
}
