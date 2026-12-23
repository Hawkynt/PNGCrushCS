using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Gvr;

/// <summary>Reads Sega GVR textures from bytes, streams, or file paths.</summary>
public static class GvrReader {

  /// <summary>Size of the GVRT header up to the pixels.</summary>
  internal const int GvrtHeaderSize = 16;

  /// <summary>The largest side accepted; GX textures stop at 1024.</summary>
  private const int _MAX_SIDE = 0x2000;

  /// <summary>Reads a texture and, when its palette is external, the .gvp beside it.</summary>
  public static GvrFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("GVR texture not found.", file.FullName);

    var texture = FromBytes(File.ReadAllBytes(file.FullName));
    if (!texture.Flags.HasFlag(GvrFlags.ExternalPalette) || GxTextureCodec.PaletteEntries(texture.Format) == 0)
      return texture;

    var sidecar = new FileInfo(Path.ChangeExtension(file.FullName, ".gvp"));
    return sidecar.Exists && sidecar.Length < 1 << 20 && TryReadPalette(File.ReadAllBytes(sidecar.FullName), out var format, out var palette)
      ? texture with { PaletteFormat = format, PaletteData = palette }
      : texture;
  }

  public static GvrFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static GvrFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Where the GVRT chunk starts: at 0, or after a GBIX/GCIX chunk; −1 when there is none.</summary>
  /// <remarks>
  /// The GBIX length is not trusted on its own: a chunk is tried at eight plus its stated length and,
  /// failing that, at 16, the size every known writer gives it.
  /// </remarks>
  internal static int FindGvrt(ReadOnlySpan<byte> data) {
    if (data.Length < GvrtHeaderSize)
      return -1;

    if (data.StartsWith("GVRT"u8))
      return 0;

    if (!data.StartsWith("GBIX"u8) && !data.StartsWith("GCIX"u8))
      return -1;

    var stated = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    if (stated <= 64 && data.Length >= 8 + stated + GvrtHeaderSize && data[(8 + (int)stated)..].StartsWith("GVRT"u8))
      return 8 + (int)stated;

    return data.Length >= 16 + GvrtHeaderSize && data[16..].StartsWith("GVRT"u8) ? 16 : -1;
  }

  public static GvrFile FromSpan(ReadOnlySpan<byte> data) {
    var at = FindGvrt(data);
    if (at < 0)
      throw new InvalidDataException("Not a GVR texture: no GVRT chunk at the start or after a GBIX/GCIX chunk.");

    var kind = at == 0 ? GvrGlobalIndexKind.None : data[1] == (byte)'B' ? GvrGlobalIndexKind.Gbix : GvrGlobalIndexKind.Gcix;
    var globalIndex = at >= 12 ? BinaryPrimitives.ReadUInt32BigEndian(data[8..]) : 0u;

    var header = data[at..];
    var flags = (GvrFlags)(header[0x0A] & 0x0F);
    var paletteFormat = (GxPaletteFormat)(header[0x0A] >> 4);
    var format = (GxTextureFormat)header[0x0B];
    var width = BinaryPrimitives.ReadUInt16BigEndian(header[0x0C..]);
    var height = BinaryPrimitives.ReadUInt16BigEndian(header[0x0E..]);

    if (!GxTextureCodec.IsKnown(format))
      throw new InvalidDataException($"GVR data format 0x{(byte)format:X2} is not a known GX format.");

    if (width is 0 or > _MAX_SIDE || height is 0 or > _MAX_SIDE)
      throw new InvalidDataException($"A GVR texture of {width}x{height} is no size.");

    var remaining = header[GvrtHeaderSize..];
    byte[]? palette = null;
    var entries = GxTextureCodec.PaletteEntries(format);
    if (entries > 0 && flags.HasFlag(GvrFlags.InternalPalette)) {
      if (!GxTextureCodec.IsKnown(paletteFormat))
        throw new InvalidDataException($"GVR palette format 0x{(byte)paletteFormat:X} is not a known GX palette format.");

      if (remaining.Length < entries * 2)
        throw new InvalidDataException($"A GVR palette of {entries} colours needs {entries * 2} bytes; {remaining.Length} remain.");

      palette = remaining[..(entries * 2)].ToArray();
      remaining = remaining[(entries * 2)..];
    }

    var size = GxTextureCodec.GetDataSize(format, width, height);
    if (size > remaining.Length)
      throw new InvalidDataException($"A {width}x{height} GVR texture in {format} needs {size} bytes; {remaining.Length} remain.");

    var texture = remaining[..(int)size].ToArray();
    remaining = remaining[(int)size..];

    // Smaller levels follow largest first, each padded to at least 32 bytes; a truncated chain
    // keeps the levels that are complete.
    var mipMaps = new List<byte[]>();
    if (flags.HasFlag(GvrFlags.Mipmaps))
      for (int w = width, h = height; w > 1 || h > 1;) {
        w = Math.Max(1, w >> 1);
        h = Math.Max(1, h >> 1);
        var levelSize = (int)Math.Max(GxTextureCodec.GetDataSize(format, w, h), 32);
        if (levelSize > remaining.Length)
          break;

        mipMaps.Add(remaining[..levelSize].ToArray());
        remaining = remaining[levelSize..];
      }

    return new() {
      GlobalIndexKind = kind,
      GlobalIndex = globalIndex,
      Flags = flags,
      PaletteFormat = paletteFormat,
      Format = format,
      Width = width,
      Height = height,
      PaletteData = palette,
      TextureData = texture,
      MipMaps = [.. mipMaps],
    };
  }

  /// <summary>Reads a GVPL palette: magic, length, a nought, the palette format, four noughts, a big-endian count, the entries.</summary>
  public static bool TryReadPalette(ReadOnlySpan<byte> data, out GxPaletteFormat format, out byte[] palette) {
    format = default;
    palette = [];
    if (data.Length < 16 || !data.StartsWith("GVPL"u8))
      return false;

    format = (GxPaletteFormat)data[9];
    var count = BinaryPrimitives.ReadUInt16BigEndian(data[14..]);
    if (!GxTextureCodec.IsKnown(format) || 16 + count * 2 > data.Length)
      return false;

    palette = data.Slice(16, count * 2).ToArray();
    return true;
  }
}
