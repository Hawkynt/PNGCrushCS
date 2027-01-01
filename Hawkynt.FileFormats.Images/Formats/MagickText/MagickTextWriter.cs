using System;
using System.Buffers;
using System.Globalization;
using System.Text;

namespace FileFormat.MagickText;

/// <summary>Writes ImageMagick's pixel enumeration as ImageMagick 7 does.</summary>
public static class MagickTextWriter {

  /// <summary>Full intensity of the 16 bits ImageMagick computes the last column from.</summary>
  private const double _FULL = ushort.MaxValue;

  /// <summary>What one step of 8 bits is in 16.</summary>
  private const double _STEP_OF_BYTE = 257;

  /// <exception cref="ArgumentException">There is no picture, or one does not have the samples its size needs.</exception>
  public static byte[] ToBytes(MagickTextFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Images.Count == 0)
      throw new ArgumentException("A pixel enumeration needs at least one picture.", nameof(file));

    var output = new ArrayBufferWriter<byte>();
    foreach (var image in file.Images) {
      image.Validate();
      _Write(output, image);
    }

    return output.WrittenSpan.ToArray();
  }

  private static void _Write(ArrayBufferWriter<byte> output, MagickTextImage image) {
    var depth = image.Depth <= 8 ? 8 : image.Depth <= 16 ? 16 : 32;
    var maximum = uint.MaxValue >> (32 - depth);
    var space = image.ColorSpace.ToString().ToLowerInvariant() + (image.HasAlpha ? "a" : "");
    var line = new StringBuilder();
    line.Append(CultureInfo.InvariantCulture, $"# ImageMagick pixel enumeration: {image.Width},{image.Height},{image.MetaChannels},{maximum},{space}\n");

    var channels = image.Channels;
    var colors = image.ColorChannels;
    var hexFormat = "X" + depth / 4;
    Span<uint> samples = stackalloc uint[channels];
    Span<double> full = stackalloc double[colors + 1];
    for (var i = 0; i < image.Samples.Length; i += channels) {
      for (var c = 0; c < channels; ++c)
        samples[c] = (uint)((Math.Min(image.Samples[i + c], image.Maximum) * (ulong)maximum + image.Maximum / 2) / image.Maximum);

      var pixel = i / channels;
      line.Append(CultureInfo.InvariantCulture, $"{pixel % image.Width},{pixel / image.Width}: (");
      for (var c = 0; c < channels; ++c)
        line.Append(c == 0 ? "" : ",").Append(samples[c]);

      // Grey stands three times in hexadecimal.
      line.Append(")  #");
      for (var c = 0; c < Math.Max(colors, 3); ++c)
        line.Append(samples[colors == 1 ? 0 : c].ToString(hexFormat, CultureInfo.InvariantCulture));
      if (image.HasAlpha)
        line.Append(samples[colors].ToString(hexFormat, CultureInfo.InvariantCulture));

      full[colors] = _FULL;
      for (var c = 0; c < colors + (image.HasAlpha ? 1 : 0); ++c)
        full[c] = samples[c] * (_FULL / maximum);

      line.Append("  ");
      _AppendColor(line, image.ColorSpace, space, full[..colors], image.HasAlpha ? full[colors] : null);
      line.Append('\n');
      if (line.Length > 1 << 15)
        _Flush(output, line);
    }

    _Flush(output, line);
  }

  private static void _Flush(ArrayBufferWriter<byte> output, StringBuilder text) {
    foreach (var chunk in text.GetChunks())
      Encoding.ASCII.GetBytes(chunk.Span, output);
    text.Clear();
  }

  /// <summary>Appends the name of a colour, or the colour in the notation ImageMagick derives from that of CSS.</summary>
  private static void _AppendColor(StringBuilder line, MagickTextColorSpace space, string spaceName, ReadOnlySpan<double> colors, double? alpha) {
    var isOfBytes = true;
    foreach (var color in colors)
      isOfBytes &= Math.Abs(Math.Round(color / _STEP_OF_BYTE) * _STEP_OF_BYTE - color) < 1e-6;

    if (isOfBytes && space is MagickTextColorSpace.Srgb or MagickTextColorSpace.Transparent && _Name(colors, alpha ?? _FULL) is { } name) {
      line.Append(name);
      return;
    }

    line.Append(spaceName).Append('(');
    for (var c = 0; c < colors.Length; ++c) {
      var (scale, offset, isPercent) = _Notation(space, c, isOfBytes);
      line.Append(c == 0 ? "" : ",");
      _AppendNumber(line, scale * (1 / _FULL) * (colors[c] - offset));
      line.Append(isPercent ? "%" : "");
    }

    if (alpha is { } opacity) {
      line.Append(',');
      _AppendNumber(line, 1 / _FULL * opacity);
    }

    line.Append(')');
  }

  private static string? _Name(ReadOnlySpan<double> colors, double alpha) {
    var rgb = 0U;
    foreach (var color in colors)
      rgb = rgb << 8 | (uint)Math.Round(color / _STEP_OF_BYTE);

    return alpha == _FULL ? MagickTextNames.Find(rgb) : alpha == 0 && rgb == 0 ? "none" : null;
  }

  /// <summary>How a sample is written: what full intensity is, where its zero is, and whether a percent sign follows.</summary>
  private static (double Scale, double Offset, bool IsPercent) _Notation(MagickTextColorSpace space, int channel, bool isOfBytes) => space switch {
    MagickTextColorSpace.Srgb or MagickTextColorSpace.Transparent or MagickTextColorSpace.Gray or MagickTextColorSpace.LinearGray
      or MagickTextColorSpace.Rgb or MagickTextColorSpace.ScRgb or MagickTextColorSpace.Adobe98 or MagickTextColorSpace.DisplayP3
      or MagickTextColorSpace.ProPhoto => isOfBytes ? (255, 0, false) : (100, 0, true),
    MagickTextColorSpace.Hcl or MagickTextColorSpace.Hclp or MagickTextColorSpace.Hsb or MagickTextColorSpace.Hsi
      or MagickTextColorSpace.Hsl or MagickTextColorSpace.Hsv => channel == 0 ? (360, 0, false) : (100, 0, true),
    MagickTextColorSpace.CieLab => channel == 0 ? (100, 0, false) : (255, _FULL / 2, false),
    MagickTextColorSpace.Oklab => channel switch { 0 => (100, 0, false), 1 => (255, _FULL / 2, false), _ => (255, 0, false) },
    MagickTextColorSpace.Lch or MagickTextColorSpace.LchAb or MagickTextColorSpace.LchUv
      => channel switch { 0 => (100, 0, false), 1 => (255, _FULL / 2, false), _ => (360, 0, false) },
    MagickTextColorSpace.Oklch => (channel == 2 ? 360 : 1, 0, false),
    MagickTextColorSpace.Xyz => (100, 0, false),
    _ => (255, 0, false),
  };

  /// <summary>Six digits, as <c>%g</c> of C prints them.</summary>
  private static void _AppendNumber(StringBuilder line, double value) => line.Append(value.ToString("G6", CultureInfo.InvariantCulture).Replace('E', 'e'));
}
