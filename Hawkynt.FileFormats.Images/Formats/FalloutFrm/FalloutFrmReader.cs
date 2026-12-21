using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.FalloutFrm;

/// <summary>Reads Fallout FRM sprites, and the palette the engine would find beside them.</summary>
public static class FalloutFrmReader {

  /// <summary>Reads the sprite and the first palette found the way the engine looks for one.</summary>
  /// <remarks>
  /// A <c>.pal</c> of the sprite's own name first, as interface screens carry; then <c>color.pal</c>
  /// in the sprite's folder or any folder above it, since art sits in <c>art/&lt;type&gt;/</c> below
  /// the data root that holds the game palette.
  /// </remarks>
  public static FalloutFrmFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("FRM file not found.", file.FullName);

    var sprite = FromSpan(File.ReadAllBytes(file.FullName));
    var palette = _FindPalette(file);
    return palette == null ? sprite : sprite with { Palette = palette };
  }

  public static FalloutFrmFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static FalloutFrmFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static FalloutFrmFile FromSpan(ReadOnlySpan<byte> data) => _Parse(data, out var error) ?? throw new InvalidDataException(error);

  /// <summary>Whether the bytes are a complete, consistent FRM sprite.</summary>
  public static bool IsValid(ReadOnlySpan<byte> data) => _Parse(data, out _, validateOnly: true) != null;

  internal static uint ReadUInt32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
  internal static ushort ReadUInt16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data[at..]);
  private static short _ReadInt16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt16BigEndian(data[at..]);

  private static FalloutFrmFile? _Parse(ReadOnlySpan<byte> data, out string error, bool validateOnly = false) {
    error = string.Empty;
    if (data.Length < FalloutFrmFile.HeaderSize + FalloutFrmFile.FrameHeaderSize) {
      error = "Data too small for an FRM header and a frame.";
      return null;
    }

    var version = ReadUInt32(data, 0);
    if (version != FalloutFrmFile.SupportedVersion) {
      error = $"Unsupported FRM version {version}; released art carries 4.";
      return null;
    }

    var perDirection = ReadUInt16(data, 8);
    if (perDirection == 0) {
      error = "FRM declares no frames.";
      return null;
    }

    var shiftX = new short[FalloutFrmFile.RotationCount];
    var shiftY = new short[FalloutFrmFile.RotationCount];
    var offsets = new uint[FalloutFrmFile.RotationCount];
    for (var r = 0; r < FalloutFrmFile.RotationCount; ++r) {
      shiftX[r] = _ReadInt16(data, 0x0A + 2 * r);
      shiftY[r] = _ReadInt16(data, 0x16 + 2 * r);
      offsets[r] = ReadUInt32(data, 0x22 + 4 * r);
    }

    // The engine measures the frame area from the file's length and ignores the declared size
    // unless it is negative: split rotation files repeat the six-file total, some mods state 0.
    if ((int)ReadUInt32(data, 0x3A) < 0) {
      error = "FRM declares a negative frame area size.";
      return null;
    }

    var payload = data[FalloutFrmFile.HeaderSize..];
    var distinct = new List<uint>(FalloutFrmFile.RotationCount);
    var map = new int[FalloutFrmFile.RotationCount];
    for (var r = 0; r < FalloutFrmFile.RotationCount; ++r) {
      if (r > 0 && offsets[r] < offsets[r - 1]) {
        error = "FRM rotation offsets decrease.";
        return null;
      }

      var at = distinct.IndexOf(offsets[r]);
      if (at < 0) {
        at = distinct.Count;
        distinct.Add(offsets[r]);
      }

      map[r] = at;
    }

    var frames = new List<FalloutFrmFrame>(validateOnly ? 0 : Math.Min(distinct.Count * perDirection, payload.Length / FalloutFrmFile.FrameHeaderSize));
    foreach (var start in distinct) {
      var position = (long)start;
      for (var f = 0; f < perDirection; ++f) {
        if (position + FalloutFrmFile.FrameHeaderSize > payload.Length) {
          error = "FRM frame header runs past the end of the file.";
          return null;
        }

        var at = (int)position;
        int width = ReadUInt16(payload, at);
        int height = ReadUInt16(payload, at + 2);
        var size = ReadUInt32(payload, at + 4);
        if (size != (uint)(width * height)) {
          error = $"FRM frame size {size} is not its {width}x{height} pixels.";
          return null;
        }

        position += FalloutFrmFile.FrameHeaderSize;
        if (position + size > payload.Length) {
          error = "FRM frame pixels run past the end of the file.";
          return null;
        }

        if (!validateOnly)
          frames.Add(new(width, height, _ReadInt16(payload, at + 8), _ReadInt16(payload, at + 10), payload.Slice((int)position, (int)size).ToArray()));

        position += size;
      }
    }

    return new FalloutFrmFile {
      Version = version,
      FramesPerSecond = ReadUInt16(data, 4),
      ActionFrame = ReadUInt16(data, 6),
      FramesPerDirection = perDirection,
      ShiftX = shiftX,
      ShiftY = shiftY,
      DirectionMap = map,
      Frames = frames,
    };
  }

  private static byte[]? _FindPalette(FileInfo file) {
    var directory = file.Directory;
    if (directory == null)
      return null;

    var own = new FileInfo(Path.ChangeExtension(file.FullName, FalloutFrmFile.CompanionExtension));
    if (FalloutPalette.TryRead(own) is { } palette)
      return palette;

    for (var level = 0; directory != null && level < 4; ++level, directory = directory.Parent)
      foreach (var name in (string[])["color.pal", "COLOR.PAL", "Color.pal"])
        if (FalloutPalette.TryRead(new FileInfo(Path.Combine(directory.FullName, name))) is { } found)
          return found;

    return null;
  }
}
