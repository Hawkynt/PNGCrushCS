using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// The picture side of the Luna Lossless Video Codec: three sample planes padded to eight-sample
/// rows, a left-then-top difference on each, and the range coder over the lot.
/// </summary>
/// <remarks>
/// Written from <c>luna-codec-spec.md</c>. LR1A codes red, green and blue planes of the bottom-up
/// DIB rows; LY1A codes luma and both half-width chroma planes of the top-down YUY2 rows.
/// </remarks>
internal sealed class LunaFrameCoder {

  /// <summary>
  /// The most samples one frame may code, padding included — a 4096x4096 RGB frame stays inside it
  /// with room to spare, and the decode buffers at this size stay far from the allocation limit.
  /// </summary>
  internal const long MAX_SAMPLES = 1L << 26;

  private readonly int _width;
  private readonly int _height;
  private readonly bool _yuv;
  private readonly (int Offset, int Width, int Stride)[] _planes;

  private LunaFrameCoder(int width, int height, bool yuv) {
    this._width = width;
    this._height = height;
    this._yuv = yuv;

    var first = Stride(width);
    var chromaWidth = yuv ? (width + 1) / 2 : width;
    var chroma = Stride(chromaWidth);
    this._planes = [
      (0, width, first),
      (first * height, chromaWidth, chroma),
      (first * height + chroma * height, chromaWidth, chroma),
    ];
    this.SampleCount = (first + 2 * chroma) * height;
  }

  /// <summary>The number of sixteen-bit symbols a frame codes, padding included.</summary>
  public int SampleCount { get; }

  /// <summary>A plane row's length in samples: twice the width in bytes, rounded up to sixteen.</summary>
  internal static int Stride(int width) => (2 * width + 15) / 16 * 8;

  /// <summary>Checks a geometry and builds the coder for it; <paramref name="yuv"/> selects LY1A.</summary>
  public static LunaFrameCoder For(int width, int height, bool yuv, string codecName) {
    if (width <= 0 || height <= 0)
      throw new InvalidDataException($"{codecName} cannot code a {width}x{height} picture.");
    if (yuv && (width & 1) != 0)
      throw new NotSupportedException(
        $"{codecName} codes YUY2, whose sample pairs need an even width; {width} was given.");

    var luma = (long)Stride(width) * height;
    var chroma = (long)Stride(yuv ? (width + 1) / 2 : width) * height;
    if (luma + 2 * chroma > MAX_SAMPLES)
      throw new NotSupportedException(
        $"A {width}x{height} {codecName} frame codes {luma + 2 * chroma} samples, more than the {MAX_SAMPLES} this implementation allows.");

    return new(width, height, yuv);
  }

  /// <summary>
  /// Decodes one packet to <see cref="PixelFormat.Rgb24"/> (LR1A, top-down) or
  /// <see cref="PixelFormat.Yuv422P8"/> (LY1A).
  /// </summary>
  public RawImage Decode(ReadOnlySpan<byte> packet) {
    var symbols = new ushort[this.SampleCount];
    LunaRangeCoder.Decode(packet, symbols);
    foreach (var plane in this._planes)
      _Reconstruct(symbols.AsSpan(plane.Offset), plane.Width, plane.Stride, this._height);

    return this._yuv ? this._ToYuv422(symbols) : this._ToRgb24(symbols);
  }

  /// <summary>Codes one picture already in <see cref="PixelFormat.Rgb24"/> or <see cref="PixelFormat.Yuv422P8"/>.</summary>
  public byte[] Encode(RawImage picture) {
    var symbols = new ushort[this.SampleCount];
    if (this._yuv)
      this._FromYuv422(picture, symbols);
    else
      this._FromRgb24(picture, symbols);

    foreach (var plane in this._planes)
      _Predict(symbols.AsSpan(plane.Offset), plane.Width, plane.Stride, this._height);

    return LunaRangeCoder.Encode(symbols);
  }

