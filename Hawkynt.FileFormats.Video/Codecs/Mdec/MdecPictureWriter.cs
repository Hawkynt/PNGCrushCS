using System;
using System.Buffers.Binary;
using FileFormat.Codecs.Mpeg;

namespace FileFormat.Codecs.Mdec;

/// <summary>Writes a picture as bitstream version 2, see <c>SPEC.md</c>.</summary>
internal sealed class MdecPictureWriter {

  private const int _LARGEST_SCALE = 63;
  private const int _LARGEST_LEVEL = 511;
  private const int _CODEWORD_LEVELS = 64;

  /// <summary>DC 511 at the start of a macroblock marks the end of the picture, so no block states it.</summary>
  private const int _LARGEST_DC = 510;
  private const int _END_OF_PICTURE = 0x1FF;

  /// <summary>Codeword and length, sign bit left out, by run * 64 + level; length 0 where only an escape reaches.</summary>
  private static readonly (int Code, int Length)[] _Codewords = _BuildCodewords();

  private readonly int _width, _height, _columns, _rows;

  /// <summary>Per block its DC, and its AC coefficients in zigzag order, scaled so that a division by the quantiser scale gives the level.</summary>
  private readonly float[] _coefficients;

  internal MdecPictureWriter(int width, int height) {
    this._width = width;
    this._height = height;
    this._columns = (width + 15) / 16;
    this._rows = (height + 15) / 16;
    this._coefficients = new float[checked(this._columns * this._rows * MdecBitstream.BlocksPerMacroblock * 64)];
  }

  /// <summary>Codes a full-range 4:2:0 picture at the finest quantiser scale from <paramref name="finest"/> on that keeps to a size.</summary>
  /// <param name="pixels">Y, Cb and Cr behind each other.</param>
  /// <param name="finest">The smallest scale to use, 1 to 63.</param>
  /// <param name="limit">The size to keep to; a picture too busy for it is written at scale 63.</param>
  internal byte[] Write(ReadOnlySpan<byte> pixels, int finest, int limit) {
    this._Transform(pixels);
    int low = finest, high = _LARGEST_SCALE;
    while (low < high) {
      var middle = (low + high) / 2;
      if (this._Measure(middle).Bytes <= limit)
        high = middle;
      else
        low = middle + 1;
    }

    return this._Write(low);
  }

  private void _Transform(ReadOnlySpan<byte> pixels) {
    int chromaWidth = (this._width + 1) / 2, chromaHeight = (this._height + 1) / 2;
    var luma = pixels[..(this._width * this._height)];
    var cb = pixels.Slice(luma.Length, chromaWidth * chromaHeight);
    var cr = pixels.Slice(luma.Length + cb.Length, cb.Length);
    var at = 0;
    for (var column = 0; column < this._columns; ++column)
      for (var row = 0; row < this._rows; ++row) {
        this._TransformBlock(cr, chromaWidth, chromaHeight, column * 8, row * 8, ref at);
        this._TransformBlock(cb, chromaWidth, chromaHeight, column * 8, row * 8, ref at);
        for (var n = 0; n < 4; ++n)
          this._TransformBlock(luma, this._width, this._height, column * 16 + (n & 1) * 8, row * 16 + (n >> 1) * 8, ref at);
      }
  }

  /// <summary>Transforms the block at a position; beyond the picture its last column and row are repeated.</summary>
  private void _TransformBlock(ReadOnlySpan<byte> plane, int width, int height, int left, int top, ref int at) {
    Span<int> samples = stackalloc int[64];
    Span<double> transformed = stackalloc double[64];
    for (var y = 0; y < 8; ++y) {
      var line = plane.Slice(Math.Min(top + y, height - 1) * width, width);
      for (var x = 0; x < 8; ++x)
        samples[y * 8 + x] = line[Math.Min(left + x, width - 1)];
    }

    MpegForwardDct.Transform(samples, transformed);
    var target = this._coefficients.AsSpan(at, 64);
    target[0] = Math.Clamp((int)Math.Round((transformed[0] - 1024) / 2), -512, _LARGEST_DC);
    for (var i = 1; i < 64; ++i) {
      var raster = MpegQuantisation.ZigZagScan[i];
      target[i] = (float)(transformed[raster] * 8 / MpegQuantisation.DefaultIntraMatrix[raster]);
    }

    at += 64;
  }

