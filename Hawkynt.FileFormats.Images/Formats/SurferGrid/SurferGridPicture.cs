using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.SurferGrid;

/// <summary>Shows a grid's values in grey and makes values of grey samples.</summary>
/// <remarks>
/// Whole numbers that fit a grey sample are shown as they are, 0 to 255 as eight bits and up to 65535 as sixteen.
/// Everything else is spread between the smallest and the largest value over sixteen bits. Nodes without data are
/// transparent.
/// </remarks>
internal static class SurferGridPicture {

  private const string _PREFIX = "Surfer.";

  /// <summary>How values become grey samples.</summary>
  private readonly record struct _Scale(bool IsEight, bool IsDirect, bool HasGaps, double Minimum, double Maximum) {

    public static _Scale Of(SurferGrid grid) {
      var minimum = double.PositiveInfinity;
      var maximum = double.NegativeInfinity;
      var gaps = false;
      var whole = true;
      foreach (var value in grid.Values)
        if (grid.IsNoData(value))
          gaps = true;
        else if (double.IsFinite(value)) {
          minimum = Math.Min(minimum, value);
          maximum = Math.Max(maximum, value);
          whole = whole && value == Math.Floor(value);
        } else
          whole = false;

      if (minimum > maximum)
        minimum = maximum = 0;

      var deep = maximum > 255 || grid.MaximumZ is > 255 and <= 65535;
      var direct = whole && minimum >= 0 && maximum <= 65535;
      return new(direct && !deep, direct, gaps, minimum, maximum);
    }

    public ushort Sample(double value) {
      if (this.IsDirect)
        return (ushort)value;

      if (double.IsInfinity(value))
        return value > 0 ? ushort.MaxValue : (ushort)0;

      // Halved first, so that the span of the largest doubles stays finite.
      var span = this.Maximum / 2 - this.Minimum / 2;
      return span > 0 ? (ushort)Math.Round((value / 2 - this.Minimum / 2) / span * 65535) : (ushort)0;
    }
  }

  /// <summary>The size and depth of a grid's picture.</summary>
  /// <param name="grid">The grid, or the start of one.</param>
  /// <remarks>Only the values say how deep the picture is; from the start of a file it is what the values so far need.</remarks>
  public static ImageInfo Describe(SurferGrid grid) {
    var scale = _Scale.Of(grid);
    var bits = scale.IsEight ? 8 : 16;
    return new(grid.Width, grid.Height, scale.HasGaps ? bits * 2 : bits, scale.HasGaps ? "GrayscaleAlpha" : "Grayscale", "None");
  }

  public static RawImage Draw(SurferGrid grid) {
    var values = grid.Values;
    if ((long)grid.Width * grid.Height != values.Length)
      throw new ArgumentException($"The grid holds {values.Length} values for {grid.Width}x{grid.Height} nodes.", nameof(grid));

    var scale = _Scale.Of(grid);
    var sampleSize = scale.IsEight ? 1 : 2;
    var stride = scale.HasGaps ? sampleSize * 2 : sampleSize;
    var pixels = new byte[checked(values.Length * stride)];
    for (int i = 0, at = 0; i < values.Length; ++i, at += stride) {
      if (grid.IsNoData(values[i]))
        continue;

      var sample = scale.Sample(values[i]);
      if (scale.IsEight)
        pixels[at] = (byte)sample;
      else
        BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(at), sample);

      if (scale.HasGaps)
        pixels.AsSpan(at + sampleSize, sampleSize).Fill(255);
    }

    return new() {
      Width = grid.Width,
      Height = grid.Height,
      Format = (scale.IsEight, scale.HasGaps) switch {
        (true, false) => PixelFormat.Gray8,
        (true, true) => PixelFormat.GrayAlpha16,
        (false, false) => PixelFormat.Gray16,
        _ => PixelFormat.GrayAlpha32,
      },
      PixelData = pixels,
      Metadata = new() {
        TextEntries = [.. grid.Placement.Select(static p => new TextMetadataEntry(_PREFIX + p.Name, p.Value.ToString("R", CultureInfo.InvariantCulture)))],
      },
    };
  }

  /// <summary>A picture's samples as values, and where a text entry placed them.</summary>
  /// <param name="Values">The grey samples, NaN where the picture is transparent.</param>
  /// <param name="MaximumZ">65535 where nothing else would show that the samples have sixteen bits.</param>
  /// <param name="Bounds">The bounds the picture carries, or a node for each unit.</param>
  /// <param name="Entries">All numbers the picture carries for a grid.</param>
  public readonly record struct Samples(double[] Values, double? MaximumZ, SurferGridBounds Bounds, IReadOnlyDictionary<string, double> Entries);

  /// <summary>Takes the grey samples of a picture.</summary>
  /// <remarks>Colours become grey. The files know nodes with and without data, so partly transparent pixels become opaque.</remarks>
  public static Samples Take(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A grid needs a picture of at least one pixel.", nameof(image));

    var deep = RawPixelFormats.Get(image.Format).ComponentBitDepth > 8 && !image.IsIndexed;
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
    var maximum = 0;
    for (int i = 0, at = 0; i < values.Length; ++i, at += stride) {
      if (alpha && gray[at + sampleSize] == 0 && (!deep || gray[at + 3] == 0)) {
        values[i] = double.NaN;
        continue;
      }

      var sample = deep ? BinaryPrimitives.ReadUInt16BigEndian(gray.AsSpan(at)) : gray[at];
      maximum = Math.Max(maximum, sample);
      values[i] = sample;
    }

    var entries = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
    foreach (var entry in image.Metadata?.TextEntries ?? [])
      if (entry.Keyword.StartsWith(_PREFIX, StringComparison.OrdinalIgnoreCase)
          && double.TryParse(entry.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
          && double.IsFinite(number))
        entries[entry.Keyword[_PREFIX.Length..]] = number;

    var bounds = entries.TryGetValue("XMin", out var left) && entries.TryGetValue("XMax", out var right)
                 && entries.TryGetValue("YMin", out var bottom) && entries.TryGetValue("YMax", out var top)
      ? new SurferGridBounds(left, right, bottom, top)
      : new(0, image.Width - 1, 0, image.Height - 1);
    return new(values, deep && maximum <= 255 ? 65535 : null, bounds, entries);
  }

  /// <summary>Puts values stored lowest row first into picture order, or back.</summary>
  public static void FlipRows(double[] values, int width) {
    for (int top = 0, bottom = values.Length - width; top < bottom; top += width, bottom -= width) {
      var upper = values.AsSpan(top, width);
      var lower = values.AsSpan(bottom, width);
      for (var i = 0; i < width; ++i)
        (upper[i], lower[i]) = (lower[i], upper[i]);
    }
  }
}
