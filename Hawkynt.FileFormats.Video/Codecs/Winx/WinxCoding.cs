using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// What the WINX decoder and encoder share: the tile grid, the two coded tile modes and the code
/// book of signed deltas, as laid down in <c>Codecs/Winx/SPEC.md</c>.
/// </summary>
internal static class WinxCoding {

  internal static readonly CodecTag Tag = CodecTag.FromCharacters("WINX");

  internal const string CodecName = "Winnov WINX (WINX)";

  /// <summary>The edge of a tile, in pixels; both picture dimensions must be multiples of it.</summary>
  internal const int TileSize = 8;

  /// <summary>Tile mode 1: five raw bits behind an escape, deltas shifted by three.</summary>
  internal const int CoarseMode = 1;

  /// <summary>Tile mode 3: six raw bits behind an escape, deltas shifted by two.</summary>
  internal const int FineMode = 3;

  /// <summary>Tile mode 15: the picture ends and every remaining tile is skipped.</summary>
  internal const int EndMode = 15;

  /// <summary>The eight one-bits that announce a raw value instead of a delta.</summary>
  internal const uint EscapeCode = 0xFF;

  internal const int EscapeLength = 8;

  /// <summary>The widest picture the vendor decoder accepts; wider ones it refuses as a bad size.</summary>
  internal const int VendorMaximumWidth = 1280;

  /// <summary>The tallest picture the vendor decoder accepts.</summary>
  internal const int VendorMaximumHeight = 1024;

  /// <summary>An allocation ceiling for the decoder's picture memory: 16.7 million pixels, 32 MiB of samples.</summary>
  internal const long MaximumPixels = 16_777_216;

  /// <summary>
  /// The code word of every delta, indexed by delta plus seven, in stream order read
  /// least-significant-first: the vendor's tables give, by length, <c>0, 1, 3, 7, F, 1F, 3F, 7F</c>
  /// for zero and the positive magnitudes and <c>5, B, 17, 2F, 5F, BF, 17F</c> for the negative ones.
  /// </summary>
  internal static readonly (uint Code, int Length)[] DeltaCodes = [
    (0x17F, 9), (0xBF, 8), (0x5F, 7), (0x2F, 6), (0x17, 5), (0xB, 4), (0x5, 3),
    (0x0, 1),
    (0x1, 3), (0x3, 4), (0x7, 5), (0xF, 6), (0x1F, 7), (0x3F, 8), (0x7F, 9),
  ];

  /// <summary>The raw width behind an escape for a coded tile mode.</summary>
  internal static int RawBits(int mode) => mode == CoarseMode ? 5 : 6;

  /// <summary>The shift that puts a delta or a raw value onto the sample grid of a coded tile mode.</summary>
  internal static int Shift(int mode) => 8 - RawBits(mode);

  /// <summary>Refuses a geometry the tile grid cannot cover or this package will not allocate.</summary>
  internal static void ValidateGeometry(MediaStreamInfo stream, string verb) {
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException($"WINX can only {verb} a video stream.");

    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException(
        $"Video stream {stream.Index} states a picture size of {stream.Width}x{stream.Height}, which no frame can "
        + "be coded from or decoded into.");

    if (stream.Width % TileSize != 0 || stream.Height % TileSize != 0)
      throw new NotSupportedException(
        $"Video stream {stream.Index} states a picture size of {stream.Width}x{stream.Height}; WINX codes whole 8x8 "
        + "tiles and the vendor's codec neither writes nor decodes a picture whose sides are not multiples of eight.");

    if ((long)stream.Width * stream.Height > MaximumPixels)
      throw new NotSupportedException(
        $"Video stream {stream.Index} states a picture size of {stream.Width}x{stream.Height}, more than the "
        + $"{MaximumPixels} pixels this package allocates for a WINX picture.");
  }

  /// <summary>The packet's bits, read least-significant-first within each byte.</summary>
  internal ref struct BitReader(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private long _position;

    internal readonly long Remaining => (long)this._data.Length * 8 - this._position;

    /// <summary>The next <paramref name="count"/> bits without consuming them; bits past the end read as zero.</summary>
    internal readonly uint Peek(int count) {
      var value = 0u;
      for (var i = 0; i < count; ++i) {
        var absolute = this._position + i;
        var index = absolute >> 3;
        if (index < this._data.Length && ((this._data[(int)index] >> (int)(absolute & 7)) & 1) != 0)
          value |= 1u << i;
      }

      return value;
    }

    internal uint Read(int count, string what) {
      if (this.Remaining < count)
        throw new InvalidDataException($"A WINX packet runs out of bits while reading {what}.");

      var value = this.Peek(count);
      this._position += count;
      return value;
    }
  }

  /// <summary>Bits appended least-significant-first within each byte.</summary>
  internal sealed class BitWriter {
    private byte[] _data = new byte[256];

    internal long BitCount { get; private set; }

    internal void Write(uint value, int count) {
      for (var i = 0; i < count; ++i) {
        var byteIndex = (int)(this.BitCount >> 3);
        if (byteIndex >= this._data.Length)
          Array.Resize(ref this._data, this._data.Length * 2);
        if ((value & (1u << i)) != 0)
          this._data[byteIndex] |= (byte)(1 << (int)(this.BitCount & 7));
        ++this.BitCount;
      }
    }

    internal void Append(BitWriter other) {
      var bits = other.BitCount;
      for (long i = 0; i < bits; i += 16) {
        var count = (int)Math.Min(16, bits - i);
        var value = 0u;
        for (var j = 0; j < count; ++j) {
          var absolute = i + j;
          if (((other._data[(int)(absolute >> 3)] >> (int)(absolute & 7)) & 1) != 0)
            value |= 1u << j;
        }

        this.Write(value, count);
      }
    }

    /// <summary>Drops every bit after the first <paramref name="bitCount"/>.</summary>
    internal void Truncate(long bitCount) {
      for (var i = bitCount; i < this.BitCount; ++i)
        this._data[(int)(i >> 3)] &= (byte)~(1 << (int)(i & 7));
      this.BitCount = bitCount;
    }

    internal void Clear() {
      Array.Clear(this._data);
      this.BitCount = 0;
    }

    /// <summary>The bits written, zero-padded to <paramref name="alignment"/> bytes, then <paramref name="trailing"/> zero bytes.</summary>
    internal byte[] ToArray(int alignment, int trailing) {
      var bytes = (int)((this.BitCount + 7) >> 3);
      bytes = (bytes + alignment - 1) / alignment * alignment;
      var result = new byte[bytes + trailing];
      this._data.AsSpan(0, Math.Min(bytes, this._data.Length)).CopyTo(result);
      return result;
    }
  }
}
