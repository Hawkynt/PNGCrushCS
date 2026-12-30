using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace FileFormat.Lottie;

/// <summary>Takes values out of JSON that is not always of the kind it should be.</summary>
internal static class LottieJson {

  /// <summary>Beyond this no length, time or colour means anything, and sums of them still keep their precision.</summary>
  private const double _Largest = 1e9;

  /// <summary>Animations are nested about four levels a group; this many are more than any editor makes.</summary>
  private const int _MaximumDepth = 512;

  public static JsonDocument Parse(ReadOnlyMemory<byte> data) {
    if (data.Span.StartsWith("\uFEFF"u8))
      data = data[3..];

    try {
      return JsonDocument.Parse(data, new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = _MaximumDepth });
    } catch (JsonException failure) {
      throw new InvalidDataException($"The JSON is damaged: {failure.Message}", failure);
    }
  }

  /// <summary>The member of an object; undefined where there is none.</summary>
  public static JsonElement Member(this JsonElement element, string name)
    => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

  public static bool Exists(this JsonElement element) => element.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);

  /// <summary>The items of an array; none where it is something else.</summary>
  public static IEnumerable<JsonElement> Items(this JsonElement element) {
    if (element.ValueKind == JsonValueKind.Array)
      foreach (var item in element.EnumerateArray())
        yield return item;
  }

  public static double? Number(this JsonElement element) {
    double value;
    switch (element.ValueKind) {
      case JsonValueKind.Number:
        if (!element.TryGetDouble(out value))
          return null;
        break;
      case JsonValueKind.String:
        if (!double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
          return null;
        break;
      case JsonValueKind.True:
        return 1;
      case JsonValueKind.False:
        return 0;
      default:
        return null;
    }

    return double.IsNaN(value) ? null : Math.Clamp(value, -_Largest, _Largest);
  }

  public static double Number(this JsonElement element, double otherwise) => element.Number() ?? otherwise;

  public static int Integer(this JsonElement element, int otherwise = 0) => (int)(element.Number() ?? otherwise);

  /// <summary>Whether something is switched on, written as a number or as a truth value.</summary>
  public static bool Flag(this JsonElement element) => element.Number(0) != 0;

  public static string? Text(this JsonElement element) {
    if (element.ValueKind != JsonValueKind.String)
      return element.ValueKind == JsonValueKind.Number ? element.GetRawText() : null;

    try {
      return element.GetString();
    } catch (InvalidOperationException) {
      // Half of a surrogate pair.
      return null;
    }
  }

  /// <summary>The numbers of an array, or the one number that stands alone; null where there is no number.</summary>
  public static double[]? Numbers(this JsonElement element) {
    if (element.ValueKind != JsonValueKind.Array)
      return element.Number() is { } single ? [single] : null;

    var values = new double[element.GetArrayLength()];
    var i = 0;
    foreach (var item in element.EnumerateArray())
      values[i++] = item.Number(0);
    return values.Length == 0 ? null : values;
  }
}
