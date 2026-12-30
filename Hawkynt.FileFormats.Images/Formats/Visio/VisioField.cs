using System;
using System.Collections.Generic;
using System.Globalization;

namespace FileFormat.Visio;

/// <summary>A field in the text of a binary file, whose characters have to be made from its value.</summary>
/// <param name="IsText">Whether it shows a name rather than a number.</param>
/// <param name="NameId">The number of the name, or -2 for that of the master.</param>
/// <param name="Value">The number: inches, radians, or days.</param>
/// <param name="Unit">The unit it is shown in.</param>
/// <param name="Format">How it is written.</param>
/// <param name="FormatNameId">The number of the name with the format, where that is not known by number.</param>
/// <remarks>
/// The numbers of units and formats are those of libvisio's <c>VSDDocumentStructure.h</c>, what they stand for
/// is in Microsoft's reference to the VisFieldFormats enumeration.
/// </remarks>
internal sealed record VisioField(bool IsText, int NameId, double Value, int Unit, int Format, int FormatNameId) {

  public const int UnknownFormat = 0xFFFF;

  private const int _NameOfMaster = -2, _FeetAndInches = 10, _RadiansFormat = 11, _DegreesFormat = 12, _ShortDate = 200;
  private const int _Date = 40, _PageUnits = 63, _DrawingUnits = 64, _Inches = 65, _AngleUnits = 80, _Degrees = 81, _DegreesMinutesSeconds = 82, _Radians = 83;

  /// <summary>What the units are called, and how many of them make one of what is stored.</summary>
  private static readonly Dictionary<int, (string Name, double Factor)> _Units = new() {
    [33] = ("%", 100), [36] = (" acres", 1), [37] = (" ha", 1),
    [43] = (" ew.", 1 / 7.0), [44] = (" ed.", 1), [45] = (" eh.", 24), [46] = (" em.", 24 * 60), [47] = (" es.", 24 * 60 * 60),
    [50] = (" pt", 72), [51] = (" p", 6), [53] = (" d", 67.75), [54] = (" c", 67.75 / 12),
    [_Inches] = (" in", 1), [66] = (" ft", 1 / 12.0), [68] = (" mi", 1 / 63360.0), [69] = (" cm", 2.54), [70] = (" mm", 25.4), [71] = (" m", 0.0254), [72] = (" km", 0.0000254),
    [75] = (" yd", 1 / 36.0), [76] = (" nm.", 1 / 72913.386),
    [_Degrees] = (" deg", 180 / Math.PI), [_DegreesMinutesSeconds] = ("", 180 / Math.PI), [_Radians] = (" rad", 1), [84] = (" min", 1), [85] = (" sec", 1)
  };

  /// <summary>The formats of dates and times.</summary>
  private static readonly Dictionary<int, string> _Dates = new() {
    [20] = "M/d/yyyy", [21] = "dddd, MMMM d, yyyy", [22] = "M/d/yy", [23] = "MM/dd/yy", [24] = "MMM d, yyyy", [25] = "MMMM d, yyyy", [26] = "d/M/yy", [27] = "dd/MM/yy",
    [28] = "d MMM, yyyy", [29] = "d MMMM, yyyy", [30] = "h:mm:ss tt", [31] = "h:mm", [32] = "hh:mm", [33] = "H:mm", [34] = "HH:mm", [35] = "h:mm tt", [36] = "hh:mm tt",
    [44] = "yyyy/M/d", [45] = "yy/MM/dd", [64] = "yyyy/M/d", [65] = "yy/MM/dd", [74] = "h:mm tt", [75] = "hh:mm tt",
    [_ShortDate] = "M/d/yyyy", [201] = "dddd, MMMM dd, yyyy", [202] = "MMMM d, yyyy", [203] = "M/d/yy", [204] = "yyyy-MM-dd", [205] = "d-MMM-yy", [206] = "M.d.yyyy", [207] = "MMM. d, yy",
    [208] = "d MMMM yyyy", [209] = "MMMM yy", [210] = "MMM-yy", [211] = "M/d/yyyy h:mm tt", [212] = "M/d/yyyy h:mm:ss tt", [213] = "h:mm tt", [214] = "h:mm:ss tt", [215] = "HH:mm", [216] = "HH:mm:ss"
  };

