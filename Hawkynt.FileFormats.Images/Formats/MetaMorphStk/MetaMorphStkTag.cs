using System;
using System.Buffers.Binary;
using System.Text;

namespace FileFormat.MetaMorphStk;

/// <summary>One MetaMorph tag of the UIC1 or the UIC4 list: its number and the bytes of its value.</summary>
/// <param name="Id">The tag's number, 0 to 65 for the ones MetaMorph documents.</param>
/// <param name="Data">
/// The value as the file lays it out, little-endian, without the offset that points at it in the UIC1 list: four bytes
/// for an <see cref="MetaMorphStkTagKind.Integer"/>, eight for a fraction, and so on; see <see cref="Kind"/>.
/// </param>
public sealed record MetaMorphStkTag(int Id, byte[] Data) {

  /// <summary>The names and layouts of the tags, by number; converted from tifffile's <c>UIC_TAGS</c>.</summary>
  private static readonly (string Name, MetaMorphStkTagKind Kind)[] _known = [
    ("AutoScale", MetaMorphStkTagKind.Integer),
    ("MinScale", MetaMorphStkTagKind.Integer),
    ("MaxScale", MetaMorphStkTagKind.Integer),
    ("SpatialCalibration", MetaMorphStkTagKind.Integer),
    ("XCalibration", MetaMorphStkTagKind.Fraction),
    ("YCalibration", MetaMorphStkTagKind.Fraction),
    ("CalibrationUnits", MetaMorphStkTagKind.Text),
    ("Name", MetaMorphStkTagKind.Text),
    ("ThreshState", MetaMorphStkTagKind.Integer),
    ("ThreshStateRed", MetaMorphStkTagKind.Integer),
    ("tagid_10", MetaMorphStkTagKind.Integer),
    ("ThreshStateGreen", MetaMorphStkTagKind.Integer),
    ("ThreshStateBlue", MetaMorphStkTagKind.Integer),
    ("ThreshStateLo", MetaMorphStkTagKind.Integer),
    ("ThreshStateHi", MetaMorphStkTagKind.Integer),
    ("Zoom", MetaMorphStkTagKind.Integer),
    ("CreateTime", MetaMorphStkTagKind.DateTime),
    ("LastSavedTime", MetaMorphStkTagKind.DateTime),
    ("currentBuffer", MetaMorphStkTagKind.Integer),
    ("grayFit", MetaMorphStkTagKind.Integer),
    ("grayPointCount", MetaMorphStkTagKind.Integer),
    ("grayX", MetaMorphStkTagKind.Fraction),
    ("grayY", MetaMorphStkTagKind.Fraction),
    ("grayMin", MetaMorphStkTagKind.Fraction),
    ("grayMax", MetaMorphStkTagKind.Fraction),
    ("grayUnitName", MetaMorphStkTagKind.Text),
    ("StandardLUT", MetaMorphStkTagKind.Integer),
    ("wavelength", MetaMorphStkTagKind.Integer),
    ("StagePosition", MetaMorphStkTagKind.PlanePositions),
    ("CameraChipOffset", MetaMorphStkTagKind.PlanePositions),
    ("OverlayMask", MetaMorphStkTagKind.Integer),
    ("OverlayCompress", MetaMorphStkTagKind.Integer),
    ("Overlay", MetaMorphStkTagKind.Integer),
    ("SpecialOverlayMask", MetaMorphStkTagKind.Integer),
    ("SpecialOverlayCompress", MetaMorphStkTagKind.Integer),
    ("SpecialOverlay", MetaMorphStkTagKind.Integer),
    ("ImageProperty", MetaMorphStkTagKind.Property),
    ("StageLabel", MetaMorphStkTagKind.PlaneTexts),
    ("AutoScaleLoInfo", MetaMorphStkTagKind.Fraction),
    ("AutoScaleHiInfo", MetaMorphStkTagKind.Fraction),
    ("AbsoluteZ", MetaMorphStkTagKind.PlaneFractions),
    ("AbsoluteZValid", MetaMorphStkTagKind.PlaneIntegers),
    ("Gamma", MetaMorphStkTagKind.Number),
    ("GammaRed", MetaMorphStkTagKind.Number),
    ("GammaGreen", MetaMorphStkTagKind.Number),
    ("GammaBlue", MetaMorphStkTagKind.Number),
    ("CameraBin", MetaMorphStkTagKind.NumberPair),
    ("NewLUT", MetaMorphStkTagKind.Integer),
    ("ImagePropertyEx", MetaMorphStkTagKind.Integer),
    ("PlaneProperty", MetaMorphStkTagKind.Integer),
    ("UserLutTable", MetaMorphStkTagKind.LookupTable),
    ("RedAutoScaleInfo", MetaMorphStkTagKind.Integer),
    ("RedAutoScaleLoInfo", MetaMorphStkTagKind.Fraction),
    ("RedAutoScaleHiInfo", MetaMorphStkTagKind.Fraction),
    ("RedMinScaleInfo", MetaMorphStkTagKind.Integer),
    ("RedMaxScaleInfo", MetaMorphStkTagKind.Integer),
    ("GreenAutoScaleInfo", MetaMorphStkTagKind.Integer),
    ("GreenAutoScaleLoInfo", MetaMorphStkTagKind.Fraction),
    ("GreenAutoScaleHiInfo", MetaMorphStkTagKind.Fraction),
    ("GreenMinScaleInfo", MetaMorphStkTagKind.Integer),
    ("GreenMaxScaleInfo", MetaMorphStkTagKind.Integer),
    ("BlueAutoScaleInfo", MetaMorphStkTagKind.Integer),
    ("BlueAutoScaleLoInfo", MetaMorphStkTagKind.Fraction),
    ("BlueAutoScaleHiInfo", MetaMorphStkTagKind.Fraction),
    ("BlueMinScaleInfo", MetaMorphStkTagKind.Integer),
    ("BlueMaxScaleInfo", MetaMorphStkTagKind.Integer),
  ];

