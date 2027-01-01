using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Ecw;

/// <summary>Where the header of versions 1 and 2 keeps what.</summary>
internal static class EcwHeader {

  public const byte Magic = (byte)'e';
  public const int Version = 1;
  public const int ColourModel = 3;
  public const int StageCount = 4;
  public const int SubbandCount = 5;
  public const int Width = 6;
  public const int Height = 10;
  public const int BandCount = 14;
  public const int Divisor = 16;
  public const int TileWidth = 18;
  public const int TileHeight = 20;

  /// <summary>Length of a header of version 1, which does not go on.</summary>
  public const int ShortLength = 22;

  public const int TargetRatio = 22;
  public const int Length = 89;

  private const int _UNIT = 24;
  private const int _CELL_WIDTH = 25;
  private const int _CELL_HEIGHT = 33;
  private const int _ORIGIN_X = 41;
  private const int _ORIGIN_Y = 49;
  private const int _DATUM = 57;
  private const int _PROJECTION = 73;
  private const int _NAME_LENGTH = 16;

  private const string _EPSG_PREFIX = "epsg:";

  public static EcwPlace ReadPlace(ReadOnlySpan<byte> header) {
    var datum = _ReadName(header.Slice(_DATUM, _NAME_LENGTH));
    var projection = _ReadName(header.Slice(_PROJECTION, _NAME_LENGTH));
    return new(
      BinaryPrimitives.ReadDoubleLittleEndian(header[_ORIGIN_X..]),
      BinaryPrimitives.ReadDoubleLittleEndian(header[_ORIGIN_Y..]),
      BinaryPrimitives.ReadDoubleLittleEndian(header[_CELL_WIDTH..]),
      BinaryPrimitives.ReadDoubleLittleEndian(header[_CELL_HEIGHT..]),
      (EcwCellUnit)header[_UNIT],
      datum,
      projection
    ) { Epsg = _FindEpsg(datum, projection) };
  }

  public static void WritePlace(Span<byte> header, EcwPlace place) {
    header[_UNIT] = (byte)place.Unit;
    BinaryPrimitives.WriteDoubleLittleEndian(header[_CELL_WIDTH..], place.CellWidth);
    BinaryPrimitives.WriteDoubleLittleEndian(header[_CELL_HEIGHT..], place.CellHeight);
    BinaryPrimitives.WriteDoubleLittleEndian(header[_ORIGIN_X..], place.OriginX);
    BinaryPrimitives.WriteDoubleLittleEndian(header[_ORIGIN_Y..], place.OriginY);

    // A system that is only known by its number is named by it.
    var byNumber = place is { Epsg: { } epsg, Projection: EcwPlace.Nowhere or "" } ? _EPSG_PREFIX + epsg.ToString(CultureInfo.InvariantCulture) : null;
    _WriteName(header.Slice(_DATUM, _NAME_LENGTH), byNumber ?? place.Datum);
    _WriteName(header.Slice(_PROJECTION, _NAME_LENGTH), byNumber ?? place.Projection);
  }

  private static string _ReadName(ReadOnlySpan<byte> field) {
    var end = field.IndexOf((byte)0);
    return Encoding.Latin1.GetString(end < 0 ? field : field[..end]);
  }

  private static void _WriteName(Span<byte> field, string name) {
    if (name.Length >= field.Length)
      throw new InvalidDataException($"ECW files cannot hold the name \"{name}\": it has more than {field.Length - 1} characters.");

    Encoding.Latin1.GetBytes(name, field);
  }

  /// <summary>Knows the systems named by number, latitude and longitude, and the UTM zones of WGS 84.</summary>
  private static int? _FindEpsg(string datum, string projection) {
    if (projection.StartsWith(_EPSG_PREFIX, StringComparison.OrdinalIgnoreCase))
      return int.TryParse(projection.AsSpan(_EPSG_PREFIX.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    if (datum != "WGS84")
      return null;

    if (projection == "GEODETIC")
      return 4326;

    if (projection.Length != 6 || !int.TryParse(projection.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var zone) || zone is < 1 or > 60)
      return null;

    return projection[..4] switch {
      "NUTM" => 32600 + zone,
      "SUTM" => 32700 + zone,
      _ => null,
    };
  }
}
