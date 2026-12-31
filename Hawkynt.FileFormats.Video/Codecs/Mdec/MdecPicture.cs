using System;
using System.IO;
using FileFormat.Codecs.Dv;
using FileFormat.Codecs.Mpeg;
using FileFormat.Core;

namespace FileFormat.Codecs.Mdec;

/// <summary>Reconstructs a picture out of the blocks an <see cref="MdecBitstream"/> holds.</summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/mdec.c</c> (LGPL-2.1-or-later); see
/// <c>THIRD-PARTY-NOTICE.txt</c>. The inverse transform is FFmpeg's <c>simple_idct</c>, so that
/// the samples can be compared one by one.
/// </remarks>
internal static class MdecPicture {

  /// <summary>Full-range BT.601 with chroma in the middle of its four luma samples, as the motion decoder converts it.</summary>
  internal static readonly RawImageColorInfo Color = new() {
    Range = RawColorRange.Full, Matrix = RawMatrixCoefficients.Bt601, ChromaLocation = RawChromaLocation.Center,
  };

  internal static RawImage Decode(ReadOnlySpan<byte> packet, int width, int height) {
    var stream = new MdecBitstream(packet, width, height);
    var columns = (width + 15) / 16;
    var rows = (height + 15) / 16;
    int lumaStride = columns * 16, chromaStride = columns * 8;
    var luma = new byte[lumaStride * rows * 16];
    var cb = new byte[chromaStride * rows * 8];
    var cr = new byte[chromaStride * rows * 8];

    Span<short> block = stackalloc short[64];
    for (var column = 0; column < columns; ++column)
      for (var row = 0; row < rows; ++row) {
        var chromaAt = row * 8 * chromaStride + column * 8;
        _ReadBlock(ref stream, block);
        DvInverseDct.Put(block, cr, chromaAt, chromaStride);
        _ReadBlock(ref stream, block);
        DvInverseDct.Put(block, cb, chromaAt, chromaStride);
        for (var n = 0; n < 4; ++n) {
          _ReadBlock(ref stream, block);
          DvInverseDct.Put(block, luma, (row * 16 + (n >> 1) * 8) * lumaStride + column * 16 + (n & 1) * 8, lumaStride);
        }
      }

    int chromaWidth = (width + 1) / 2, chromaHeight = (height + 1) / 2;
    var pixels = new byte[width * height + 2 * chromaWidth * chromaHeight];
    var target = pixels.AsSpan();
    _Crop(luma, lumaStride, width, height, target);
    _Crop(cb, chromaStride, chromaWidth, chromaHeight, target[(width * height)..]);
    _Crop(cr, chromaStride, chromaWidth, chromaHeight, target[(width * height + chromaWidth * chromaHeight)..]);
    return new() { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels, ColorInfo = Color };
  }

  private static void _ReadBlock(ref MdecBitstream stream, scoped Span<short> block) {
    block.Clear();
    var (scale, dc) = stream.ReadStart();
    block[0] = (short)(2 * dc + 1024);

    var position = 0;
    while (stream.TryReadCoefficient(out var run, out var level, out var escaped)) {
      position += run + 1;
      if (position > 63)
        throw new InvalidDataException("An MDEC block holds more than sixty-four coefficients.");
      // An escape that states zero takes a place and nothing else.
      if (level == 0)
        continue;

      var raster = MpegQuantisation.ZigZagScan[position];
      var value = (Math.Abs(level) * scale * MpegQuantisation.DefaultIntraMatrix[raster]) >> 3;
      // FFmpeg makes the value of an escape odd, as MPEG-1 has it, and leaves that of a codeword as it is.
      if (escaped)
        value = (value - 1) | 1;
      block[raster] = unchecked((short)(level < 0 ? -value : value));
    }
  }

  private static void _Crop(byte[] plane, int stride, int width, int height, Span<byte> target) {
    for (var y = 0; y < height; ++y)
      plane.AsSpan(y * stride, width).CopyTo(target[(y * width)..]);
  }
}
