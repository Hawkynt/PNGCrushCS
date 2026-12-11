using System;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Panasonic's first two RW2 encodings: RawFormat 1–4 (v4) and RawFormat 5 (v5).</summary>
/// <remarks>
/// Both read the strip through a 0x4000-byte window that the camera fills in two halves: the first
/// <c>split</c> bytes of each 0x4000-byte section of the file land at the window's end and the rest at
/// its start. RW2 files written with the raw-offset tag (0x118) split at 0x2008, the older .RAW files
/// at 0.
/// <para/>
/// v4 is a predictive code over groups of 14 pixels, read as bits from the end of each 16-byte block
/// backwards: the first value of each colour in a group is stored whole, the others as an 8-bit step
/// scaled by a 2-bit shift that every third pixel carries. v5 is plain bit packing, 10 pixels of 12
/// bits or 9 of 14 bits per 16 bytes.
/// <para/>
/// Sourcing: rung 1, converted from LibRaw's <c>pana_data</c> and <c>panasonic_load_raw</c>
/// (decoders_dcraw.cpp, LGPL-2.1), bit for bit, down to its handling of streams that run past the end
/// of a section.
/// </remarks>
internal static class PanasonicV4Decompressor {

  /// <summary>The section split RW2 files use.</summary>
  internal const int RawOffsetSplit = 0x2008;

  /// <summary>Bytes of the strip a v4 image needs: 16 for every 14 pixels, the groups running on across rows.</summary>
  internal static long V4Size(int width, int height) => ((long)width * height + 13) / 14 * 16;

  /// <summary>Bytes of the strip a v5 image needs: whole 16-byte blocks per row.</summary>
  internal static long V5Size(int width, int height, int bits) => ((long)width + _V5PixelsPerBlock(bits) - 1) / _V5PixelsPerBlock(bits) * 16 * height;

  /// <summary>Decodes a v4 strip.</summary>
  internal static ushort[] DecodeV4(byte[] data, int offset, int split, int width, int height) {
    if (offset < 0 || offset + V4Size(width, height) > data.Length)
      throw new InvalidDataException("The Panasonic v4 strip is truncated.");

    var output = new ushort[width * height];
    var reader = new SectionReader(data, offset, split);
    Span<int> prediction = stackalloc int[2];
    Span<int> nonZero = stackalloc int[2];
    var shift = 0;
    for (var row = 0; row < height; ++row) {
      var line = output.AsSpan(row * width, width);
      for (var col = 0; col < width; ++col) {
        var i = col % 14;
        if (i == 0)
          prediction[0] = prediction[1] = nonZero[0] = nonZero[1] = 0;
        if (i % 3 == 2)
          shift = 4 >> (3 - (int)reader.Bits(2));

        var parity = i & 1;
        if (nonZero[parity] != 0) {
          var step = (int)reader.Bits(8);
          if (step != 0) {
            var value = prediction[parity] - (0x80 << shift);
            if (value < 0 || shift == 4)
              value = (int)((uint)value & ~(~0u << shift));
            prediction[parity] = value + (step << shift);
          }
        } else if ((nonZero[parity] = (int)reader.Bits(8)) != 0 || i > 11)
          prediction[parity] = nonZero[parity] << 4 | (int)reader.Bits(4);

        line[col] = (ushort)prediction[col & 1];
      }
    }

    return output;
  }

  /// <summary>Decodes a v5 strip of 12 or 14 bits per sample.</summary>
  internal static ushort[] DecodeV5(byte[] data, int offset, int split, int width, int height, int bits) {
    if (bits is not (12 or 14))
      throw new InvalidDataException($"Panasonic v5 stores 12 or 14 bits per sample, not {bits}.");
    if (offset < 0 || offset + V5Size(width, height, bits) > data.Length)
      throw new InvalidDataException("The Panasonic v5 strip is truncated.");

    var output = new ushort[width * height];
    var reader = new SectionReader(data, offset, split);
    var perBlock = _V5PixelsPerBlock(bits);
    Span<byte> block = stackalloc byte[16];
    Span<ushort> pixels = stackalloc ushort[10];
    for (var row = 0; row < height; ++row) {
      var line = output.AsSpan(row * width, width);
      for (var col = 0; col < width; col += perBlock) {
        reader.Block(block);
        if (bits == 12)
          PanasonicBlocks.Unpack12(block, pixels);
        else
          PanasonicBlocks.Unpack14(block, pixels);

        pixels[..Math.Min(perBlock, width - col)].CopyTo(line[col..]);
      }
    }

    return output;
  }

