using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace FileFormat.Ecw;

/// <summary>The place of a picture of version 3: GeoTIFF tags, each with its number and length before it.</summary>
internal static class EcwGeoTags {

  private const int _PREAMBLE = 5;
  private const ushort _PIXEL_SCALE = 33550;
  private const ushort _TIE_POINT = 33922;
  private const ushort _KEYS = 34735;

  private const ushort _KEY_MODEL = 1024;
  private const ushort _KEY_RASTER = 1025;
  private const ushort _KEY_GEOGRAPHIC = 2048;
  private const ushort _KEY_PROJECTED = 3072;
  private const ushort _MODEL_PROJECTED = 1;
  private const ushort _MODEL_GEOGRAPHIC = 2;
  private const ushort _USER_DEFINED = 32767;

  public static EcwPlace Read(ReadOnlySpan<byte> box) {
    var place = EcwPlace.None with { CellHeight = -1, Unit = EcwCellUnit.Metres };
    if (box.Length < _PREAMBLE)
      return place;

    for (box = box[_PREAMBLE..]; box.Length >= 6;) {
      var tag = BinaryPrimitives.ReadUInt16BigEndian(box);
      var length = BinaryPrimitives.ReadUInt32BigEndian(box[2..]);
      box = box[6..];
      if (length > box.Length)
        break;

      var content = box[..(int)length];
      box = box[content.Length..];
      switch (tag) {
        case _PIXEL_SCALE when content.Length >= 16:
          place = place with {
            CellWidth = BinaryPrimitives.ReadDoubleLittleEndian(content),
            CellHeight = -Math.Abs(BinaryPrimitives.ReadDoubleLittleEndian(content[8..])),
          };
          break;
        case _TIE_POINT when content.Length >= 48:
          place = place with {
            OriginX = BinaryPrimitives.ReadDoubleLittleEndian(content[24..]),
            OriginY = BinaryPrimitives.ReadDoubleLittleEndian(content[32..]),
          };
          break;
        case _KEYS:
          place = _ReadKeys(place, content);
          break;
      }
    }

    return place;
  }

  private static EcwPlace _ReadKeys(EcwPlace place, ReadOnlySpan<byte> content) {
    // The first four values are the header of the keys; each key has four: number, where its value is, how many, value.
    for (var rest = content; rest.Length >= 16; rest = rest[8..]) {
      var key = BinaryPrimitives.ReadUInt16LittleEndian(rest[8..]);
      var location = BinaryPrimitives.ReadUInt16LittleEndian(rest[10..]);
      var value = BinaryPrimitives.ReadUInt16LittleEndian(rest[14..]);
      switch (key) {
        case _KEY_MODEL:
          place = place with { Unit = value == _MODEL_GEOGRAPHIC ? EcwCellUnit.Degrees : EcwCellUnit.Metres };
          break;
        case _KEY_GEOGRAPHIC or _KEY_PROJECTED when location == 0 && value is not (0 or _USER_DEFINED):
          place = place with { Epsg = value, Projection = "EPSG:" + value.ToString(CultureInfo.InvariantCulture) };
          break;
      }
    }

    return place;
  }

  public static byte[] Write(EcwPlace place) {
    var isGeographic = place.Unit == EcwCellUnit.Degrees;
    List<ushort> keys = [1, 1, 0, 2, _KEY_MODEL, 0, 1, isGeographic ? _MODEL_GEOGRAPHIC : _MODEL_PROJECTED, _KEY_RASTER, 0, 1, 1];
    if (place.Epsg is > 0 and < _USER_DEFINED) {
      keys.AddRange([isGeographic ? _KEY_GEOGRAPHIC : _KEY_PROJECTED, 0, 1, (ushort)place.Epsg]);
      ++keys[3];
    }

    List<byte> result = [0, 0, 0, 0, 0];
    _Add(result, _KEYS, CollectionsMarshal.AsSpan(keys), BinaryPrimitives.WriteUInt16LittleEndian);
    _Add(result, _TIE_POINT, [0, 0, 0, place.OriginX, place.OriginY, 0], BinaryPrimitives.WriteDoubleLittleEndian);
    _Add(result, _PIXEL_SCALE, [place.CellWidth, Math.Abs(place.CellHeight), 0], BinaryPrimitives.WriteDoubleLittleEndian);

    var bytes = result.ToArray();
    BinaryPrimitives.WriteInt32BigEndian(bytes, bytes.Length);
    return bytes;
  }

  private delegate void Writer<in T>(Span<byte> target, T value);

  private static void _Add<T>(List<byte> target, ushort tag, ReadOnlySpan<T> values, Writer<T> write) where T : unmanaged {
    var size = Marshal.SizeOf<T>();
    Span<byte> buffer = stackalloc byte[8];
    BinaryPrimitives.WriteUInt16BigEndian(buffer, tag);
    BinaryPrimitives.WriteInt32BigEndian(buffer[2..], size * values.Length);
    target.AddRange(buffer[..6].ToArray());
    foreach (var value in values) {
      write(buffer, value);
      target.AddRange(buffer[..size].ToArray());
    }
  }
}
