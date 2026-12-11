using System;
using System.Threading.Tasks;
using FileFormat.CameraRaw;

namespace FileFormat.Dng;

/// <summary>Develops a DNG's raw image to sRGB, stage by stage as the specification orders it.</summary>
/// <remarks>
/// Stage 1 is the stored image (raw units, whole sensor), where OpcodeList1 applies. Stage 2 is the
/// active area with the black level taken off and the white level scaled to one, where OpcodeList2
/// applies — gain maps for lens shading live here. The white balance follows, then interpolation to
/// stage 3, where OpcodeList3 applies (lens distortion and vignetting), and finally the default crop,
/// the colour matrix and the sRGB curve.
/// </remarks>
internal static class DngRenderer {

  public static (int Width, int Height, byte[] Rgb) Render(DngRawInfo info) {
    var sensor = info.Sensor;
    var spp = sensor.Channels;
    int left = info.ActiveLeft, top = info.ActiveTop, width = info.ActiveWidth, height = info.ActiveHeight;

    // Stage 1 opcodes work on the stored samples over the whole sensor.
    float[]? stage1 = null;
    if (info.OpcodeList1.Length > 0) {
      var all = new float[sensor.Samples.Length];
      for (var i = 0; i < all.Length; ++i)
        all[i] = sensor.Samples[i];

      var image = new DngStageImage(all, sensor.Width, sensor.Height, spp);
      DngOpcodes.Apply(info.OpcodeList1, image);
      stage1 = image.Pixels;
    }

    // Stage 2: active area, black off, white to one.
    var stage2 = new float[width * height * spp];
    Parallel.For(0, height, y => {
      var sy = top + y;
      for (var x = 0; x < width; ++x) {
        var sx = left + x;
        for (var c = 0; c < spp; ++c) {
          var index = (sy * sensor.Width + sx) * spp + c;
          var value = stage1 != null ? stage1[index] : sensor.Samples[index];
          var black = spp == 1
            ? sensor.BlackWithDeltasAt(sx, sy)
            : sensor.BlackLevels.Length == spp ? sensor.BlackLevels[c] : sensor.BlackLevels.Length > 0 ? sensor.BlackLevels[0] : 0;
          var range = Math.Max(1f, sensor.WhiteLevel - black);
          stage2[(y * width + x) * spp + c] = (value - black) / range;
        }
      }
    });

    if (info.OpcodeList2.Length > 0) {
      var image = new DngStageImage(stage2, width, height, spp);
      DngOpcodes.Apply(info.OpcodeList2, image);
      (stage2, width, height) = (image.Pixels, image.Width, image.Height);
    }

    // White balance, then interpolation.
    var balance = sensor.WhiteBalance is { Length: >= 3 } wb && wb[1] > 0
      ? new[] { wb[0] / wb[1], 1f, wb[2] / wb[1] }
      : new[] { 1f, 1f, 1f };

    float[] rgb;
    if (spp == 1) {
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x)
          stage2[y * width + x] = Math.Max(0f, stage2[y * width + x]) * balance[Math.Clamp(sensor.ColorAt(left + x, top + y), 0, 2)];

      rgb = SensorRenderer.Demosaic(sensor, stage2, left, top, width, height);
    } else {
      rgb = new float[width * height * 3];
      for (var i = 0; i < width * height; ++i)
        for (var c = 0; c < 3; ++c)
          rgb[i * 3 + c] = Math.Max(0f, stage2[i * spp + Math.Min(c, spp - 1)]) * balance[c];
    }

    if (info.OpcodeList3.Length > 0) {
      var image = new DngStageImage(rgb, width, height, 3);
      DngOpcodes.Apply(info.OpcodeList3, image);
      (rgb, width, height) = (image.Pixels, image.Width, image.Height);
    }

    // Default crop, relative to the stage-3 image.
    var (cropLeft, cropTop, cropWidth, cropHeight) = _Crop(info, width, height);
    if (cropLeft != 0 || cropTop != 0 || cropWidth != width || cropHeight != height) {
      var cropped = new float[cropWidth * cropHeight * 3];
      for (var y = 0; y < cropHeight; ++y)
        Array.Copy(rgb, ((cropTop + y) * width + cropLeft) * 3, cropped, y * cropWidth * 3, cropWidth * 3);
      (rgb, width, height) = (cropped, cropWidth, cropHeight);
    }

    var matrix = sensor.ColorMatrix is { Length: >= 9 } m ? SensorRenderer.CameraToSrgb(m) : null;
    return (width, height, SensorRenderer.Encode(rgb, matrix));
  }

  /// <summary>The size <see cref="Render"/> produces, from the headers alone.</summary>
  public static (int Width, int Height) OutputSize(DngRawInfo info) {
    var (_, _, w, h) = _Crop(info, info.ActiveWidth, info.ActiveHeight);
    return (w, h);
  }

  private static (int Left, int Top, int Width, int Height) _Crop(DngRawInfo info, int width, int height) {
    var left = Math.Clamp((int)Math.Round(info.CropLeft), 0, Math.Max(0, width - 1));
    var top = Math.Clamp((int)Math.Round(info.CropTop), 0, Math.Max(0, height - 1));
    var cropWidth = Math.Clamp((int)Math.Round(info.CropWidth), 1, width - left);
    var cropHeight = Math.Clamp((int)Math.Round(info.CropHeight), 1, height - top);
    return (left, top, cropWidth, cropHeight);
  }
}
