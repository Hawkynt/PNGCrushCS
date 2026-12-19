using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.BRenderPix;

/// <summary>Reads BRender binary pixelmap files.</summary>
public static class BRenderPixReader {

  internal const uint ChunkEnd = 0x00;
  internal const uint ChunkOldPixelmap = 0x03;
  internal const uint ChunkFileInfo = 0x12;
  internal const uint ChunkPixels = 0x21;
  internal const uint ChunkAddMap = 0x22;
  internal const uint ChunkPixelmap = 0x3D;

  /// <summary><c>FILE_TYPE_PIXELMAP</c> in the FILE_INFO chunk.</summary>
  internal const uint FileTypePixelmap = 2;

  /// <summary>The datafile version BRender writes and reads.</summary>
  internal const uint FileVersion = 2;

  internal const int FileInfoSize = 16;

  /// <summary>Type, row bytes, width, height and the two origin words, before the optional mip offset.</summary>
  private const int _OLD_HEADER_FIXED = 11;

  /// <summary>The header fields of one pixelmap chunk.</summary>
  internal readonly record struct Header(BRenderPixelType Type, int Width, int Height, int OriginX, int OriginY, int MipOffset, string Identifier);

  /// <summary>Reads the pixelmap and, when it has no colour map of its own, the palette beside it.</summary>
  /// <remarks>
  /// BRender programs load their palette as a separate pixelmap file. The reader takes a <c>.pal</c>
  /// of the same name first, then <c>std.pal</c> in the same folder, the palette Argonaut shipped
  /// and the one BRender's documentation assumes; otherwise the built-in copy of <c>std.pal</c> is used.
  /// </remarks>
  public static BRenderPixFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("BRender pixelmap file not found.", file.FullName);

    var result = FromSpan(File.ReadAllBytes(file.FullName));
    if (!_NeedsPalette(result))
      return result;

    var palette = _FindPalette(file);
    if (palette == null)
      return result;

    var maps = new List<BRenderPixelmap>(result.Pixelmaps.Count);
    foreach (var map in result.Pixelmaps)
      maps.Add(map is { Type: BRenderPixelType.Index8, Palette: null } ? map with { Palette = palette } : map);

