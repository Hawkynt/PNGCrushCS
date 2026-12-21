using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.DoomPicture;

/// <summary>Reads Doom pictures, tall ones included.</summary>
public static class DoomPictureReader {

  /// <summary>The <c>topdelta</c> that ends a column.</summary>
  internal const byte EndOfColumn = 0xFF;

  /// <summary>Pixels a picture may have; Doom's own are far smaller.</summary>
  private const long _MAX_PIXELS = 1L << 26;

  /// <summary>Names a palette lump beside the picture may have, looked for in this order.</summary>
  private static readonly string[] _PaletteNames = ["PLAYPAL.lmp", "playpal.lmp", "PLAYPAL", "playpal", "PLAYPAL.pal", "playpal.pal"];

  /// <summary>Reads the picture and, from the same folder, a PLAYPAL lump if there is one.</summary>
  public static DoomPictureFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Doom picture not found.", file.FullName);

    var picture = FromSpan(File.ReadAllBytes(file.FullName));
    if (file.DirectoryName is not { } directory)
      return picture;

    foreach (var name in _PaletteNames) {
      var candidate = new FileInfo(Path.Combine(directory, name));
      if (candidate.Exists && candidate.Length >= DoomPlaypal.PaletteSize && candidate.Length <= 64 * 1024)
        return picture with { Palette = DoomPlaypal.FromLump(File.ReadAllBytes(candidate.FullName)) };
    }

    return picture;
  }

  public static DoomPictureFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static DoomPictureFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static DoomPictureFile FromSpan(ReadOnlySpan<byte> data) {
    var (width, height) = _Validate(data, out var error);
    if (error != null)
      throw new InvalidDataException(error);

    var pixels = new byte[width * height];
    var opaque = new bool[width * height];
    for (var x = 0; x < width; ++x)
      _WalkColumn(data, _ColumnOffset(data, x), height, (y, value) => {
        pixels[y * width + x] = value;
        opaque[y * width + x] = true;
      });

    return new() {
      Width = width,
      Height = height,
      LeftOffset = ReadInt16(data, 4),
      TopOffset = ReadInt16(data, 6),
      Pixels = pixels,
      Opaque = opaque,
    };
  }

  /// <summary>Whether the bytes are a complete picture, checked without decoding it.</summary>
  public static bool IsValid(ReadOnlySpan<byte> data) {
    _Validate(data, out var error);
    return error == null;
  }

  internal static short ReadInt16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt16LittleEndian(data[at..]);

  private static int _ColumnOffset(ReadOnlySpan<byte> data, int x)
    => (int)BinaryPrimitives.ReadUInt32LittleEndian(data[(DoomPictureFile.HeaderSize + 4 * x)..]);

  private static (int Width, int Height) _Validate(ReadOnlySpan<byte> data, out string? error) {
    error = null;
    if (data.Length < DoomPictureFile.HeaderSize + 5) {
      error = "Data too small for a Doom picture.";
      return default;
    }

    int width = ReadInt16(data, 0);
    int height = ReadInt16(data, 2);
    if (width < 1 || height < 1) {
      error = $"A Doom picture of {width}x{height} has no area.";
      return default;
    }

    // Every column needs its four-byte offset and at least its end marker.
    var tableEnd = DoomPictureFile.HeaderSize + 4L * width;
    if (tableEnd + 1 > data.Length) {
      error = $"Column table of {width} columns runs past the end of the data.";
      return default;
    }

    if ((long)width * height > _MAX_PIXELS) {
      error = $"A Doom picture of {width}x{height} is larger than any the games draw.";
      return default;
    }

    for (var x = 0; x < width; ++x) {
      var offset = BinaryPrimitives.ReadUInt32LittleEndian(data[(DoomPictureFile.HeaderSize + 4 * x)..]);
      if (offset < tableEnd || offset >= data.Length) {
        error = $"Column {x} starts at {offset}, outside the column data.";
        return default;
      }

      if (!_WalkColumn(data, (int)offset, height, null)) {
        error = $"Column {x} runs past the end of the data.";
        return default;
      }
    }

    return (width, height);
  }

  /// <summary>
  /// Visits a column's posts. A <c>topdelta</c> not above the previous post's top is added to it
  /// (DeePsea's tall pictures); otherwise it is the row itself. Rows outside the picture are
  /// skipped, as the games clip them.
  /// </summary>
  private static bool _WalkColumn(ReadOnlySpan<byte> data, int at, int height, Action<int, byte>? pixel) {
    var top = -1;
    while (true) {
      if (at >= data.Length)
        return false;

      var delta = data[at];
      if (delta == EndOfColumn)
        return true;

      if (at + 3 > data.Length)
        return false;

      top = delta <= top ? top + delta : delta;
      var length = data[at + 1];
      var start = at + 3;
      if (start + length + 1 > data.Length)
        return false;

      if (pixel != null)
        for (var i = 0; i < length; ++i)
          if (top + i < height)
            pixel(top + i, data[start + i]);

      at = start + length + 1;
    }
  }
}
