using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Dted;

/// <summary>Which of the three header records a field is in.</summary>
internal enum DtedRecord {
  UserHeaderLabel,
  DataSetIdentification,
  AccuracyDescription,
}

/// <summary>One field of the header records.</summary>
/// <param name="Name">What the field is called when a picture carries it as text.</param>
/// <param name="Record">The record it is in.</param>
/// <param name="Offset">Where it starts in that record.</param>
/// <param name="Length">How many characters it has.</param>
/// <param name="WideOffset">Where it starts in FalconView's layout, or -1 where that is not known.</param>
internal readonly record struct DtedField(string Name, DtedRecord Record, int Offset, int Length, int WideOffset = -1);

/// <summary>The User Header Label, the Data Set Identification and the Accuracy Description of a cell.</summary>
internal sealed class DtedHeader {

  public const int UhlSize = 80;
  public const int DsiSize = 648;
  public const int AccSize = 2700;
  public const int Size = UhlSize + DsiSize + AccSize;

  /// <summary>The most lines four digits can count.</summary>
  public const int LargestDimension = 9999;

  /// <summary>Tenths of an arc second in a degree.</summary>
  private const int _TENTHS_PER_DEGREE = 36000;

  public static readonly DtedField OriginLongitude = new("OriginLongitude", DtedRecord.UserHeaderLabel, 4, 8, 8);
  public static readonly DtedField OriginLatitude = new("OriginLatitude", DtedRecord.UserHeaderLabel, 12, 8, 24);
  public static readonly DtedField LongitudeInterval = new("LongitudeInterval", DtedRecord.UserHeaderLabel, 20, 4, 40);
  public static readonly DtedField LatitudeInterval = new("LatitudeInterval", DtedRecord.UserHeaderLabel, 24, 4, 44);
  public static readonly DtedField SeriesDesignator = new("SeriesDesignator", DtedRecord.DataSetIdentification, 59, 5, 118);
  public static readonly DtedField HorizontalDatum = new("HorizontalDatum", DtedRecord.DataSetIdentification, 144, 5, 270);
  public static readonly DtedField VerticalDatum = new("VerticalDatum", DtedRecord.DataSetIdentification, 141, 3, 267);
  public static readonly DtedField PartialCellIndicator = new("PartialCellIndicator", DtedRecord.DataSetIdentification, 289, 2);

  /// <summary>The fields that describe the data without following from its size, place or gaps.</summary>
  public static readonly DtedField[] Descriptive = [
    new("VerticalAccuracy", DtedRecord.UserHeaderLabel, 28, 4, 56),
    new("SecurityCode", DtedRecord.UserHeaderLabel, 32, 3, 60),
    new("UniqueReference", DtedRecord.UserHeaderLabel, 35, 12),
    new("MultipleAccuracy", DtedRecord.UserHeaderLabel, 55, 1),
    new("SecurityClassification", DtedRecord.DataSetIdentification, 3, 1, 3),
    new("SecurityControl", DtedRecord.DataSetIdentification, 4, 2, 4),
    new("SecurityHandling", DtedRecord.DataSetIdentification, 6, 27, 6),
    new("DataUniqueReference", DtedRecord.DataSetIdentification, 64, 15),
    new("DataEdition", DtedRecord.DataSetIdentification, 87, 2, 174),
    new("MatchMergeVersion", DtedRecord.DataSetIdentification, 89, 1, 176),
    new("MaintenanceDate", DtedRecord.DataSetIdentification, 90, 4, 177),
    new("MatchMergeDate", DtedRecord.DataSetIdentification, 94, 4, 181),
    new("MaintenanceDescription", DtedRecord.DataSetIdentification, 98, 4, 185),
    new("Producer", DtedRecord.DataSetIdentification, 102, 8, 189),
    new("ProductSpecification", DtedRecord.DataSetIdentification, 126, 9),
    new("SpecificationAmendment", DtedRecord.DataSetIdentification, 135, 2),
    new("SpecificationDate", DtedRecord.DataSetIdentification, 137, 4),
    VerticalDatum,
    HorizontalDatum,
    new("DigitizingSystem", DtedRecord.DataSetIdentification, 149, 10),
    new("CompilationDate", DtedRecord.DataSetIdentification, 159, 4),
    new("Orientation", DtedRecord.DataSetIdentification, 264, 9),
    new("NimaUse", DtedRecord.DataSetIdentification, 291, 101),
    new("NationalUse", DtedRecord.DataSetIdentification, 392, 100),
    new("Comments", DtedRecord.DataSetIdentification, 492, 156),
    new("HorizontalAccuracy", DtedRecord.AccuracyDescription, 3, 4, 3),
    new("ProductVerticalAccuracy", DtedRecord.AccuracyDescription, 7, 4, 7),
    new("RelativeHorizontalAccuracy", DtedRecord.AccuracyDescription, 11, 4, 11),
    new("RelativeVerticalAccuracy", DtedRecord.AccuracyDescription, 15, 4, 15),
    // How many subregions with an accuracy of their own there are, and up to nine of 284 characters each.
    new("AccuracySubregions", DtedRecord.AccuracyDescription, 55, 2 + 9 * 284),
  ];

