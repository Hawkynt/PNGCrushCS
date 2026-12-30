using System;
using System.Linq;

namespace FileFormat.JpegXs;

/// <summary>Writes JPEG XS pictures.</summary>
/// <remarks>
/// A picture that a codestream describes completely is written as a bare one, which every decoder
/// opens. Alpha, a colour description or metadata need the <c>.jxs</c> boxes around it.
/// </remarks>
public static class JpegXsWriter {

  /// <summary>The largest width or height of the coded grid.</summary>
  public const int MaxDimension = 0xFFFF;

  public static byte[] ToBytes(JpegXsFile file) {
    _Check(file);
    var bayer = file.ColorModel == JpegXsColorModel.Bayer;
    var transform = file.ColorModel switch {
      JpegXsColorModel.Rgb => JpegXsColorTransform.Reversible,
      JpegXsColorModel.Bayer => JpegXsColorTransform.StarTetrix,
      _ => JpegXsColorTransform.None,
    };
    var codestream = JpegXsEncoder.Encode(
      file.Planes, file.Components, bayer ? file.Width / 2 : file.Width, bayer ? file.Height / 2 : file.Height,
      transform, file.BayerPattern, file.BitsPerPixel * (bayer ? 4 : 1), file.Comments ?? []);
    return _NeedsBoxes(file) ? JpegXsBoxes.Write(codestream, file) : codestream;
  }

  private static bool _NeedsBoxes(JpegXsFile file)
    => file.HasAlpha || file.Exif != null || file.Xmp != null || file.OtherBoxes is { Count: > 0 }
      || file.ColorInfo != null && !(file.ColorModel == JpegXsColorModel.YCbCr && file.ColorInfo == JpegXsReader.DefaultYCbCr);

  private static void _Check(JpegXsFile file) {
    var components = file.Components;
    if (components == null || file.Planes == null || components.Length != file.Planes.Length)
      throw new ArgumentException("A JPEG XS picture needs a plane for every component.", nameof(file));

    var expected = file.ColorModel switch { JpegXsColorModel.Gray => 1, JpegXsColorModel.Bayer => 4, _ => 3 };
    if (components.Length != expected && !(expected == 3 && components.Length == 4))
      throw new ArgumentException($"A {file.ColorModel} JPEG XS picture does not have {components.Length} components.", nameof(file));

    var bayer = file.ColorModel == JpegXsColorModel.Bayer;
    int width = file.Width, height = file.Height;
    if (bayer) {
      if (file.BayerPattern == null || (width & 1) != 0 || (height & 1) != 0)
        throw new ArgumentException($"A JPEG XS mosaic of {width}x{height} needs a Bayer pattern and even sides.", nameof(file));
      width /= 2;
      height /= 2;
    }

    if (width is < 1 or > MaxDimension || height is < 1 or > MaxDimension)
      throw new ArgumentException($"JPEG XS stores 1 to {MaxDimension} samples across and down, not {width}x{height}.", nameof(file));

    // The wavelet halves every line at least once, and the lines of a picture with halved colour rows too.
    var chromaShape = components.Length > 1 ? components[1] : new(8);
    if (width < 2 * chromaShape.SubsamplingX || chromaShape.SubsamplingY > 1 && height < 4)
      throw new ArgumentException($"A picture of {width}x{height} is too small for JPEG XS, which needs two columns of every component.", nameof(file));

    for (var i = 0; i < components.Length; ++i) {
      var (depth, sx, sy) = components[i];
      if (depth is < 8 or > 16 || depth != components[0].BitDepth)
        throw new ArgumentException($"JPEG XS component {i} has {depth} bits: the writer needs one depth of 8 to 16 for all.", nameof(file));
      var chroma = file.ColorModel == JpegXsColorModel.YCbCr && i is 1 or 2;
      if (sx is not (1 or 2) || sy is not (1 or 2) || (sx, sy) != (1, 1) && !chroma || sy > sx || chroma && components[i] != components[1])
        throw new ArgumentException($"JPEG XS component {i} cannot be sub-sampled {sx}x{sy}.", nameof(file));
      if (width % sx != 0 || height % sy != 0)
        throw new ArgumentException($"A JPEG XS picture of {width}x{height} cannot be sub-sampled {sx}x{sy}.", nameof(file));

      var highest = (1 << depth) - 1;
      var plane = file.Planes[i];
      if (plane.Length != width / sx * (height / sy))
        throw new ArgumentException($"JPEG XS plane {i} has {plane.Length} samples instead of {width / sx * (height / sy)}.", nameof(file));
      if (depth < 16 && plane.AsSpan().ContainsAnyExceptInRange((ushort)0, (ushort)highest))
        throw new ArgumentException($"JPEG XS plane {i} has samples above {highest}.", nameof(file));
    }

    foreach (var (_, data) in file.Comments ?? [])
      if (data.Length > ushort.MaxValue - 4)
        throw new ArgumentException($"A JPEG XS comment holds {ushort.MaxValue - 4} bytes, not {data.Length}.", nameof(file));
    if (file.OtherBoxes?.Any(box => box.Type.Length != 4) == true)
      throw new ArgumentException("A JPEG XS box type has four characters.", nameof(file));
  }
}