  private static int _Level(float coefficient, int scale)
    => Math.Clamp((int)MathF.Round(coefficient / scale), -_LARGEST_LEVEL, _LARGEST_LEVEL);

  /// <summary>How many bytes the picture takes at a scale, and how many codes the motion decoder gets.</summary>
  private (int Bytes, int Codes) _Measure(int scale) {
    var bits = 10L;
    var codes = 0;
    for (var block = 0; block < this._coefficients.Length; block += 64) {
      bits += 12;
      codes += 2;
      var run = 0;
      for (var i = 1; i < 64; ++i) {
        var level = Math.Abs(_Level(this._coefficients[block + i], scale));
        if (level == 0) {
          ++run;
          continue;
        }

        var length = level < _CODEWORD_LEVELS ? _Codewords[run * _CODEWORD_LEVELS + level].Length : 0;
        bits += length == 0 ? 22 : length + 1;
        ++codes;
        run = 0;
      }
    }

    return (checked((int)((bits + 31) / 32 * 4 + MdecBitstream.HeaderLength)), codes);
  }

  private byte[] _Write(int scale) {
    var (bytes, codes) = this._Measure(scale);
    var output = new byte[bytes];
    // The size of the codes in words of thirty-two bits, up to the next multiple of thirty-two.
    BinaryPrimitives.WriteUInt16LittleEndian(output, (ushort)Math.Min(((codes + 1) / 2 + 31) & ~31, ushort.MaxValue & ~31));
    BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(2), MdecBitstream.Marker);
    BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(4), (ushort)scale);
    BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(6), 2);

    var writer = new WordWriter(output.AsSpan(MdecBitstream.HeaderLength));
    for (var block = 0; block < this._coefficients.Length; block += 64) {
      writer.Write((int)this._coefficients[block] & 0x3FF, 10);
      var run = 0;
      for (var i = 1; i < 64; ++i) {
        var level = _Level(this._coefficients[block + i], scale);
        if (level == 0) {
          ++run;
          continue;
        }

        var magnitude = Math.Abs(level);
        var (code, length) = magnitude < _CODEWORD_LEVELS ? _Codewords[run * _CODEWORD_LEVELS + magnitude] : default;
        if (length != 0)
          writer.Write((code << 1) | (level < 0 ? 1 : 0), length + 1);
        else {
          writer.Write((0b000001 << 6) | run, 12);
          writer.Write(level & 0x3FF, 10);
        }

        run = 0;
      }

      writer.Write(0b10, 2);
    }

    writer.Write(_END_OF_PICTURE, 10);
    writer.Finish();
    return output;
  }

  private static (int, int)[] _BuildCodewords() {
    var codewords = new (int, int)[64 * _CODEWORD_LEVELS];
    foreach (var (code, value) in MpegVlcTables.Coefficient.Entries) {
      if (value < 0)
        continue;
      var bits = code.Replace(" ", "");
      codewords[MpegVlcTables.RunOf(value) * _CODEWORD_LEVELS + MpegVlcTables.LevelOf(value)] = (Convert.ToInt32(bits, 2), bits.Length);
    }

    return codewords;
  }

  /// <summary>Puts bits, most significant first, into little-endian words of sixteen.</summary>
  private ref struct WordWriter(Span<byte> target) {
    private readonly Span<byte> _target = target;
    private uint _pending;
    private int _count, _at;

    internal void Write(int value, int length) {
      this._pending = (this._pending << length) | (uint)value;
      this._count += length;
      while (this._count >= 16) {
        this._count -= 16;
        BinaryPrimitives.WriteUInt16LittleEndian(this._target[this._at..], (ushort)(this._pending >> this._count));
        this._at += 2;
      }
    }

    internal void Finish() {
      if (this._count > 0)
        this.Write(0, 16 - this._count);
    }
  }
}
