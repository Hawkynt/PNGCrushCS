using System;
using System.Collections.Generic;

namespace FileFormat.Jpeg;

/// <summary>Turns a lossless frame's component planes into a picture: colour model, upsampling, scaling.</summary>
/// <remarks>
/// <para>
/// Which colour space three components are in follows libjpeg-turbo's <c>default_decompress_parms</c>
/// for a lossless file: YCbCr when there is a JFIF segment or an Adobe segment with a transform
/// other than 0, RGB otherwise — with or without an Adobe segment saying transform 0, and whatever
/// the component identifiers. (A DCT file without markers is taken as YCbCr; a lossless one as RGB,
/// which is how lossless files are made.) libjpeg-turbo then refuses to convert lossless YCbCr to
/// RGB, and so does this: with no decoder to agree with, a conversion would be a guess.
/// </para>
/// <para>
/// A subsampled component is spread back by repeating its samples, which is all libjpeg does in
/// lossless mode: its smoothing upsamplers need DCT blocks.
/// </para>
/// </remarks>
internal static class JpegLosslessPicture {

  /// <summary>The picture of a lossless frame.</summary>
  /// <param name="planes">The decoded planes.</param>
  /// <param name="frame">The frame they came from.</param>
  /// <param name="segments">The file's APPn segments, which say what colour space three components are in.</param>
  /// <param name="scaleDenominator">1, 2, 4 or 8: the picture is box-filtered down by this much.</param>
  /// <param name="raw">The file, kept for a full-size decode.</param>
  public static JpegFile ToFile(JpegLosslessDecoder.Planes planes, JpegFrameHeader frame, IReadOnlyList<JpegMarkerSegment> segments, int scaleDenominator, byte[] raw) {
    var samples = ToSamples(planes, frame, segments, out var channels);
    var width = planes.Width;
    var height = planes.Height;
    var maximum = (1 << planes.Precision) - 1;

    var rgb = new byte[checked(width * height * 3)];
    for (var i = 0; i < width * height; ++i)
      for (var c = 0; c < 3; ++c)
        rgb[i * 3 + c] = _To8Bit(samples[i * channels + (channels == 1 ? 0 : c)], maximum);

    if (scaleDenominator > 1)
      return new() {
        Width = (width + scaleDenominator - 1) / scaleDenominator,
        Height = (height + scaleDenominator - 1) / scaleDenominator,
        IsGrayscale = channels == 1,
        RgbPixelData = _BoxReduce(rgb, width, height, scaleDenominator),
        Process = JpegCodingProcess.Lossless,
        LosslessPredictor = planes.Predictor,
        LosslessPointTransform = planes.PointTransform,
      };

    return new() {
      Width = width,
      Height = height,
      IsGrayscale = channels == 1,
      RgbPixelData = rgb,
      Samples = samples,
      SamplePrecision = planes.Precision,
      Process = JpegCodingProcess.Lossless,
      LosslessPredictor = planes.Predictor,
      LosslessPointTransform = planes.PointTransform,
      RawJpegBytes = raw,
    };
  }

  /// <summary>The picture's samples, channel-interleaved — one channel for grey, three for colour — at the frame's precision.</summary>
  /// <exception cref="NotSupportedException">The frame has a component count or a colour space this cannot turn into a picture.</exception>
  public static ushort[] ToSamples(JpegLosslessDecoder.Planes planes, JpegFrameHeader frame, IReadOnlyList<JpegMarkerSegment> segments, out int channels) {
    channels = planes.Samples.Length;
    if (channels is not (1 or 3))
      throw new NotSupportedException($"Lossless JPEG with {channels} components has no colour model this reader knows; one (grey) and three (RGB) are read.");

    var full = new ushort[channels][];
    for (var c = 0; c < channels; ++c)
      full[c] = _Upsample(planes, frame, c);

    var count = planes.Width * planes.Height;
    var maximum = (1 << planes.Precision) - 1;
    var samples = new ushort[checked(count * channels)];
    if (channels == 1) {
      for (var i = 0; i < count; ++i)
        samples[i] = Math.Min(full[0][i], (ushort)maximum);

      return samples;
    }

    if (!_IsYCbCr(segments)) {
      for (var i = 0; i < count; ++i)
        for (var c = 0; c < 3; ++c)
          samples[i * 3 + c] = Math.Min(full[c][i], (ushort)maximum);

      return samples;
    }

    throw new NotSupportedException("Lossless JPEG in YCbCr (a JFIF segment, or an Adobe segment with a transform other than 0) is not supported: libjpeg-turbo refuses to convert it as well, so there is nothing to check a conversion against.");
  }

