using System;
using FileFormat.Core;

namespace FileFormat.Codecs.Snow.Tests;

/// <summary>Synthetic pictures for the Snow tests: a textured scene that drifts a little each frame.</summary>
internal static class SnowTestPictures {

  /// <summary>
  /// A picture in one of Snow's sample layouts whose content moves by a few pixels a frame, with
  /// smooth gradients, hard edges and a fine checker, so motion search, intra blocks and every
  /// wavelet band have something to do.
  /// </summary>
  internal static RawImage Moving(int width, int height, PixelFormat format, int frame) {
    var size = new RawImage { Width = width, Height = height, Format = format, PixelData = [] };
    var data = new byte[size.MinimumPixelDataLength];
    var image = new RawImage { Width = width, Height = height, Format = format, PixelData = data };

    var planes = format == PixelFormat.Gray8 ? 1 : 3;
    var at = 0;
    for (var plane = 0; plane < planes; ++plane) {
      var (pw, ph) = plane == 0 ? (width, height) : image.GetPlaneDimensions(plane);
      var scaleX = Math.Max(1, width / pw);
      var scaleY = Math.Max(1, height / ph);
      for (var y = 0; y < ph; ++y)
        for (var x = 0; x < pw; ++x) {
          var sx = x * scaleX - 3 * frame;
          var sy = y * scaleY - 2 * frame;
          int value = plane switch {
            0 => ((sx * 5 + sy * 3) & 0xFF) / 2 + (((sx >> 3) ^ (sy >> 3)) & 1) * 90 + ((x ^ y) & 1) * 9,
            1 => 128 + (int)(60 * Math.Sin(sx / 9.0)) - frame,
            _ => 128 + (int)(50 * Math.Cos(sy / 7.0)) + ((sx * sy) & 15),
          };
          data[at++] = (byte)Math.Clamp(value, 0, 255);
        }
    }

    return image;
  }
}