    return new() { Pixelmaps = maps };
  }

  public static BRenderPixFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static BRenderPixFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static BRenderPixFile FromSpan(ReadOnlySpan<byte> data) {
    _CheckFileInfo(data);

    var result = new List<BRenderPixelmap>();
    var stack = new List<(Header Header, byte[]? Pixels, byte[]? Palette)>();
    var at = FileInfoSize;
    while (at < data.Length) {
      if (data.Length - at < 8)
        throw new InvalidDataException("BRender chunk header is truncated.");

      var id = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
      var length = BinaryPrimitives.ReadUInt32BigEndian(data[(at + 4)..]);
      at += 8;
      if (length > (uint)(data.Length - at))
        throw new InvalidDataException($"BRender chunk 0x{id:X2} of {length} bytes runs past the end of the file.");

      var body = data.Slice(at, (int)length);
      at += (int)length;
      switch (id) {
        case ChunkOldPixelmap:
        case ChunkPixelmap:
          stack.Add((_ParseHeader(body, id == ChunkPixelmap), null, null));
          break;
        case ChunkPixels: {
          if (stack.Count == 0)
            throw new InvalidDataException("BRender PIXELS chunk without a pixelmap.");

          var top = stack[^1];
          stack[^1] = top with { Pixels = _ReadPixels(body, top.Header) };
          break;
        }
        case ChunkAddMap: {
          if (stack.Count < 2)
            throw new InvalidDataException("BRender ADD_MAP chunk without a pixelmap and a colour map.");

          var map = stack[^1];
          stack.RemoveAt(stack.Count - 1);
          var top = stack[^1];
          stack[^1] = top with { Palette = _ToPalette(map.Header, map.Pixels) };
          break;
        }
        case ChunkEnd:
          if (stack.Count > 0) {
            result.Add(_Complete(stack[^1]));
            stack.RemoveAt(stack.Count - 1);
          }

          break;
        // BRender's chunk interpreter steps over chunks it has no handler for; so does this.
      }
    }

    if (stack.Count > 0)
      result.Add(_Complete(stack[^1]));

    if (result.Count == 0)
      throw new InvalidDataException("BRender file holds no pixelmap.");

    return new() { Pixelmaps = result };
  }

  /// <summary>Whether the bytes start a binary pixelmap file and its first pixelmap header is readable.</summary>
  internal static Header? ReadFirstHeader(ReadOnlySpan<byte> data) {
    try {
      _CheckFileInfo(data);
      if (data.Length < FileInfoSize + 8)
        return null;

      var id = BinaryPrimitives.ReadUInt32BigEndian(data[FileInfoSize..]);
      var length = BinaryPrimitives.ReadUInt32BigEndian(data[(FileInfoSize + 4)..]);
      if (id is not (ChunkOldPixelmap or ChunkPixelmap) || length > (uint)(data.Length - FileInfoSize - 8))
        return null;

      return _ParseHeader(data.Slice(FileInfoSize + 8, (int)length), id == ChunkPixelmap);
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Bytes a pixel takes in the file, which is also the element size of its PIXELS block.</summary>
  internal static int BytesPerPixel(BRenderPixelType type) => type switch {
    BRenderPixelType.Index8 or BRenderPixelType.Alpha8 => 1,
    BRenderPixelType.Rgb555 or BRenderPixelType.Rgb565 or BRenderPixelType.Bgr555 or BRenderPixelType.Rgba4444 => 2,
    BRenderPixelType.Rgb888 => 3,
    _ => 4,
  };

  private static void _CheckFileInfo(ReadOnlySpan<byte> data) {
    if (data.Length < FileInfoSize)
      throw new InvalidDataException("Data too small for a BRender file header.");

    if (BinaryPrimitives.ReadUInt32BigEndian(data) != ChunkFileInfo || BinaryPrimitives.ReadUInt32BigEndian(data[4..]) != 8)
      throw new InvalidDataException("Not a binary BRender datafile: no FILE_INFO chunk.");

    var type = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
    if (type != FileTypePixelmap)
      throw new InvalidDataException($"BRender file type {type} is not a pixelmap file.");

    var version = BinaryPrimitives.ReadUInt32BigEndian(data[12..]);
    if (version != FileVersion)
      throw new InvalidDataException($"Unsupported BRender datafile version {version}.");
  }

  private static Header _ParseHeader(ReadOnlySpan<byte> body, bool hasMipOffset) {
    var fixedSize = _OLD_HEADER_FIXED + (hasMipOffset ? 2 : 0);
    if (body.Length < fixedSize)
      throw new InvalidDataException("BRender pixelmap header is truncated.");

    var type = body[0];
    if (!Enum.IsDefined((BRenderPixelType)type))
      throw new InvalidDataException($"BRender pixel type {type} ({_TypeName(type)}) is not supported.");

    var width = BinaryPrimitives.ReadUInt16BigEndian(body[3..]);
    var height = BinaryPrimitives.ReadUInt16BigEndian(body[5..]);
    if (width == 0 || height == 0)
      throw new InvalidDataException($"BRender pixelmap has no area ({width}x{height}).");

    var name = body[fixedSize..];
    var end = name.IndexOf((byte)0);
    return new(
      (BRenderPixelType)type, width, height,
      BinaryPrimitives.ReadUInt16BigEndian(body[7..]), BinaryPrimitives.ReadUInt16BigEndian(body[9..]),
      hasMipOffset ? BinaryPrimitives.ReadUInt16BigEndian(body[11..]) : 0,
      Encoding.Latin1.GetString(end < 0 ? name : name[..end]));
  }

  private static byte[] _ReadPixels(ReadOnlySpan<byte> body, Header header) {
    if (body.Length < 8)
      throw new InvalidDataException("BRender PIXELS block header is truncated.");

    var count = BinaryPrimitives.ReadUInt32BigEndian(body);
    var size = BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
    var expectedSize = BytesPerPixel(header.Type);
    if (size != expectedSize)
      throw new InvalidDataException($"BRender PIXELS element size {size} does not match pixel type {header.Type} ({expectedSize}).");

    // A mipmapped pixelmap carries its smaller levels after the first; only the first is kept.
    var needed = (long)header.Width * header.Height * expectedSize;
    if ((long)count * size > body.Length - 8 || (long)count * size < needed)
      throw new InvalidDataException($"BRender PIXELS block of {count} elements does not hold a {header.Width}x{header.Height} pixelmap.");

    return body.Slice(8, (int)needed).ToArray();
  }

  private static byte[] _ToPalette(Header header, byte[]? pixels) {
    if (pixels == null)
      throw new InvalidDataException("BRender colour map has no pixels.");

    var entries = header.Width * header.Height;
    if (entries > 256)
      throw new InvalidDataException($"BRender colour map has {entries} entries; at most 256 are usable.");

    var rgb = new byte[entries * 3];
    switch (header.Type) {
      case BRenderPixelType.Rgbx888:
      case BRenderPixelType.Rgba8888:
        for (var i = 0; i < entries; ++i)
          pixels.AsSpan(i * 4 + 1, 3).CopyTo(rgb.AsSpan(i * 3));
        break;
      case BRenderPixelType.Rgb888:
        pixels.AsSpan(0, rgb.Length).CopyTo(rgb);
        break;
      default:
        throw new InvalidDataException($"BRender colour map of type {header.Type} is not supported.");
    }

    return rgb;
  }

  private static BRenderPixelmap _Complete((Header Header, byte[]? Pixels, byte[]? Palette) entry) {
    var h = entry.Header;
    if (entry.Pixels == null)
      throw new InvalidDataException($"BRender pixelmap \"{h.Identifier}\" has no pixels.");

    return new(h.Identifier, h.Type, h.Width, h.Height, h.OriginX, h.OriginY, entry.Pixels, entry.Palette);
  }

  private static bool _NeedsPalette(BRenderPixFile file) {
    foreach (var map in file.Pixelmaps)
      if (map is { Type: BRenderPixelType.Index8, Palette: null })
        return true;

    return false;
  }

  private static byte[]? _FindPalette(FileInfo file) {
    var candidates = new List<string> { Path.ChangeExtension(file.FullName, ".pal") };
    if (file.DirectoryName is { } directory)
      foreach (var name in (string[])["std.pal", "STD.PAL", "Std.pal"])
        candidates.Add(Path.Combine(directory, name));

    foreach (var path in candidates) {
      if (string.Equals(path, file.FullName, StringComparison.Ordinal) || !File.Exists(path))
        continue;

      try {
        var map = FromSpan(File.ReadAllBytes(path)).Pixelmaps[0];
        if (map.Type is BRenderPixelType.Rgbx888 or BRenderPixelType.Rgba8888 or BRenderPixelType.Rgb888 && map.Width * map.Height <= 256)
          return _ToPalette(new(map.Type, map.Width, map.Height, 0, 0, 0, map.Identifier), map.Pixels);
      } catch (InvalidDataException) {
        // Not a palette pixelmap; keep looking.
      }
    }

    return null;
  }

  private static string _TypeName(byte type) => type switch {
    0 => "INDEX_1",
    1 => "INDEX_2",
    2 => "INDEX_4",
    9 => "YUYV_8888",
    10 => "YUV_888",
    11 => "DEPTH_16",
    12 => "DEPTH_32",
    14 => "INDEXA_88",
    15 => "NORMAL_INDEX_8",
    16 => "NORMAL_XYZ",
    19 => "RBG_bab",
    20 => "RBG_1aba",
    21 => "RGB_332",
    22 => "DEPTH_8",
    23 => "ARGB_8888",
    24 => "ALPHA_4",
    25 => "INDEXA_44",
    26 => "DEPTH_15",
    27 => "DEPTH_31",
    28 => "DEPTH_FP16",
    29 => "DEPTH_FP15",
    30 => "RGBA_5551",
    31 => "ARGB_1555",
    32 => "ARGB_4444",
    _ => "unknown",
  };
}
