using FileFormat.Core;

namespace FileFormat.Codecs.RealVideo34;

/// <summary>Turns an input picture into a macroblock-padded picture, repeating the last row and column.</summary>
internal static class Rv34EncoderInput {

  internal static Rv34Picture ToPicture(RawImage frame) {
    int width = frame.Width, height = frame.Height;
    int chromaWidth = (width + 1) >> 1, chromaHeight = (height + 1) >> 1;
    var planes = RawYuvPlanes.Subsampled(frame, PixelFormat.Yuv420P8, chromaWidth, chromaHeight);
    var picture = new Rv34Picture(width, height);
    _Copy(planes, 0, width, height, picture.Luma, picture.LumaOrigin, picture.LumaStride, picture.MbWidth * 16, picture.MbHeight * 16);
    var chroma = width * height;
    _Copy(planes, chroma, chromaWidth, chromaHeight, picture.Cb, picture.ChromaOrigin, picture.ChromaStride, picture.MbWidth * 8, picture.MbHeight * 8);
    _Copy(planes, chroma + chromaWidth * chromaHeight, chromaWidth, chromaHeight, picture.Cr, picture.ChromaOrigin, picture.ChromaStride, picture.MbWidth * 8, picture.MbHeight * 8);
    return picture;
  }

  private static void _Copy(byte[] source, int at, int width, int height, byte[] target, int origin, int stride, int paddedWidth, int paddedHeight) {
    for (var y = 0; y < paddedHeight; ++y) {
      var row = at + System.Math.Min(y, height - 1) * width;
      for (var x = 0; x < paddedWidth; ++x)
        target[origin + y * stride + x] = source[row + System.Math.Min(x, width - 1)];
    }
  }
}
