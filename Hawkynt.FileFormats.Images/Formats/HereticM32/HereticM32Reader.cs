using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.HereticM32;

/// <summary>Reads Heretic II / Soldier of Fortune 32-bit textures from bytes, streams, or file paths.</summary>
public static class HereticM32Reader {

  /// <summary>The largest side a level may state; the games never exceed a few hundred pixels.</summary>
  private const int _MAX_SIDE = 0x8000;

  public static HereticM32File FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("M32 texture not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static HereticM32File FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static HereticM32File FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static HereticM32File FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HereticM32File.HeaderSize)
      throw new InvalidDataException($"Data too small for an M32 texture (got {data.Length} bytes, the header alone is {HereticM32File.HeaderSize}).");

    var version = BinaryPrimitives.ReadInt32LittleEndian(data);
    if (version != HereticM32File.Version)
      throw new InvalidDataException($"An M32 texture states version {HereticM32File.Version}; this file states {version}.");

    // Every level is validated against the payload before anything is allocated.
    Span<(int Width, int Height, int Offset)> levels = stackalloc (int, int, int)[HereticM32File.Levels];
    var count = 0;
    for (; count < HereticM32File.Levels; ++count) {
      var width = BinaryPrimitives.ReadUInt32LittleEndian(data[(HereticM32File.WidthsOffset + count * 4)..]);
      if (width == 0)
        break;

      var height = BinaryPrimitives.ReadUInt32LittleEndian(data[(HereticM32File.HeightsOffset + count * 4)..]);
      var offset = BinaryPrimitives.ReadUInt32LittleEndian(data[(HereticM32File.OffsetsOffset + count * 4)..]);
      if (width > _MAX_SIDE || height is 0 or > _MAX_SIDE)
        throw new InvalidDataException($"M32 level {count} states {width}x{height}, which is no size.");

      var size = (long)width * height * 4;
      if (offset > data.Length || size > data.Length - offset)
        throw new InvalidDataException($"M32 level {count} needs {size} bytes from {offset}; this file is {data.Length}.");

      levels[count] = ((int)width, (int)height, (int)offset);
    }

    if (count == 0)
      throw new InvalidDataException("An M32 texture states no mipmap levels.");

    var mipMaps = new List<HereticM32MipLevel>(count - 1);
    for (var i = 1; i < count; ++i) {
      var (w, h, at) = levels[i];
      mipMaps.Add(new(w, h, data.Slice(at, w * h * 4).ToArray()));
    }

    var first = levels[0];
    var surface = data[HereticM32File.SurfaceOffset..];
    var detail = data[(HereticM32File.DetailOffset + HereticM32File.NameLength)..];
    return new() {
      Name = _Name(data, 4),
      AltName = _Name(data, 4 + HereticM32File.NameLength),
      AnimName = _Name(data, 4 + 2 * HereticM32File.NameLength),
      DamageName = _Name(data, 4 + 3 * HereticM32File.NameLength),
      Width = first.Width,
      Height = first.Height,
      PixelData = data.Slice(first.Offset, first.Width * first.Height * 4).ToArray(),
      MipMaps = mipMaps,
      Flags = BinaryPrimitives.ReadInt32LittleEndian(surface),
      Contents = BinaryPrimitives.ReadInt32LittleEndian(surface[4..]),
      Value = BinaryPrimitives.ReadInt32LittleEndian(surface[8..]),
      ScaleX = BinaryPrimitives.ReadSingleLittleEndian(surface[12..]),
      ScaleY = BinaryPrimitives.ReadSingleLittleEndian(surface[16..]),
      MipScale = BinaryPrimitives.ReadInt32LittleEndian(surface[20..]),
      DetailName = _Name(data, HereticM32File.DetailOffset),
      DetailScaleX = BinaryPrimitives.ReadSingleLittleEndian(detail),
      DetailScaleY = BinaryPrimitives.ReadSingleLittleEndian(detail[4..]),
      DetailU = BinaryPrimitives.ReadSingleLittleEndian(detail[8..]),
      DetailV = BinaryPrimitives.ReadSingleLittleEndian(detail[12..]),
      DetailAlpha = BinaryPrimitives.ReadSingleLittleEndian(detail[16..]),
      DetailSourceBlendMode = BinaryPrimitives.ReadInt32LittleEndian(detail[20..]),
      DetailDestinationBlendMode = BinaryPrimitives.ReadInt32LittleEndian(detail[24..]),
      Tail = data.Slice(HereticM32File.TailOffset, HereticM32File.TailLength).ToArray(),
    };
  }

  /// <summary>A NUL-terminated name in a fixed field.</summary>
  private static string _Name(ReadOnlySpan<byte> data, int offset) {
    var field = data.Slice(offset, HereticM32File.NameLength);
    var end = field.IndexOf((byte)0);
    return Encoding.Latin1.GetString(end < 0 ? field : field[..end]);
  }
}
