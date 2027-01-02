using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.DatumShiftGrid;

/// <summary>Shows the values of a shift grid in grey and makes values of grey samples.</summary>
/// <remarks>
/// Whole numbers from 0 to 255 are shown as samples of eight bits, numbers that are 1/257 of a whole one as samples of
/// sixteen, which puts white at 255 in both. Formats with room for it have a sample of sixteen bits as a whole number
/// instead, one step to a sample. Everything else is spread between the smallest and the largest value.
/// Not-a-number stands for a node without data and is transparent.
/// </remarks>
internal static class DatumShiftPicture {

  /// <summary>The steps of a 16-bit sample in one step of an 8-bit sample.</summary>
  private const double _DEEP_STEPS = 257;

  /// <summary>One step of a 16-bit sample is a whole number.</summary>
  public const double WholeSteps = 1;

  private enum _Mode { Eight, Sixteen, Spread }

  /// <summary>How values become grey samples.</summary>
  private readonly record struct _Scale(_Mode Mode, bool HasGaps, double Minimum, double Maximum, double DeepSteps) {

    public int SampleSize => this.Mode == _Mode.Eight ? 1 : 2;

    public static _Scale Of(ReadOnlySpan<double> values, double deepSteps, bool isDeep) {
      var minimum = double.PositiveInfinity;
      var maximum = double.NegativeInfinity;
      var gaps = false;
      var eight = !isDeep;
      var sixteen = true;
      foreach (var value in values) {
        if (double.IsNaN(value)) {
          gaps = true;
          continue;
        }

        sixteen = sixteen && value >= 0 && value <= ushort.MaxValue / deepSteps && Math.Round(value * deepSteps) / deepSteps is var near && (value == near || value == (float)near);
        eight = eight && sixteen && value <= byte.MaxValue && value == Math.Floor(value);
        if (!double.IsFinite(value))
          continue;

        minimum = Math.Min(minimum, value);
        maximum = Math.Max(maximum, value);
      }

      if (minimum > maximum)
        minimum = maximum = 0;

      return new(eight ? _Mode.Eight : sixteen ? _Mode.Sixteen : _Mode.Spread, gaps, minimum, maximum, deepSteps);
    }

    public ushort Sample(double value) {
      switch (this.Mode) {
        case _Mode.Eight:
          return (ushort)value;
        case _Mode.Sixteen:
          return (ushort)Math.Round(value * this.DeepSteps);
      }

      if (double.IsInfinity(value))
        return value > 0 ? ushort.MaxValue : (ushort)0;

      // Halved first, so that the span of the largest doubles stays finite.
      var span = this.Maximum / 2 - this.Minimum / 2;
      return span > 0 ? (ushort)Math.Round((value / 2 - this.Minimum / 2) / span * ushort.MaxValue) : (ushort)0;
    }
  }

  /// <summary>The size and depth of a grid's picture, as far as the values at hand tell.</summary>
  /// <param name="width">Columns.</param>
  /// <param name="height">Rows.</param>
  /// <param name="values">The values, or the first of them.</param>
  /// <param name="pictures">How many pictures the file shows.</param>
  /// <param name="deepSteps">The steps of a 16-bit sample in one of an 8-bit sample: 257 or <see cref="WholeSteps"/>.</param>
  /// <param name="isDeep">Whether the file says that its samples have sixteen bits, however dark they are.</param>
  public static ImageInfo Describe(int width, int height, ReadOnlySpan<double> values, int pictures, double deepSteps = _DEEP_STEPS, bool isDeep = false) {
    var scale = _Scale.Of(values, deepSteps, isDeep);
    var bits = scale.SampleSize * 8;
    return new(width, height, scale.HasGaps ? bits * 2 : bits, scale.HasGaps ? "GrayscaleAlpha" : "Grayscale", "None", pictures);
  }

