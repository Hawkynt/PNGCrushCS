using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.DatumShiftGrid;

namespace FileFormat.Heightfield;

/// <summary>A heightfield of Daylon Leveller (.ter), versions 4 to 12.</summary>
/// <remarks>
/// Built from GDAL's <c>levellerdataset.cpp</c> (MIT), which Daylon Graphics wrote; see <c>SPEC.md</c> beside this file.
/// A document is a list of named tags. All of them are kept, in their order, also those nothing here looks at.
/// </remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
[FormatMagicBytes([0x74, 0x72, 0x72, 0x6E])]
public sealed class LevellerFile :
    IImageFormatReader<LevellerFile>, IImageToRawImage<LevellerFile>,
    IImageFromRawImage<LevellerFile>, IImageFormatWriter<LevellerFile>,
    IImageInfoReader<LevellerFile> {

  private const string _PREFIX = "Leveller.";
  private const string _WIDTH = "hf_w";
  private const string _BREADTH = "hf_b";
  private const string _DATA = "hf_data";

  /// <summary>Tells samples of sixteen bits from those of eight where their values leave it open.</summary>
  private const string _SAMPLE_BITS = "sample_bits";

  private const int _OLDEST_VERSION = 4;
  private const int _LATEST_VERSION = 12;

  /// <summary>From this version on heights are of single precision; before, they are whole numbers of 1/65536.</summary>
  private const int _FIRST_WITH_FRACTIONS = 6;

  /// <summary>From this version on tags state the coordinate system.</summary>
  private const int _FIRST_WITH_COORDINATES = 7;

  private const double _FIXED_POINT = 65536;
  private const int _LONGEST_NAME = 64;

  /// <summary>The tags of the coordinate system that a picture takes along: whole numbers, fractions and texts.</summary>
  private static readonly string[] _WholeTags = [
    "csclass", "coordsys_units", "coordsys_haselevm", "coordsys_em_units", "coordsys_da0_style", "coordsys_da0_fixedend", "coordsys_da1_style", "coordsys_da1_fixedend",
  ];
  private static readonly string[] _FractionTags = [
    "coordsys_em_scale", "coordsys_em_base", "coordsys_da0_v0", "coordsys_da0_v1", "coordsys_da1_v0", "coordsys_da1_v1",
  ];
  private const string _SYSTEM = "coordsys_wkt";

  private static ReadOnlySpan<byte> _Magic => "trrn"u8;

  static string IImageFormatMetadata<LevellerFile>.PrimaryExtension => ".ter";
  static string[] IImageFormatMetadata<LevellerFile>.FileExtensions => [".ter"];
  static LevellerFile IImageFormatReader<LevellerFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<LevellerFile>.ToBytes(LevellerFile file) => ToBytes(file);

  /// <summary>The version of the format, 4 to 12.</summary>
  public int Version { get; init; } = _FIRST_WITH_COORDINATES;

  /// <summary>Points from west to east.</summary>
  public int Width { get; init; }

  /// <summary>Points from north to south, which Leveller calls the breadth.</summary>
  public int Height { get; init; }

  /// <summary>The heights as the file holds them, first row first, before <see cref="ElevationScale"/> and <see cref="ElevationBase"/>.</summary>
  public double[] Values { get; init; } = [];

  /// <summary>Every tag in the order of the file. Those of the size and the heights hold nothing here and mark their places only.</summary>
  public IReadOnlyList<LevellerTag> Tags { get; init; } = [];

  /// <summary>What a height is multiplied by.</summary>
  public double ElevationScale => this._IsModern ? this._HasElevations ? this._Fraction("coordsys_em_scale") ?? 1 : 1 : this._Fraction("hf_worldspacing") ?? 1;

  /// <summary>What is then added.</summary>
  public double ElevationBase => this._IsModern && this._HasElevations ? this._Fraction("coordsys_em_base") ?? 0 : 0;

  /// <summary>The unit of the heights, such as <c>m</c> or <c>ft</c>, or an empty text.</summary>
  public string ElevationUnit {
    get {
      if (!this._IsModern)
        return this._Text("hf_worldspacinglabel") is { } label && this._Fraction("hf_worldspacing") != null ? label.Split(' ')[0] : "m";
      if (!this._HasElevations || this._Whole("coordsys_em_units") is not { } code)
        return "";

      // The code is the unit's name itself, up to four letters from the highest byte on.
      Span<byte> letters = stackalloc byte[4];
      BinaryPrimitives.WriteInt32BigEndian(letters, code);
      return Encoding.Latin1.GetString(letters).TrimEnd('\0');
    }
  }

  /// <summary>The coordinate system as well-known text, or <c>null</c>.</summary>
  public string? CoordinateSystem => this._IsModern ? this._Text(_SYSTEM) : null;

  private bool _IsModern => this.Version >= _FIRST_WITH_COORDINATES;
  private bool _HasElevations => this._Whole("coordsys_haselevm") is { } has && has != 0;

  /// <summary>The heights in <see cref="ElevationUnit"/>, first row first.</summary>
  public double[] GetElevations() {
    var (scale, origin) = (this.ElevationScale, this.ElevationBase);
    return Array.ConvertAll(this.Values, v => v * scale + origin);
  }

  /// <summary>Where the points lie, or <c>null</c> where the document does not say.</summary>
  public LevellerPlacement? GetPlacement() {
    if (!this._IsModern)
      return this._Fraction("hf_worldspacing") is { } spacing ? new(-0.5 * spacing * (this.Width - 1), -0.5 * spacing * (this.Height - 1), spacing, spacing) : null;

    return this._Whole("csclass") is { } kind && kind != 0 && this._Axis(1, this.Width) is { } x && this._Axis(0, this.Height) is { } y
      ? new(x.Origin, y.Origin, x.Step, y.Step)
      : null;
  }

  /// <summary>The first point and the distance of points along an axis: 0 runs from north to south, 1 from west to east.</summary>
  private (double Origin, double Step)? _Axis(int axis, int points) {
    var name = $"coordsys_da{axis}_";
    if (this._Whole(name + "style") is not { } style || this._Whole(name + "fixedend") is not { } end || this._Fraction(name + "v0") is not { } v0 || this._Fraction(name + "v1") is not { } v1)
      return null;

    // Either both ends are stated, or one end with the length of the axis, or with the distance of two points.
    var gaps = Math.Max(points - 1, 1);
    var extent = end == 0 ? v1 : v0;
    return style switch {
      0 => (v0, (v1 - v0) / gaps),
      1 => (end == 1 ? v1 + v0 : v0, extent / gaps),
      2 => (end == 1 ? v1 + v0 * (points - 1) : v0, extent),
      _ => null,
    };
  }

  private byte[]? _Find(string name) => this.Tags.FirstOrDefault(t => t.Name == name)?.Data;
  private int? _Whole(string name) => this._Find(name) is { Length: >= sizeof(int) } data ? BinaryPrimitives.ReadInt32LittleEndian(data) : null;
  private double? _Fraction(string name) => this._Find(name) is { Length: >= sizeof(double) } data ? BinaryPrimitives.ReadDoubleLittleEndian(data) : null;

  /// <summary>A text, which lies in a tag whose name has a "d" behind it, beside one with "l" for its length.</summary>
  private string? _Text(string name) => this._Find(name + "d") is { } data ? Encoding.Latin1.GetString(data).TrimEnd('\0') : null;

  /// <summary>Whether a file opens with the identification and a version that is known.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length <= _Magic.Length ? _Magic.StartsWith(header) ? null : false
      : header.StartsWith(_Magic) && header[_Magic.Length] is >= _OLDEST_VERSION and <= _LATEST_VERSION;

  /// <summary>Reads a heightfield from bytes.</summary>
  public static LevellerFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a heightfield from bytes.</summary>
  public static LevellerFile FromSpan(ReadOnlySpan<byte> data) => _Read(data, false);

  /// <summary>Reads the size and depth; from the start of a file the depth is what the heights so far need.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var field = _Read(header, true);
      return DatumShiftPicture.Describe(field.Width, field.Height, field.Values, 1, DatumShiftPicture.WholeSteps, field._IsDeep);
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static LevellerFile _Read(ReadOnlySpan<byte> data, bool allowPartial) {
    if (MatchesSignature(data) != true)
      throw new InvalidDataException("Not a Leveller heightfield: it does not open with trrn and a version from 4 to 12.");

    var version = data[_Magic.Length];
    var tags = new List<LevellerTag>();
    int? width = null, height = null;
    var cellsAt = -1;
    var cellsLength = 0u;
    for (var at = _Magic.Length + 1; at < data.Length;) {
      var nameLength = (int)data[at];
      if (nameLength is 0 or > _LONGEST_NAME || data.Length - at < 1 + nameLength + sizeof(uint))
        break;

      var name = Encoding.Latin1.GetString(data.Slice(at + 1, nameLength));
      at += 1 + nameLength;
      var length = BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
      at += sizeof(uint);
      if (name == _DATA && cellsAt < 0) {
        (cellsAt, cellsLength) = (at, length);
        if (length > data.Length - at && !allowPartial)
          throw new InvalidDataException($"The heights take {length} bytes, more than the {data.Length - at} that follow.");

        tags.Add(new(name, []));
        if (length > data.Length - at)
          break;
      } else {
        // GDAL looks for the tags it needs only, so a last one that is cut short does no harm as long as those are there.
        if (length > data.Length - at)
          break;

        var body = data.Slice(at, (int)length);
        if (name is _WIDTH or _BREADTH && length >= sizeof(int) && (name == _WIDTH ? width : height) == null) {
          var points = BinaryPrimitives.ReadInt32LittleEndian(body);
          if (name == _WIDTH)
            width = points;
          else
            height = points;

          body = [];
        }

        tags.Add(new(name, body.ToArray()));
      }

      at += (int)length;
    }

    if (width is not > 0 || height is not > 0)
      throw new InvalidDataException($"The Leveller heightfield states {width?.ToString(CultureInfo.InvariantCulture) ?? "no"} columns and {height?.ToString(CultureInfo.InvariantCulture) ?? "no"} rows.");
    if (cellsAt < 0)
      throw new InvalidDataException("The Leveller heightfield has no heights.");

    var count = (long)width.Value * height.Value;
    if (count != cellsLength / sizeof(float) || cellsLength % sizeof(float) != 0)
      throw new InvalidDataException($"The heights take {cellsLength} bytes, which is not four for each of {width}x{height} points.");

    var cells = data[cellsAt..];
    var values = new double[Math.Min(count, cells.Length / sizeof(float))];
    for (var i = 0; i < values.Length; ++i) {
      var cell = cells[(i * sizeof(float))..];
      values[i] = version < _FIRST_WITH_FRACTIONS ? BinaryPrimitives.ReadInt32LittleEndian(cell) / _FIXED_POINT : BinaryPrimitives.ReadSingleLittleEndian(cell);
    }

    return new() { Version = version, Width = width.Value, Height = height.Value, Values = values, Tags = tags };
  }

  /// <summary>Writes a heightfield in its version, with the tags where they were.</summary>
  public static byte[] ToBytes(LevellerFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    if (file.Version is < _OLDEST_VERSION or > _LATEST_VERSION)
      throw new ArgumentException($"There is no version {file.Version} of Leveller heightfields.", nameof(file));

    using var stream = new MemoryStream();
    stream.Write(_Magic);
    stream.WriteByte((byte)file.Version);

    void Write(string name, ReadOnlySpan<byte> data) {
      if (name.Length is 0 or > _LONGEST_NAME || name.Any(static c => c > byte.MaxValue))
        throw new ArgumentException($"A tag's name has 1 to {_LONGEST_NAME} characters of Latin-1, not \"{name}\".", nameof(file));

      stream.WriteByte((byte)name.Length);
      stream.Write(Encoding.Latin1.GetBytes(name));
      stream.Write(_Bytes(data.Length));
      stream.Write(data);
    }

    // The size and the heights come where the document had them, or in the order Leveller's own writers use.
    string[] own = [_WIDTH, _BREADTH, _DATA];
    var written = new HashSet<string>();
    var missing = own.Where(n => file.Tags.All(t => t.Name != n)).ToArray();
    foreach (var tag in missing.Where(static n => n != _DATA).Select(static n => new LevellerTag(n, [])).Concat(file.Tags).Concat(missing.Where(static n => n == _DATA).Select(static n => new LevellerTag(n, []))))
      Write(tag.Name, !own.Contains(tag.Name) || !written.Add(tag.Name) ? tag.Data : tag.Name switch {
        _WIDTH => _Bytes(file.Width),
        _BREADTH => _Bytes(file.Height),
        _ => _Cells(file),
      });

    return stream.ToArray();
  }

  private static byte[] _Cells(LevellerFile file) {
    var cells = new byte[checked(file.Values.Length * sizeof(float))];
    for (var i = 0; i < file.Values.Length; ++i) {
      var value = file.Values[i];
      var cell = cells.AsSpan(i * sizeof(float));
      if (file.Version < _FIRST_WITH_FRACTIONS) {
        var steps = Math.Round(value * _FIXED_POINT);
        if (!(steps >= int.MinValue && steps <= int.MaxValue))
          throw new ArgumentException($"{value} is out of reach for version {file.Version}, which ends at 32768.", nameof(file));

        BinaryPrimitives.WriteInt32LittleEndian(cell, (int)steps);
        continue;
      }

      var single = (float)value;
      if (float.IsInfinity(single) && double.IsFinite(value))
        throw new ArgumentException($"{value} does not fit a number of single precision.", nameof(file));

      BinaryPrimitives.WriteSingleLittleEndian(cell, single);
    }

    return cells;
  }

  private static byte[] _Bytes(int number) {
    var data = new byte[sizeof(int)];
    BinaryPrimitives.WriteInt32LittleEndian(data, number);
    return data;
  }

  private static byte[] _Bytes(double number) {
    var data = new byte[sizeof(double)];
    BinaryPrimitives.WriteDoubleLittleEndian(data, number);
    return data;
  }

  private static void _CheckSize(LevellerFile file) {
    if (file.Width < 1 || file.Height < 1 || (long)file.Width * file.Height != file.Values.Length)
      throw new ArgumentException($"The heightfield holds {file.Values.Length} heights for {file.Width}x{file.Height} points.", nameof(file));
  }

  private bool _IsDeep => this._Whole(_SAMPLE_BITS) == 16;

  /// <summary>Draws the heightfield in grey, first row on top, with points that hold no number transparent.</summary>
  public static RawImage ToRawImage(LevellerFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    var entries = new List<(string, string)>();
    if (file._IsModern) {
      foreach (var name in _WholeTags)
        if (file._Whole(name) is { } number)
          entries.Add((_PREFIX + name, number.ToString(CultureInfo.InvariantCulture)));
      foreach (var name in _FractionTags)
        if (file._Fraction(name) is { } number && double.IsFinite(number))
          entries.Add((_PREFIX + name, DatumShiftPicture.Text(number)));
      if (file.CoordinateSystem is { Length: > 0 } system)
        entries.Add((_PREFIX + _SYSTEM, system));
    }

    return DatumShiftPicture.Draw(file.Width, file.Height, file.Values, entries, DatumShiftPicture.WholeSteps, file._IsDeep);
  }

  /// <summary>Makes a heightfield of version 7 from a picture's grey samples; transparent points become height 0.</summary>
  public static LevellerFile FromRawImage(RawImage image) {
    var samples = Array.ConvertAll(DatumShiftPicture.Take(image, DatumShiftPicture.WholeSteps), static s => double.IsNaN(s) ? 0 : s);
    var entries = DatumShiftPicture.Entries(image, _PREFIX);
    var tags = new List<LevellerTag> { new(_WIDTH, []), new(_BREADTH, []) };
    if (entries.GetValueOrDefault(_SYSTEM) is { Length: > 0 } system) {
      var text = Encoding.Latin1.GetBytes(system);
      tags.Add(new(_SYSTEM + "l", _Bytes(text.Length)));
      tags.Add(new(_SYSTEM + "d", text));
    }

    foreach (var name in _WholeTags)
      if (DatumShiftPicture.Number(entries, name) is >= int.MinValue and <= int.MaxValue and var number)
        tags.Add(new(name, _Bytes((int)number)));
    foreach (var name in _FractionTags)
      if (DatumShiftPicture.Number(entries, name) is { } number)
        tags.Add(new(name, _Bytes(number)));

    // A heightfield that states no coordinate system says so.
    if (!entries.ContainsKey("csclass"))
      tags.Add(new("csclass", _Bytes(0)));
    if (DatumShiftPicture.IsDeep(image) && samples.All(static s => s <= byte.MaxValue))
      tags.Add(new(_SAMPLE_BITS, _Bytes(16)));

    tags.Add(new(_DATA, []));
    return new() { Width = image.Width, Height = image.Height, Values = samples, Tags = tags };
  }
}