  /// <summary>Tag numbers MetaMorph documents.</summary>
  public const int AutoScale = 0, SpatialCalibration = 3, XCalibration = 4, YCalibration = 5, CalibrationUnits = 6, Name = 7,
    CreateTime = 16, LastSavedTime = 17, StagePosition = 28, CameraChipOffset = 29, StageLabel = 37, AbsoluteZ = 40,
    AbsoluteZValid = 41, PlaneProperty = 49;

  /// <summary>What the tag is called; <c>_TagId</c> and its number for one tifffile does not know.</summary>
  public string TagName => this.Id >= 0 && this.Id < _known.Length ? _known[this.Id].Name : $"_TagId{this.Id}";

  /// <summary>How the value is laid out.</summary>
  public MetaMorphStkTagKind Kind => KindOf(this.Id);

  /// <summary>How the value of a tag number is laid out; a number tifffile does not know holds a 32-bit number.</summary>
  public static MetaMorphStkTagKind KindOf(int id) => id >= 0 && id < _known.Length ? _known[id].Kind : MetaMorphStkTagKind.Integer;

  /// <summary>The number the tag holds, for an integer or a number kept elsewhere.</summary>
  public uint Integer => this.Data.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(this.Data) : 0;

  /// <summary>The fraction the tag holds as a number, <c>NaN</c> where the denominator is 0.</summary>
  public double Fraction => this.Data.Length >= 8 ? _Divide(BinaryPrimitives.ReadUInt32LittleEndian(this.Data), BinaryPrimitives.ReadUInt32LittleEndian(this.Data.AsSpan(4))) : double.NaN;

  /// <summary>The text the tag holds, without its last byte, as tifffile reads it.</summary>
  public string Text => this.Data.Length >= 4 ? _Text(this.Data, 0, out _) : string.Empty;

  /// <summary>The date and time the tag holds, <c>null</c> where the day lies before the year 1.</summary>
  public DateTime? Time => this.Data.Length >= 8 ? JulianDateTime(BinaryPrimitives.ReadUInt32LittleEndian(this.Data), BinaryPrimitives.ReadUInt32LittleEndian(this.Data.AsSpan(4))) : null;

  /// <summary>A tag holding a 32-bit number.</summary>
  public static MetaMorphStkTag OfInteger(int id, uint value) {
    var data = new byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(data, value);
    return new(id, data);
  }