  /// <summary>Every component's samples brought to eight bits, at their own size or upsampled to the picture's.</summary>
  /// <remarks>For a caller that applies its own colour model, as <see cref="JpegManagedDecoder.DecodeToPlanes"/> hands out.</remarks>
  public static byte[][] ToBytePlanes(JpegLosslessDecoder.Planes planes, JpegFrameHeader frame, bool upsample) {
    var maximum = (1 << planes.Precision) - 1;
    var result = new byte[planes.Samples.Length][];
    for (var c = 0; c < result.Length; ++c) {
      var source = upsample ? _Upsample(planes, frame, c) : planes.Samples[c];
      var plane = new byte[source.Length];
      for (var i = 0; i < plane.Length; ++i)
        plane[i] = _To8Bit(Math.Min(source[i], (ushort)maximum), maximum);

      result[c] = plane;
    }

    return result;
  }

  /// <summary>Whether three components are YCbCr: a JFIF segment says so, and so does an Adobe segment with transform 1 or anything but 0.</summary>
  private static bool _IsYCbCr(IReadOnlyList<JpegMarkerSegment> segments) {
    foreach (var segment in segments)
      if (segment.Marker == JpegMarker.APP0 && segment.Data.AsSpan().StartsWith("JFIF\0"u8))
        return true;

    foreach (var segment in segments)
      if (segment.Marker == JpegMarker.APP14 && segment.Data.Length >= 12 && segment.Data.AsSpan().StartsWith("Adobe"u8))
        return segment.Data[11] != 0;

    return false;
  }

  /// <summary>A component's plane at the picture's size, each sample repeated over the pixels it covers.</summary>
  private static ushort[] _Upsample(JpegLosslessDecoder.Planes planes, JpegFrameHeader frame, int component) {
    var source = planes.Samples[component];
    var sourceWidth = planes.PlaneWidths[component];
    var width = planes.Width;
    var height = planes.Height;
    if (sourceWidth == width && planes.PlaneHeights[component] == height)
      return source;

    var maxH = 1;
    var maxV = 1;
    foreach (var info in frame.Components) {
      maxH = Math.Max(maxH, (int)info.HSamplingFactor);
      maxV = Math.Max(maxV, (int)info.VSamplingFactor);
    }

    var h = frame.Components[component].HSamplingFactor;
    var v = frame.Components[component].VSamplingFactor;
    if (maxH % h != 0 || maxV % v != 0)
      throw new NotSupportedException($"Sampling factors {h}x{v} against {maxH}x{maxV} are not a whole ratio; libjpeg cannot upsample them either.");

    var hExpand = maxH / h;
    var vExpand = maxV / v;
    var result = new ushort[checked(width * height)];
    for (var y = 0; y < height; ++y) {
      var row = y / vExpand * sourceWidth;
      for (var x = 0; x < width; ++x)
        result[y * width + x] = source[row + x / hExpand];
    }

    return result;
  }

  /// <summary>A sample at the frame's precision brought to eight bits, rounded.</summary>
  private static byte _To8Bit(ushort sample, int maximum)
    => maximum == 255 ? (byte)sample : (byte)((sample * 255 + maximum / 2) / maximum);

  /// <summary>An RGB picture reduced by averaging each <paramref name="factor"/>-square of pixels, the last ones partial.</summary>
  private static byte[] _BoxReduce(byte[] rgb, int width, int height, int factor) {
    var outWidth = (width + factor - 1) / factor;
    var outHeight = (height + factor - 1) / factor;
    var result = new byte[outWidth * outHeight * 3];
    for (var oy = 0; oy < outHeight; ++oy)
      for (var ox = 0; ox < outWidth; ++ox)
        for (var c = 0; c < 3; ++c) {
          var sum = 0;
          var n = 0;
          for (var y = oy * factor; y < Math.Min(height, (oy + 1) * factor); ++y)
            for (var x = ox * factor; x < Math.Min(width, (ox + 1) * factor); ++x) {
              sum += rgb[(y * width + x) * 3 + c];
              ++n;
            }

          result[(oy * outWidth + ox) * 3 + c] = (byte)((sum + n / 2) / n);
        }

    return result;
  }
}
