using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.HalfLifeSpr;

/// <summary>Reads Half-Life (IDSP version 2) sprites.</summary>
public static class HalfLifeSprReader {

  /// <summary>Frame header: two origin words, width, height.</summary>
  private const int _PICTURE_HEADER = 16;

  /// <summary>More pictures than any engine loads; a count past it is damage, not a sprite.</summary>
  private const int _MAX_PICTURES = 1 << 16;

  public static HalfLifeSprFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Half-Life sprite file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static HalfLifeSprFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static HalfLifeSprFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  internal static uint ReadUInt32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
  private static int _ReadInt32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt32LittleEndian(data[at..]);
  private static float _ReadSingle(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadSingleLittleEndian(data[at..]);

  public static HalfLifeSprFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HalfLifeSprFile.HeaderSize + 2)
      throw new InvalidDataException("Data too small for a Half-Life sprite header.");

    if (ReadUInt32(data, 0) != HalfLifeSprFile.Magic)
      throw new InvalidDataException("Not a sprite: no IDSP signature.");

    var version = _ReadInt32(data, 4);
    if (version != HalfLifeSprFile.Version)
      throw new InvalidDataException($"Sprite version {version} is not Half-Life's 2 (Quake sprites are 1).");

    var texFormat = _ReadInt32(data, 12);
    if (texFormat is < 0 or > 3)
      throw new InvalidDataException($"Unknown sprite texture format {texFormat}.");

    var frameCount = _ReadInt32(data, 28);
    if (frameCount < 1 || frameCount > _MAX_PICTURES)
      throw new InvalidDataException($"Invalid sprite frame count {frameCount}.");

    var colours = BinaryPrimitives.ReadInt16LittleEndian(data[HalfLifeSprFile.HeaderSize..]);
    if (colours is < 1 or > 256)
      throw new InvalidDataException($"Sprite palette of {colours} colours; 1 to 256 are allowed.");

    var at = HalfLifeSprFile.HeaderSize + 2;
    if (data.Length - at < colours * 3)
      throw new InvalidDataException("Sprite palette runs past the end of the file.");

    var palette = data.Slice(at, colours * 3).ToArray();
    at += colours * 3;

    var frames = new List<HalfLifeSprFrame>(Math.Min(frameCount, (data.Length - at) / 4 + 1));
    var pictures = 0;
    for (var f = 0; f < frameCount; ++f) {
      _Need(data, at, 4, "frame type");
      var type = _ReadInt32(data, at);
      at += 4;
      switch (type) {
        case (int)HalfLifeSprFrameType.Single:
          frames.Add(new(HalfLifeSprFrameType.Single, [], [_ReadPicture(data, ref at)]));
          ++pictures;
          break;
        case (int)HalfLifeSprFrameType.Group:
        case (int)HalfLifeSprFrameType.Angled: {
          _Need(data, at, 4, "group header");
          var count = _ReadInt32(data, at);
          at += 4;
          if (count < 1 || count > _MAX_PICTURES - pictures || (long)count * (4 + _PICTURE_HEADER) > data.Length - at)
            throw new InvalidDataException($"Sprite group of {count} pictures does not fit the file.");

          if (type == (int)HalfLifeSprFrameType.Angled && count != 8)
            throw new InvalidDataException($"An angled sprite group holds 8 pictures, not {count}.");

          var intervals = new float[count];
          for (var i = 0; i < count; ++i)
            intervals[i] = _ReadSingle(data, at + 4 * i);

          at += 4 * count;
          var members = new HalfLifeSprPicture[count];
          for (var i = 0; i < count; ++i)
            members[i] = _ReadPicture(data, ref at);

          pictures += count;
          frames.Add(new((HalfLifeSprFrameType)type, intervals, members));
          break;
        }
        default:
          throw new InvalidDataException($"Unknown sprite frame type {type}.");
      }
    }

    return new() {
      SpriteType = _ReadInt32(data, 8),
      TextureFormat = (HalfLifeSprTextureFormat)texFormat,
      BoundingRadius = _ReadSingle(data, 16),
      MaxWidth = _ReadInt32(data, 20),
      MaxHeight = _ReadInt32(data, 24),
      BeamLength = _ReadSingle(data, 32),
      SyncType = _ReadInt32(data, 36),
      Palette = palette,
      Frames = frames,
    };
  }

  private static void _Need(ReadOnlySpan<byte> data, int at, long bytes, string what) {
    if (bytes > data.Length - at)
      throw new InvalidDataException($"Sprite {what} runs past the end of the file.");
  }

  private static HalfLifeSprPicture _ReadPicture(ReadOnlySpan<byte> data, ref int at) {
    _Need(data, at, _PICTURE_HEADER, "frame header");
    var originX = _ReadInt32(data, at);
    var originY = _ReadInt32(data, at + 4);
    var width = _ReadInt32(data, at + 8);
    var height = _ReadInt32(data, at + 12);
    at += _PICTURE_HEADER;
    if (width < 1 || height < 1)
      throw new InvalidDataException($"Sprite frame of {width}x{height} has no area.");

    var size = (long)width * height;
    _Need(data, at, size, "frame pixels");
    var pixels = data.Slice(at, (int)size).ToArray();
    at += (int)size;
    return new(originX, originY, width, height, pixels);
  }
}