  /// <summary>A tag holding a fraction.</summary>
  public static MetaMorphStkTag OfFraction(int id, uint numerator, uint denominator) {
    var data = new byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(data, numerator);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), denominator);
    return new(id, data);
  }

  /// <summary>A tag holding text, ended by a zero byte as MetaMorph writes it.</summary>
  public static MetaMorphStkTag OfText(int id, string text) {
    var bytes = Encoding.Latin1.GetBytes(text + "\0");
    var data = new byte[4 + bytes.Length];
    BinaryPrimitives.WriteInt32LittleEndian(data, bytes.Length);
    bytes.CopyTo(data, 4);
    return new(id, data);
  }

  internal static double _Divide(uint numerator, uint denominator) => denominator == 0 ? double.NaN : numerator / (double)denominator;

  internal static string _Text(ReadOnlySpan<byte> data, int at, out int end) {
    var size = BinaryPrimitives.ReadInt32LittleEndian(data[at..]);
    end = at + 4 + size;
    return size <= 0 ? string.Empty : Encoding.Latin1.GetString(data.Slice(at + 4, size - 1));
  }

  /// <summary>
  /// The date of a Julian day as MetaMorph counts them, at the milliseconds after midnight; Meeus, "Astronomical
  /// Algorithms", chapter 7, as tifffile's <c>julian_datetime</c> has it. <c>null</c> before the year 1.
  /// </summary>
  public static DateTime? JulianDateTime(uint julianDay, uint millisecond) {
    if (julianDay <= 1721423)
      return null;

    long a = julianDay + 1L;
    if (a > 2299160) {
      var alpha = (long)Math.Truncate((a - 1867216.25) / 36524.25);
      a += 1 + alpha - alpha / 4;
    }

    var b = a + 1524;
    var c = (long)Math.Truncate((b - 122.1) / 365.25);
    var d = (long)Math.Truncate(365.25 * c);
    var e = (long)Math.Truncate((b - d) / 30.6001);
    var day = b - d - (long)(30.6001 * e);
    var month = e - (e <= 13 ? 1 : 13);
    var year = c - (month > 2 ? 4716 : 4715);
    if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > System.DateTime.DaysInMonth((int)year, (int)month))
      return null;

    return new System.DateTime((int)year, (int)month, (int)day).AddMilliseconds(millisecond % 86_400_000);
  }

  /// <summary>How many bytes the value of a tag takes where it starts, or -1 where it does not fit.</summary>
  internal static int SizeAt(int id, ReadOnlySpan<byte> data, int at, int planes) {
    if (at < 0 || at > data.Length)
      return -1;

    var rest = data.Length - at;
    long size = KindOf(id) switch {
      MetaMorphStkTagKind.Integer or MetaMorphStkTagKind.Number => 4,
      MetaMorphStkTagKind.Fraction or MetaMorphStkTagKind.DateTime or MetaMorphStkTagKind.NumberPair => 8,
      MetaMorphStkTagKind.Text => rest < 4 ? -1 : 4L + BinaryPrimitives.ReadUInt32LittleEndian(data[at..]),
      MetaMorphStkTagKind.Property => _PropertySize(data[at..]),
      MetaMorphStkTagKind.PlanePositions => 16L * planes,
      MetaMorphStkTagKind.PlaneFractions => 8L * planes,
      MetaMorphStkTagKind.PlaneIntegers => 4L * planes,
      MetaMorphStkTagKind.PlaneTexts => _TextsSize(data[at..], planes),
      _ => 768,
    };
    return size < 0 || size > rest ? -1 : (int)size;
  }

  /// <summary>A name of a length byte and its bytes, four bytes of flags, a type byte, then a fraction or a text of a length byte.</summary>
  private static long _PropertySize(ReadOnlySpan<byte> data) {
    if (data.Length < 1)
      return -1;

    var at = 1 + data[0];
    if (data.Length < at + 5)
      return -1;

    var type = data[at + 4];
    at += 5;
    if (type == 1)
      return at + 8;

    return data.Length <= at ? -1 : at + 1 + data[at];
  }

  private static long _TextsSize(ReadOnlySpan<byte> data, int planes) {
    long at = 0;
    for (var i = 0; i < planes; ++i) {
      if (at + 4 > data.Length)
        return -1;

      at += 4 + BinaryPrimitives.ReadUInt32LittleEndian(data[(int)at..]);
    }

    return at;
  }
}
