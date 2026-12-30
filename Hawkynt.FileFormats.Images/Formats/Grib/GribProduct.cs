using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Grib;

/// <summary>What the numbers of a field are, and when and at which height they hold.</summary>
public sealed record GribProduct {

  private const uint _MISSING = uint.MaxValue;

  /// <summary>The kinds of level of GRIB 1 that have two numbers of a byte each instead of one of two (code table 3).</summary>
  private static readonly HashSet<int> _layers = [101, 104, 106, 108, 110, 112, 114, 116, 120, 121, 128, 141];

  private static readonly Lazy<Dictionary<string, (string Name, string Units)>> _names = new(_ReadNames);

  /// <summary>
  /// What identifies the parameter: discipline, category and number of GRIB 2, or table version and number of GRIB 1,
  /// such as <c>0.0.0</c> or <c>3.11</c> for temperature.
  /// </summary>
  public required string Parameter { get; init; }

  /// <summary>The name of the parameter in WMO's tables, or <c>null</c> where it is not in them.</summary>
  public string? Name { get; init; }

  /// <summary>The unit of the numbers in WMO's tables, or <c>null</c>.</summary>
  public string? Units { get; init; }

  /// <summary>The number of the originating centre in common code table C-1.</summary>
  public int Center { get; init; }

  /// <summary>When the analysis or the forecast starts, in UTC, or <c>null</c> where the file gives no date there is.</summary>
  public DateTime? ReferenceTime { get; init; }

  /// <summary>How long after that the numbers hold or their period begins, in <see cref="ForecastUnit"/>, or <c>null</c>.</summary>
  public int? ForecastTime { get; init; }

  /// <summary>The unit of the forecast time by code table 4.4: 0 minutes, 1 hours, 2 days, and so on.</summary>
  public int ForecastUnit { get; init; }

  /// <summary>The kind of level or lower surface by code table 4.5, or 3 of GRIB 1; <c>null</c> where there is none.</summary>
  public int? LevelType { get; init; }

  /// <summary>The height, pressure or number of the level.</summary>
  public double? Level { get; init; }

  /// <summary>The kind of the second surface, where the field belongs to a layer.</summary>
  public int? SecondLevelType { get; init; }

  /// <summary>The height, pressure or number of the second surface.</summary>
  public double? SecondLevel { get; init; }

  /// <summary>Reads the product definition section of GRIB 1.</summary>
  internal static GribProduct ReadFirst(ReadOnlySpan<byte> section) {
    int At(ReadOnlySpan<byte> s, int offset) => (int)GribNumbers.Unsigned(s, offset, 1);

    if (section.Length < 28)
      throw new InvalidDataException($"The product definition of a GRIB 1 message has {section.Length} bytes.");

    var (version, number, levelType) = (At(section, 3), At(section, 8), At(section, 9));
    var isLayer = _layers.Contains(levelType);

    // Numbers below 128 are the same in the first three versions, which are WMO's. Beyond that every centre has its own.
    var (name, units) = version is >= 1 and <= 3 ? _Find($"1.{number}") : (null, null);
    return new() {
      Parameter = $"{version}.{number}", Name = name, Units = units,
      Center = At(section, 4),
      ReferenceTime = _Time((Math.Max(1, At(section, 24)) - 1) * 100 + At(section, 12), section.Slice(13, 4), 0),
      ForecastTime = At(section, 20) == 10 ? (int)GribNumbers.Unsigned(section, 18, 2) : At(section, 18),
      ForecastUnit = At(section, 17),
      LevelType = levelType == 255 ? null : levelType,
      Level = isLayer ? At(section, 10) : GribNumbers.Unsigned(section, 10, 2),
      SecondLevelType = isLayer ? levelType : null,
      SecondLevel = isLayer ? At(section, 11) : null,
    };
  }

  /// <summary>Reads the identification and the product definition section of GRIB 2.</summary>
  internal static GribProduct ReadSecond(int discipline, ReadOnlySpan<byte> identification, ReadOnlySpan<byte> section) {
    var template = GribNumbers.Unsigned(section, 7, 2);
    var isKnown = section.Length >= 11 && template < 32768;
    var parameter = isKnown ? $"{discipline}.{section[9]}.{section[10]}" : $"{discipline}";
    var (name, units) = isKnown ? _Find($"2.{parameter}") : (null, null);

    // The templates 40 to 43, of chemical constituents, have two bytes more in front.
    var shift = template switch { <= 15 => 0, >= 40 and <= 43 => 2, _ => -1 };
    var hasPlace = shift >= 0 && section.Length >= 34 + shift;
    var result = new GribProduct {
      Parameter = parameter, Name = name, Units = units,
      Center = (int)GribNumbers.Unsigned(identification, 5, 2),
      ReferenceTime = _Time((int)GribNumbers.Unsigned(identification, 12, 2), identification.Slice(14, 4), identification[18]),
    };
    if (!hasPlace)
      return result;

    var (firstType, first) = _Surface(section, 22 + shift);
    var (secondType, second) = _Surface(section, 28 + shift);
    return result with {
      ForecastUnit = section[17 + shift],
      ForecastTime = GribNumbers.Unsigned(section, 18 + shift, 4) == _MISSING ? null : GribNumbers.Int(section, 18 + shift),
      LevelType = firstType, Level = first,
      SecondLevelType = secondType, SecondLevel = second,
    };
  }

  private static (int? Type, double? Value) _Surface(ReadOnlySpan<byte> section, int offset) {
    var type = section[offset];
    if (type == 255)
      return (null, null);

    return (type, GribNumbers.Unsigned(section, offset + 1, 1) == 255 || GribNumbers.Unsigned(section, offset + 2, 4) == _MISSING ? null
      : GribNumbers.Int(section, offset + 2) / Math.Pow(10, GribNumbers.Signed(section, offset + 1, 1)));
  }

  private static DateTime? _Time(int year, ReadOnlySpan<byte> rest, int second) {
    var (month, day, hour, minute) = (rest[0], rest[1], rest[2], rest[3]);
    return year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59 || second > 59
      ? null : new(year, month, day, hour, minute, second, DateTimeKind.Utc);
  }

  private static (string? Name, string? Units) _Find(string key) => _names.Value.TryGetValue(key, out var found) ? (found.Name, found.Units.Length > 0 ? found.Units : null) : (null, null);

  private static Dictionary<string, (string Name, string Units)> _ReadNames() {
    using var stream = typeof(GribProduct).Assembly.GetManifestResourceStream("FileFormat.Grib.Parameters.tsv")
      ?? throw new InvalidOperationException("The names of the GRIB parameters are not in the assembly.");
    using var reader = new StreamReader(stream, Encoding.UTF8);
    var result = new Dictionary<string, (string, string)>();
    while (reader.ReadLine() is { } line)
      if (line.Split('\t') is [var key, var name, .. var units])
        result[key] = (name, units is [var unit] ? unit : "");

    return result;
  }
}
