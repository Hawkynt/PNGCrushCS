using System;
using System.IO;

namespace FileFormat.Avif.Codec;

/// <summary>Decodes the coded picture of an AVIF item and converts pictures to RGB.</summary>
internal static class Av1FrameDecoder {

  /// <summary>Decodes AV1 OBUs into RGB24 pixel data.</summary>
  public static (int Width, int Height, byte[] RgbData) Decode(byte[] av1Data, int offset, int length) {
    var result = DecodeToPlanes(av1Data, offset, length);
    return (result.Picture.Width, result.Picture.Height, ConvertToRgb(result));
  }

  /// <summary>Decodes AV1 OBUs and stops at the reconstructed YUV planes. Of several pictures, as a
  /// progressive item has them, the last and best one is returned.</summary>
  public static Av1DecodeResult DecodeToPlanes(byte[] av1Data, int offset, int length) {
    var pictures = new Av1Decoder().Decode(av1Data, offset, length);
    return pictures.Count > 0 ? pictures[^1] : throw new InvalidDataException("AV1: the data shows no picture.");
  }

  /// <summary>Converts the decoded planes to interleaved RGB24.</summary>
  /// <param name="colour">The matrix and range the container states; they win over the stream's own.</param>
  public static byte[] ConvertToRgb(Av1DecodeResult result, (Av1MatrixCoefficients Matrix, bool FullRange)? colour = null) {
    var seq = result.Sequence;
    var frame = result.Picture;
    var width = frame.Width;
    var height = frame.Height;
    var planes = frame.Planes;
    var strides = frame.Strides;
    var matrix = seq.MatrixCoefficients;
    var fullRange = colour?.FullRange ?? seq.ColorRange;
    // Green, blue and red planes cannot be subsampled, so an identity matrix is believed for 4:4:4 only.
    if (colour is { Matrix: not Av1MatrixCoefficients.Unspecified } stated
        && (stated.Matrix != Av1MatrixCoefficients.Identity || seq is { SubsamplingX: 0, SubsamplingY: 0 }))
      matrix = stated.Matrix;

    if (seq.MonoChrome)
      return Av1YuvToRgb.ConvertMonoToRgb(planes[0], strides[0], width, height, seq.BitDepth, fullRange);

    if (matrix == Av1MatrixCoefficients.Identity)
      return Av1YuvToRgb.ConvertIdentityToRgb(
        planes[0], strides[0], planes[1], strides[1], planes[2], strides[2],
        width, height, seq.BitDepth);

    if (seq.SubsamplingX != 0 && seq.SubsamplingY != 0)
      return Av1YuvToRgb.ConvertYuv420ToRgb(
        planes[0], strides[0], planes[1], strides[1], planes[2], strides[2],
        width, height, seq.BitDepth, matrix, fullRange);

    if (seq.SubsamplingX == 0 && seq.SubsamplingY == 0)
      return Av1YuvToRgb.ConvertYuv444ToRgb(
        planes[0], strides[0], planes[1], strides[1], planes[2], strides[2],
        width, height, seq.BitDepth, matrix, fullRange);

    // 4:2:2 has full vertical chroma resolution, so only the horizontal axis needs replicating.
    var chromaWidth = (width + 1) >> 1;
    var upsampledU = _RepeatHorizontally(planes[1], strides[1], chromaWidth, height, width);
    var upsampledV = _RepeatHorizontally(planes[2], strides[2], chromaWidth, height, width);
    return Av1YuvToRgb.ConvertYuv444ToRgb(
      planes[0], strides[0], upsampledU, width, upsampledV, width,
      width, height, seq.BitDepth, matrix, fullRange);
  }

  private static short[] _RepeatHorizontally(short[] source, int sourceStride, int sourceWidth, int height, int width) {
    var result = new short[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        result[y * width + x] = source[y * sourceStride + Math.Min(x >> 1, sourceWidth - 1)];
    return result;
  }
}