  private readonly byte[][] _records;

  /// <summary>Whether the fields lie where FalconView's files have them, which a blank after <c>UHL1</c> tells.</summary>
  private readonly bool _isWide;

  public DtedHeader(byte[] uhl, byte[] dsi, byte[] acc) {
    if (uhl.Length != UhlSize || !StartsWith(uhl, "UHL"u8))
      throw new InvalidDataException("Not a DTED cell: there is no User Header Label (UHL).");
    if (dsi.Length != DsiSize || !StartsWith(dsi, "DSI"u8))
      throw new InvalidDataException("The DTED cell has no Data Set Identification record (DSI).");
    if (acc.Length != AccSize || !StartsWith(acc, "ACC"u8))
      throw new InvalidDataException("The DTED cell has no Accuracy Description record (ACC).");

    this._records = [uhl, dsi, acc];
    this._isWide = uhl[4] == ' ';
    (this.Width, this.Height) = this._isWide
      ? (_Count(dsi, 562, "longitude lines"), _Count(dsi, 566, "latitude points"))
      : (_Count(uhl, 47, "longitude lines"), _Count(uhl, 51, "latitude points"));

    // The first issue of MIL-D-89020 had longitude and latitude the wrong way round, and cells were made to it.
    var first = this._Angle(OriginLongitude, out var firstHemisphere);
    var second = this._Angle(OriginLatitude, out _);
    (this.West, this.South) = firstHemisphere is 'N' or 'S' ? (second, first) : (first, second);
  }

  public int Width { get; }

  public int Height { get; }

  /// <summary>Longitude of the south-west post in arc seconds.</summary>
  public int West { get; }

  /// <summary>Latitude of the south-west post in arc seconds.</summary>
  public int South { get; }

  /// <summary>The characters of a field without the blanks after them, or an empty text where the layout has no such field.</summary>
  public string Get(DtedField field) {
    var offset = this._isWide ? field.WideOffset : field.Offset;
    return offset < 0 ? "" : Encoding.Latin1.GetString(this._records[(int)field.Record], offset, field.Length).TrimEnd(' ', '\0');
  }

  /// <summary>An interval in tenths of an arc second, or 0 where the field holds no number.</summary>
  public int Tenths(DtedField field)
    => int.TryParse(this.Get(field), NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out var tenths) ? tenths : 0;

  /// <summary>Makes the records of a cell.</summary>
  /// <param name="fields">Fields of <see cref="Descriptive"/> that differ from what a cell without a history has.</param>
  public static DtedHeader Create(int width, int height, int west, int south, int longitudeTenths, int latitudeTenths, int coverage, IReadOnlyDictionary<string, string> fields) {
    if (width is < 1 or > LargestDimension || height is < 1 or > LargestDimension)
      throw new ArgumentException($"A DTED header has four digits for a size, which {width}x{height} does not fit.");

    var uhl = _Blank(UhlSize, "UHL1");
    var dsi = _Blank(DsiSize, "DSI");
    var acc = _Blank(AccSize, "ACC");
    byte[][] records = [uhl, dsi, acc];

    _Put(uhl, 4, _Dms(west, 3, "EW"));
    _Put(uhl, 12, _Dms(south, 3, "NS"));
    _Put(uhl, 20, $"{longitudeTenths:D4}{latitudeTenths:D4}NA  U");
    _Put(uhl, 47, $"{width:D4}{height:D4}0");

    _Put(dsi, 3, "U");
    _Put(dsi, 59, latitudeTenths switch { >= 300 => "DTED0", >= 30 => "DTED1", _ => "DTED2" });
    _Put(dsi, 64, "000000000000000");
    _Put(dsi, 87, "01A000000000000");
    _Put(dsi, 126, "PRF89020B000005MSLWGS84");
    _Put(dsi, 264, "0000000.0");
    _Put(acc, 3, "NA  NA  NA  NA");
    _Put(acc, 55, "00");

    foreach (var field in (DtedField[])[SeriesDesignator, .. Descriptive])
      if (fields.TryGetValue(field.Name, out var text))
        _Put(records[(int)field.Record], field.Offset, text.Length > field.Length ? text[..field.Length] : text.PadRight(field.Length));

    var north = south + _Seconds(height, latitudeTenths);
    var east = west + _Seconds(width, longitudeTenths);
    _Put(dsi, 185, _Dms(south, 2, "NS", ".0"));
    _Put(dsi, 194, _Dms(west, 3, "EW", ".0"));
    _Put(dsi, 204, _Dms(south, 2, "NS") + _Dms(west, 3, "EW"));
    _Put(dsi, 219, _Dms(north, 2, "NS") + _Dms(west, 3, "EW"));
    _Put(dsi, 234, _Dms(north, 2, "NS") + _Dms(east, 3, "EW"));
    _Put(dsi, 249, _Dms(south, 2, "NS") + _Dms(east, 3, "EW"));
    _Put(dsi, 273, $"{latitudeTenths:D4}{longitudeTenths:D4}{height:D4}{width:D4}{coverage:D2}");
    return new(uhl, dsi, acc);
  }

