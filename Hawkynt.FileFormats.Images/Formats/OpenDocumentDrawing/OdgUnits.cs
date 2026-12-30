using System;
using System.Collections.Generic;
using System.Globalization;
using FileFormat.Core;
using FileFormat.Svg;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>Reads the values attributes hold. Lengths come out in hundredths of a millimetre.</summary>
internal static class OdgUnits {

  public const double PerInch = 2540;
  public const double PerPoint = PerInch / 72;
  public const double PerPixel = PerInch / 96;

  /// <summary>Splits a value into its number and its unit.</summary>
  private static bool _Split(string? value, out double number, out ReadOnlySpan<char> unit) {
    var text = value.AsSpan().Trim();
    var length = text.Length;
    while (length > 0 && (char.IsAsciiLetter(text[length - 1]) || text[length - 1] == '%'))
      --length;

    unit = text[length..];
    return double.TryParse(text[..length], NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
  }

  public static double? Length(string? value) => _Split(value, out var number, out var unit)
    ? unit switch {
      "" => number,
      "cm" => number * 1000,
      "mm" => number * 100,
      "in" or "inch" => number * PerInch,
      "pt" => number * PerPoint,
      "pc" => number * PerPoint * 12,
      "px" => number * PerPixel,
      "m" => number * 100_000,
      _ => null
    }
    : null;

  public static double Length(string? value, double otherwise) => Length(value) ?? otherwise;

  /// <summary>A share of one, written in percent.</summary>
  public static double? Percent(string? value) => _Split(value, out var number, out var unit) && unit is "%" ? number / 100 : null;

  public static double Percent(string? value, double otherwise) => Percent(value) ?? otherwise;

  public static double? Number(string? value) => _Split(value, out var number, out var unit) && unit is "" ? number : null;

  /// <summary>An angle in radians.</summary>
  /// <param name="value">The value.</param>
  /// <param name="bare">What a number without a unit counts, in radians.</param>
  public static double? Angle(string? value, double bare) => _Split(value, out var number, out var unit)
    ? number * unit switch {
      "deg" => Math.PI / 180,
      "grad" => Math.PI / 200,
      "rad" => 1,
      _ => bare
    }
    : null;

  public static Rgba32? Colour(string? value) => value != null && SvgColour.TryParse(value.Trim(), out var colour) ? colour with { A = 255 } : null;

  /// <summary>The numbers of a list parted by spaces or commas, as of a view box.</summary>
  public static double[] Numbers(string? value) {
    var numbers = new List<double>();
    foreach (var item in (value ?? "").Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)) {
      if (!double.TryParse(item, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
        break;

      numbers.Add(number);
    }

    return [.. numbers];
  }

  /// <summary>The same colour, let through by a share.</summary>
  public static Rgba32 WithOpacity(this Rgba32 colour, double share) => colour with { A = (byte)Math.Round(colour.A * Math.Clamp(share, 0, 1)) };
}