  /// <summary>Writes the field out.</summary>
  /// <param name="names">The names of the shape.</param>
  /// <param name="master">The same field of the master, or null.</param>
  /// <param name="masterNames">The names of the master, or null.</param>
  /// <param name="drawingUnit">The unit of lengths that do not say theirs.</param>
  public string Show(Dictionary<int, string> names, VisioField? master, Dictionary<int, string>? masterNames, int drawingUnit) {
    if (this.IsText)
      return this.NameId == _NameOfMaster
        ? master is { IsText: true } ? masterNames?.GetValueOrDefault(master.NameId) ?? "" : ""
        : names.GetValueOrDefault(this.NameId) ?? "";

    if (this.Format == UnknownFormat && _Picture(names.GetValueOrDefault(this.FormatNameId)) is { } picture && this._Custom(picture, drawingUnit) is { } custom)
      return custom;

    var format = this.Format != UnknownFormat ? this.Format : _Parsed(names.GetValueOrDefault(this.FormatNameId)) ?? master?.Format ?? UnknownFormat;
    if (format == UnknownFormat && master != null)
      format = _Parsed(masterNames?.GetValueOrDefault(master.FormatNameId)) ?? UnknownFormat;
    if (format == UnknownFormat && this.Unit == _Date)
      format = _ShortDate;
    if (format == UnknownFormat)
      return "";

    if (_Dates.TryGetValue(format, out var pattern) || format is >= 40 and <= 81 or >= 217 and <= 221)
      return this._IsDate ? DateTime.FromOADate(this.Value).ToString(pattern ?? _Dates[_ShortDate], CultureInfo.InvariantCulture) : "";

    var unit = this._UnitFor(format, drawingUnit);
    var (name, factor) = _Units.GetValueOrDefault(unit, ("", 1));
    var value = this.Value * factor;
    if (unit == _DegreesMinutesSeconds && format is 1 or _DegreesFormat) {
      var seconds = (long)Math.Round(Math.Clamp(Math.Abs(value), 0, 1e9) * 3600);
      return string.Create(CultureInfo.InvariantCulture, $"{(value < 0 ? "-" : "")}{seconds / 3600} deg {seconds / 60 % 60} min {seconds % 60} sec");
    }

    return format switch {
      0 => Written("0.####"),
      1 => Written("0.####") + name,
      >= 2 and <= 9 => Written(((format - 2) / 2) switch { 0 => "0", 1 => "0.0", 2 => "0.00", _ => "0.000" }) + (format % 2 == 1 ? name : ""),
      _FeetAndInches or 13 or 14 => FeetAndInches(),
      _RadiansFormat => Written("0.####") + name,
      _DegreesFormat => Written("0.#") + name,
      15 or 16 => _Fraction(value, 9) + (format == 16 ? name : ""),
      17 or 18 => _Fraction(value, 99) + (format == 18 ? name : ""),
      _ => Written("0.####")
    };

    string Written(string shape) => value.ToString(shape, CultureInfo.InvariantCulture) is var text && text.TrimStart('-').Trim('0', '.') == "" ? text.TrimStart('-') : text;

    string FeetAndInches() {
      var inches = Math.Abs(this.Value);
      var feet = Math.Floor(inches / 12);
      var rest = inches - 12 * feet;
      return string.Create(CultureInfo.InvariantCulture, $"{(this.Value < 0 ? "-" : "")}{feet:0}' {(format == _FeetAndInches ? rest.ToString("0.###", CultureInfo.InvariantCulture) : _Fraction(rest, format == 13 ? 9 : 99))}\"");
    }
  }

  /// <summary>Whether there is a day with this number.</summary>
  private bool _IsDate => this.Value is > -657435 and < 2958466;

  private int _UnitFor(int format, int drawingUnit) => this.Unit switch {
    _DrawingUnits or _PageUnits => drawingUnit,
    _AngleUnits => format switch { _RadiansFormat => _Radians, _DegreesFormat => _Degrees, _ => _DegreesMinutesSeconds },
    var own => own
  };

  /// <summary>Writes the number after a picture of its own like <c>dd. MMM. yyyy</c> or <c>0.00 u</c>, or null where that makes no sense.</summary>
  private string? _Custom(string picture, int drawingUnit) {
    try {
      if (picture.AsSpan().ContainsAny('0', '#')) {
        var (name, factor) = _Units.GetValueOrDefault(this._UnitFor(UnknownFormat, drawingUnit), ("", 1));
        return (this.Value * factor).ToString(picture.Replace("u", $"'{name.TrimStart()}'", StringComparison.Ordinal), CultureInfo.InvariantCulture);
      }

      // One letter alone would be taken for the name of a format.
      return this._IsDate && picture.AsSpan().ContainsAny("dMyhHmst") ? DateTime.FromOADate(this.Value).ToString(picture.Length == 1 ? "%" + picture : picture, CultureInfo.InvariantCulture) : null;
    } catch (FormatException) {
      return null;
    }
  }

  /// <summary>What is in <c>{{dd. MMM. yyyy}}</c>.</summary>
  private static string? _Picture(string? name) => name?.Trim() is ['{', '{', _, .., '}', '}'] ? name.Trim()[2..^2] : null;

  /// <summary>A whole number and the fraction that comes closest.</summary>
  private static string _Fraction(double value, int most) {
    var whole = Math.Floor(Math.Abs(value));
    var rest = Math.Abs(value) - whole;
    var (over, under) = (0, 1);
    for (var candidate = 1; candidate <= most; ++candidate)
      if (Math.Round(rest * candidate) is var part && Math.Abs(rest - part / candidate) < Math.Abs(rest - (double)over / under) - 1e-9)
        (over, under) = ((int)part, candidate);
    if (over == under)
      (whole, over) = (whole + 1, 0);

    var sign = value < 0 && (whole > 0 || over > 0) ? "-" : "";
    return sign + (over == 0 ? whole.ToString("0", CultureInfo.InvariantCulture) : (whole > 0 ? whole.ToString("0", CultureInfo.InvariantCulture) + " " : "") + string.Create(CultureInfo.InvariantCulture, $"{over}/{under}"));
  }

  /// <summary>The number in <c>{&lt;7&gt;}</c> or <c>esc(7)</c>.</summary>
  private static int? _Parsed(string? name) {
    name = name?.Trim();
    var digits = name switch {
      ['{', '<', .. var inner, '>', '}'] => inner,
      ['e', 's', 'c', '(', .. var inner, ')'] => inner,
      _ => null
    };
    return ushort.TryParse(digits, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var number) ? number : null;
  }
}