  /// <summary>The interval that spreads so many posts over one degree, as far as four digits can state it.</summary>
  public static int TenthsFor(int posts) => posts < 2 ? LargestDimension : Math.Clamp((_TENTHS_PER_DEGREE + (posts - 1) / 2) / (posts - 1), 1, LargestDimension);

  /// <summary>Whether so many posts at this interval stay within one degree.</summary>
  public static bool FitsCell(int posts, int tenths) => tenths is > 0 and <= LargestDimension && (long)(posts - 1) * tenths <= _TENTHS_PER_DEGREE;

  /// <summary>Reads an angle written as degrees, minutes, seconds and hemisphere, in arc seconds.</summary>
  public static bool TryParseAngle(string text, out int seconds, out char hemisphere) {
    seconds = 0;
    hemisphere = text.Length == 8 ? char.ToUpperInvariant(text[7]) : ' ';
    if (hemisphere is not ('N' or 'S' or 'E' or 'W')
        || !int.TryParse(text.AsSpan(0, 3), NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out var degrees)
        || !int.TryParse(text.AsSpan(3, 2), NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out var minutes)
        || !int.TryParse(text.AsSpan(5, 2), NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out var rest))
      return false;

    seconds = degrees * 3600 + minutes * 60 + rest;
    if (hemisphere is 'S' or 'W')
      seconds = -seconds;

    return true;
  }

  /// <summary>Writes an angle the way the User Header Label has it.</summary>
  public static string FormatAngle(int seconds, bool isLongitude) => _Dms(seconds, 3, isLongitude ? "EW" : "NS");

  public byte[] ToBytes() => [.. this._records[0], .. this._records[1], .. this._records[2]];

  private int _Angle(DtedField field, out char hemisphere)
    => TryParseAngle(this.Get(field), out var seconds, out hemisphere)
      ? seconds
      : throw new InvalidDataException($"The DTED header has '{this.Get(field)}' for its {field.Name}, which is no angle.");

  private static int _Count(byte[] record, int offset, string what)
    => int.TryParse(Encoding.Latin1.GetString(record, offset, 4), NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var count) && count > 0
      ? count
      : throw new InvalidDataException($"The DTED header does not say how many {what} there are.");

  private static int _Seconds(int posts, int tenths) => (int)Math.Round((posts - 1) * (long)tenths / 10d);

  private static string _Dms(int seconds, int degreeDigits, string hemispheres, string fraction = "") {
    var size = Math.Abs(seconds);
    return (size / 3600).ToString("D" + degreeDigits, CultureInfo.InvariantCulture)
      + (size / 60 % 60).ToString("D2", CultureInfo.InvariantCulture)
      + (size % 60).ToString("D2", CultureInfo.InvariantCulture)
      + fraction
      + hemispheres[seconds < 0 ? 1 : 0];
  }

  private static byte[] _Blank(int size, string sentinel) {
    var record = new byte[size];
    record.AsSpan().Fill((byte)' ');
    _Put(record, 0, sentinel);
    return record;
  }

  private static void _Put(byte[] record, int offset, string text) {
    foreach (var character in text)
      record[offset++] = character is >= ' ' and <= '~' ? (byte)character : (byte)' ';
  }

  /// <summary>Whether a record opens with a sentinel, in either case as GDAL takes it.</summary>
  internal static bool StartsWith(ReadOnlySpan<byte> record, ReadOnlySpan<byte> sentinel)
    => record.Length >= sentinel.Length && Ascii.EqualsIgnoreCase(record[..sentinel.Length], sentinel);
}