  /// <summary>Left difference, then top difference of that, both negated as the format codes them.</summary>
  private static void _Predict(Span<ushort> plane, int width, int stride, int height) {
    // The top difference is taken between horizontal residuals, not samples, so each row's residual
    // is kept in a scratch row before the row itself is overwritten.
    var above = new ushort[width];
    var current = new ushort[width];
    for (var y = 0; y < height; ++y) {
      var row = plane.Slice(y * stride, width);
      current[0] = (ushort)-row[0];
      for (var x = 1; x < width; ++x)
        current[x] = (ushort)(row[x - 1] - row[x]);

      if (y == 0)
        for (var x = 0; x < width; ++x)
          row[x] = (ushort)-current[x];
      else
        for (var x = 0; x < width; ++x)
          row[x] = (ushort)(above[x] - current[x]);

      (above, current) = (current, above);
    }
  }

  /// <summary>Undoes <see cref="_Predict"/> in place.</summary>
  private static void _Reconstruct(Span<ushort> plane, int width, int stride, int height) {
    var horizontal = new ushort[width];
    for (var y = 0; y < height; ++y) {
      var row = plane.Slice(y * stride, width);
      if (y == 0)
        for (var x = 0; x < width; ++x)
          horizontal[x] = (ushort)-row[x];
      else
        for (var x = 0; x < width; ++x)
          horizontal[x] = (ushort)(horizontal[x] - row[x]);

      row[0] = (ushort)-horizontal[0];
      for (var x = 1; x < width; ++x)
        row[x] = (ushort)(row[x - 1] - horizontal[x]);
    }
  }

  private RawImage _ToRgb24(ushort[] symbols) {
    var output = new byte[checked(this._width * this._height * 3)];
    var stride = this._planes[0].Stride;
    for (var codedRow = 0; codedRow < this._height; ++codedRow) {
      var target = (this._height - 1 - codedRow) * this._width * 3;
      var source = codedRow * stride;
      for (var x = 0; x < this._width; ++x, target += 3) {
        output[target] = (byte)symbols[this._planes[0].Offset + source + x];
        output[target + 1] = (byte)symbols[this._planes[1].Offset + source + x];
        output[target + 2] = (byte)symbols[this._planes[2].Offset + source + x];
      }
    }

    return new() { Width = this._width, Height = this._height, Format = PixelFormat.Rgb24, PixelData = output };
  }

  private void _FromRgb24(RawImage picture, ushort[] symbols) {
    var pixels = picture.PixelData;
    var stride = this._planes[0].Stride;
    for (var codedRow = 0; codedRow < this._height; ++codedRow) {
      var source = (this._height - 1 - codedRow) * this._width * 3;
      var target = codedRow * stride;
      for (var x = 0; x < this._width; ++x, source += 3) {
        symbols[this._planes[0].Offset + target + x] = pixels[source];
        symbols[this._planes[1].Offset + target + x] = pixels[source + 1];
        symbols[this._planes[2].Offset + target + x] = pixels[source + 2];
      }
    }
  }

  private RawImage _ToYuv422(ushort[] symbols) {
    var chromaWidth = this._width / 2;
    var lumaLength = this._width * this._height;
    var chromaLength = chromaWidth * this._height;
    var output = new byte[checked(lumaLength + 2 * chromaLength)];
    for (var p = 0; p < 3; ++p) {
      var (offset, width, stride) = this._planes[p];
      var target = p == 0 ? 0 : lumaLength + (p - 1) * chromaLength;
      for (var y = 0; y < this._height; ++y)
        for (var x = 0; x < width; ++x)
          output[target + y * width + x] = (byte)symbols[offset + y * stride + x];
    }

    return new() { Width = this._width, Height = this._height, Format = PixelFormat.Yuv422P8, PixelData = output };
  }

  private void _FromYuv422(RawImage picture, ushort[] symbols) {
    for (var p = 0; p < 3; ++p) {
      var (offset, width, stride) = this._planes[p];
      var source = picture.GetPlaneData(p);
      for (var y = 0; y < this._height; ++y)
        for (var x = 0; x < width; ++x)
          symbols[offset + y * stride + x] = source[y * width + x];
    }
  }
}