  /// <summary>Draws values, highest row first; the last two parameters are those of <see cref="Describe"/>.</summary>
  public static RawImage Draw(int width, int height, ReadOnlySpan<double> values, IEnumerable<(string Name, string Text)> entries, double deepSteps = _DEEP_STEPS, bool isDeep = false) {
    var scale = _Scale.Of(values, deepSteps, isDeep);
    var sampleSize = scale.SampleSize;
    var stride = scale.HasGaps ? sampleSize * 2 : sampleSize;
    var pixels = new byte[checked(values.Length * stride)];
    for (int i = 0, at = 0; i < values.Length; ++i, at += stride) {
      if (double.IsNaN(values[i]))
        continue;

      var sample = scale.Sample(values[i]);
      if (sampleSize == 1)
        pixels[at] = (byte)sample;
      else
        BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(at), sample);

      if (scale.HasGaps)
        pixels.AsSpan(at + sampleSize, sampleSize).Fill(255);
    }

    return new() {
      Width = width,
      Height = height,
      Format = (sampleSize, scale.HasGaps) switch {
        (1, false) => PixelFormat.Gray8,
        (1, true) => PixelFormat.GrayAlpha16,
        (_, false) => PixelFormat.Gray16,
        _ => PixelFormat.GrayAlpha32,
      },
      PixelData = pixels,
      Metadata = new() { TextEntries = [.. entries.Select(static e => new TextMetadataEntry(e.Name, e.Text))] },
    };
  }

  /// <summary>Takes a picture's grey samples as values, highest row first, with not-a-number where it is transparent.</summary>
  public static double[] Take(RawImage image, double deepSteps = _DEEP_STEPS) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A grid needs a picture of at least one pixel.", nameof(image));

    var deep = IsDeep(image);
    var alpha = image.HasAlpha;
    var gray = image.EnsureFormat((deep, alpha) switch {
      (false, false) => PixelFormat.Gray8,
      (false, true) => PixelFormat.GrayAlpha16,
      (true, false) => PixelFormat.Gray16,
      _ => PixelFormat.GrayAlpha32,
    }).PixelData;

    var sampleSize = deep ? 2 : 1;
    var stride = alpha ? sampleSize * 2 : sampleSize;
    var values = new double[checked(image.Width * image.Height)];
    for (int i = 0, at = 0; i < values.Length; ++i, at += stride)
      values[i] = alpha && !gray.AsSpan(at + sampleSize, sampleSize).ContainsAnyExcept((byte)0) ? double.NaN
        : deep ? BinaryPrimitives.ReadUInt16BigEndian(gray.AsSpan(at)) / deepSteps
        : gray[at];

    return values;
  }

  /// <summary>Whether a picture's samples have more than eight bits.</summary>
  public static bool IsDeep(RawImage image) => RawPixelFormats.Get(image.Format).ComponentBitDepth > 8 && !image.IsIndexed;

  /// <summary>The text entries of a picture whose names start with a prefix, by the rest of the name.</summary>
  public static IReadOnlyDictionary<string, string> Entries(RawImage image, string prefix) {
    var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var entry in image.Metadata?.TextEntries ?? [])
      if (entry.Keyword.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        entries[entry.Keyword[prefix.Length..]] = entry.Text;

    return entries;
  }

  /// <summary>A number among text entries, or <c>null</c>.</summary>
  public static double? Number(IReadOnlyDictionary<string, string> entries, string name)
    => entries.TryGetValue(name, out var text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
      ? number
      : null;

  /// <summary>A number as a text entry holds it.</summary>
  public static string Text(double number) => number.ToString("R", CultureInfo.InvariantCulture);

  /// <summary>Whether a net lies on the globe, by which grids without a signature are recognised.</summary>
  public static bool LiesOnGlobe(int width, int height, double south, double west, double latitudeStep, double longitudeStep)
    => _IsAngle(south, 90) && _IsAngle(west, 360)
       && latitudeStep is >= 1e-6 and <= 90 && longitudeStep is >= 1e-6 and <= 90
       && width >= 1 && height >= 1
       && south + (height - 1) * latitudeStep <= 90.01
       && (width - 1) * longitudeStep <= 360.01;

  /// <summary>Whether a number is an angle somebody would state, which the tiniest ones next to zero are not.</summary>
  private static bool _IsAngle(double value, double limit) => value == 0 || Math.Abs(value) is var size && size >= 1e-9 && size <= limit;

  /// <summary>The distance in degrees between the nodes of a picture that states none.</summary>
  public static double DefaultStep(int width, int height) => Math.Min(0.01, 90d / Math.Max(width, height));
}