  private static int _V5PixelsPerBlock(int bits) => bits == 12 ? 10 : 9;

  /// <summary>The 0x4000-byte window, refilled from the file in two halves whenever it runs out.</summary>
  private sealed class SectionReader(byte[] data, int position, int split) {
    private const int _SectionSize = 0x4000;
    private readonly byte[] _window = new byte[_SectionSize + 2];
    private int _position = position;
    private int _bitPosition;

    /// <summary>The next <paramref name="count"/> bits (1–8), walking each 16-byte block from its end.</summary>
    public uint Bits(int count) {
      if (this._bitPosition == 0)
        this._Refill();

      this._bitPosition = (this._bitPosition - count) & 0x1FFFF;
      var index = (this._bitPosition >> 3) ^ 0x3FF0;
      return (uint)((this._window[index] | this._window[index + 1] << 8) >> (this._bitPosition & 7)) & ~(~0u << count);
    }

    /// <summary>The next 16 bytes, in order.</summary>
    public void Block(Span<byte> block) {
      for (var i = 0; i < block.Length; ++i) {
        if (this._bitPosition == 0)
          this._Refill();

        block[i] = this._window[this._bitPosition++];
        this._bitPosition &= _SectionSize - 1;
      }
    }

    // A read past the end of the file leaves the window as it was, as fread does.
    private void _Refill() {
      this._Read(split, _SectionSize - split);
      this._Read(0, split);
    }

    private void _Read(int at, int count) {
      var available = Math.Clamp(data.Length - this._position, 0, count);
      data.AsSpan(this._position, available).CopyTo(this._window.AsSpan(at));
      this._position += available;
    }
  }
}

/// <summary>The fixed bit packings Panasonic stores in 16-byte blocks.</summary>
internal static class PanasonicBlocks {

  /// <summary>Ten 12-bit samples, least significant bits first.</summary>
  internal static void Unpack12(ReadOnlySpan<byte> b, Span<ushort> pixels) {
    for (var i = 0; i < 5; ++i) {
      var at = i * 3;
      pixels[i * 2] = (ushort)(((b[at + 1] & 0xF) << 8) + b[at]);
      pixels[i * 2 + 1] = (ushort)(16 * b[at + 2] + (b[at + 1] >> 4));
    }
  }

  /// <summary>Nine 14-bit samples, least significant bits first.</summary>
  internal static void Unpack14(ReadOnlySpan<byte> b, Span<ushort> pixels) {
    pixels[0] = (ushort)(b[0] + ((b[1] & 0x3F) << 8));
    pixels[1] = (ushort)((b[1] >> 6) + 4 * b[2] + ((b[3] & 0xF) << 10));
    pixels[2] = (ushort)((b[3] >> 4) + 16 * b[4] + ((b[5] & 3) << 12));
    pixels[3] = (ushort)(((b[5] & 0xFC) >> 2) + (b[6] << 6));
    pixels[4] = (ushort)(b[7] + ((b[8] & 0x3F) << 8));
    pixels[5] = (ushort)((b[8] >> 6) + 4 * b[9] + ((b[10] & 0xF) << 10));
    pixels[6] = (ushort)((b[10] >> 4) + 16 * b[11] + ((b[12] & 3) << 12));
    pixels[7] = (ushort)(((b[12] & 0xFC) >> 2) + (b[13] << 6));
    pixels[8] = (ushort)(b[14] + ((b[15] & 0x3F) << 8));
  }
}
