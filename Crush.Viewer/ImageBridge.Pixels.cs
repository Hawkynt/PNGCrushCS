using System;
using FileFormat.Core;
using FileFormat.Dng;

namespace Crush.Viewer;

/// <summary>The toolkit-free half of the bridge: pixel layout conversions that need no backend.</summary>
/// <remarks>
/// Kept apart from <c>ToImage</c> so the test project and the benchmark tool can
/// compile it without the widget toolkit, the same way they compile the folder model.
/// </remarks>
internal static partial class ImageBridge {

  /// <summary>Develops a Bayer mosaic for display without changing the original sensor samples.</summary>
  /// <remarks>Reuse the in-memory DNG sensor renderer: with the camera's calibration when the frame carries one
  /// (MotionCam), otherwise neutral full-range.
  /// No DNG file is written; callers that export sensor data retain the original mosaic.</remarks>
  internal static RawImage DevelopForDisplay(RawImage source) {
    if (source.Format != PixelFormat.Cfa16)
      return source;
    // A MotionCam frame carries its camera calibration; develop it with that rather than neutrally.
    var calibrated = FileFormat.Mcraw.McrawRendering.ForDisplay(source);
    if (!ReferenceEquals(calibrated, source))
      return calibrated;
    if (source.CfaInfo == null || !source.HasEnoughPixelData)
      throw new InvalidOperationException("A CFA picture needs its Bayer phase, precision and complete samples.");
    return DngFile.ToRawImage(DngFile.FromRawImage(source));
  }

  /// <summary>Packs a picture into the toolkit's 0xAARRGGBB layout.</summary>
  /// <remarks>
  /// The layouts decoders hand out most — 24-bit RGB, 8-bit grey, 32-bit BGRA and RGBA — are packed
  /// straight from the decoder's buffer, row by row in parallel. Going through
  /// <see cref="RawImage.ToBgra32"/> first, as everything else still does, costs a second full-size
  /// copy, which for a camera picture is a hundred megabytes and a good share of the time it takes
  /// to show it.
  /// </remarks>
  internal static int[] ToArgb(RawImage source) {
    source = DevelopForDisplay(source);
    var width = source.Width;
    var height = source.Height;
    var argb = new int[width * height];
    var (pixels, layout) = source.Format switch {
      PixelFormat.Rgb24 => (source.PixelData, 0),
      PixelFormat.Gray8 => (source.PixelData, 1),
      PixelFormat.Rgba32 => (source.PixelData, 2),
      PixelFormat.Bgra32 => (source.PixelData, 3),
      _ => (source.ToBgra32(), 3),
    };

    System.Threading.Tasks.Parallel.For(0, height, y => {
      var row = y * width;
      switch (layout) {
        case 0:
          for (int x = 0, o = row * 3; x < width; ++x, o += 3)
            argb[row + x] = pixels[o + 2] | pixels[o + 1] << 8 | pixels[o] << 16 | 255 << 24;
          break;
        case 1:
          for (var x = 0; x < width; ++x) {
            var v = pixels[row + x];
            argb[row + x] = v | v << 8 | v << 16 | 255 << 24;
          }

          break;
        case 2:
          for (int x = 0, o = row * 4; x < width; ++x, o += 4)
            argb[row + x] = pixels[o + 2] | pixels[o + 1] << 8 | pixels[o] << 16 | pixels[o + 3] << 24;
          break;
        default:
          for (int x = 0, o = row * 4; x < width; ++x, o += 4)
            argb[row + x] = pixels[o] | pixels[o + 1] << 8 | pixels[o + 2] << 16 | pixels[o + 3] << 24;
          break;
      }
    });

    return argb;
  }

  /// <summary>
  /// Scales a picture into a square box without cropping it, centred on a transparent field.
  /// </summary>
  /// <remarks>
  /// This is a box filter over the source rectangle each destination pixel covers, not a sampler:
  /// a thumbnail is almost always a heavy reduction, and point sampling a 4000-pixel photograph down
  /// to 96 throws away so much that detailed images all collapse to the same noise.
  /// </remarks>
  internal static int[] ToThumbnailArgb(RawImage source, int edge) {
    source = DevelopForDisplay(source);
    var result = new int[edge * edge];
    if (source.Width < 1 || source.Height < 1)
      return result;

    var scale = Math.Min(edge / (double)source.Width, edge / (double)source.Height);
    var targetWidth = Math.Max(1, Math.Min(edge, (int)Math.Round(source.Width * scale)));
    var targetHeight = Math.Max(1, Math.Min(edge, (int)Math.Round(source.Height * scale)));
    var offsetX = (edge - targetWidth) / 2;
    var offsetY = (edge - targetHeight) / 2;

    var bgra = source.ToBgra32();
    var stride = source.Width * 4;

    for (var y = 0; y < targetHeight; ++y) {
      var sourceTop = y * source.Height / targetHeight;
      var sourceBottom = Math.Max(sourceTop + 1, (y + 1) * source.Height / targetHeight);
      for (var x = 0; x < targetWidth; ++x) {
        var sourceLeft = x * source.Width / targetWidth;
        var sourceRight = Math.Max(sourceLeft + 1, (x + 1) * source.Width / targetWidth);

        long b = 0, g = 0, r = 0, a = 0;
        var samples = 0;
        for (var sy = sourceTop; sy < sourceBottom; ++sy) {
          var row = sy * stride;
          for (var sx = sourceLeft; sx < sourceRight; ++sx) {
            var o = row + sx * 4;
            b += bgra[o];
            g += bgra[o + 1];
            r += bgra[o + 2];
            a += bgra[o + 3];
            ++samples;
          }
        }

        result[(offsetY + y) * edge + offsetX + x] =
          (int)(b / samples) | (int)(g / samples) << 8 | (int)(r / samples) << 16 | (int)(a / samples) << 24;
      }
    }

    return result;
  }
}
