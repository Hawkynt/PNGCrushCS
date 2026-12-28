using System;
using System.Globalization;
using System.Text;

namespace FileFormat.NetCdf;

/// <summary>A name with a text or some numbers, on a variable or on the whole file.</summary>
/// <param name="Name">What it is called.</param>
/// <param name="Type">What the values are stored as.</param>
/// <param name="Data">The values as the file has them, high byte first.</param>
public sealed record NetCdfAttribute(string Name, NetCdfType Type, byte[] Data) {

  /// <summary>Makes a text.</summary>
  public static NetCdfAttribute Of(string name, string text) => new(name, NetCdfType.Char, Encoding.UTF8.GetBytes(text));

  /// <summary>Makes numbers.</summary>
  public static NetCdfAttribute Of(string name, NetCdfType type, params ReadOnlySpan<double> values) => new(name, type, NetCdfNumbers.ToBytes(type, values));

  /// <summary>How many values there are; of a text, how many bytes.</summary>
  public int Count => this.Data.Length / NetCdfNumbers.SizeOf(this.Type);

  /// <summary>The text, or <c>null</c> where the values are numbers.</summary>
  public string? Text => this.Type == NetCdfType.Char ? Encoding.UTF8.GetString(this.Data).TrimEnd('\0') : null;

  /// <summary>The numbers; empty for a text.</summary>
  public double[] Numbers {
    get {
      if (this.Type == NetCdfType.Char)
        return [];

      var size = NetCdfNumbers.SizeOf(this.Type);
      var result = new double[this.Count];
      for (var i = 0; i < result.Length; ++i)
        result[i] = NetCdfNumbers.Read(this.Data.AsSpan(i * size), this.Type, false);

      return result;
    }
  }

  /// <summary>The first number, also where it is written as text, or <c>null</c>.</summary>
  public double? Number => this.Text is { } text
    ? TryParse(text, out var value) ? value : null
    : this.Numbers is [var first, ..] ? first : null;

  internal static bool TryParse(string text, out double value) => double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
