using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.DreamcastPvr;

/// <summary>Reads Sega Dreamcast PVR textures from bytes, streams, or file paths.</summary>
public static class DreamcastPvrReader {

  /// <summary>Size of the PVRT header up to the texture data.</summary>
  internal const int PvrtHeaderSize = 16;

  /// <summary>The largest side accepted; the hardware stops at 1024.</summary>
  private const int _MAX_SIDE = 0x2000;

  /// <summary>Reads a texture and, when it is palettized, the .pvp palette beside it.</summary>
  public static DreamcastPvrFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Dreamcast PVR texture not found.", file.FullName);

    var texture = FromBytes(File.ReadAllBytes(file.FullName));
    var bits = DreamcastPvrCodec.IndexBits(texture.DataFormat);
    if (bits == 0)
      return texture;

    var sidecar = new FileInfo(Path.ChangeExtension(file.FullName, ".pvp"));
    return sidecar.Exists && sidecar.Length < 1 << 20 && TryReadPalette(File.ReadAllBytes(sidecar.FullName), 1 << bits, out var palette)
      ? texture with { Palette = palette }
      : texture;
  }

  public static DreamcastPvrFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static DreamcastPvrFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Where the PVRT chunk starts: at 0, or after a GBIX chunk; −1 when there is none.</summary>
  /// <remarks>
  /// The GBIX length is not trusted on its own: some files state nought yet give the chunk 16 bytes.
  /// A PVRT chunk is tried at eight plus the stated length and, failing that, at 16.
  /// </remarks>
  internal static int FindPvrt(ReadOnlySpan<byte> data) {
    if (data.Length < PvrtHeaderSize)
      return -1;

    if (data.StartsWith("PVRT"u8))
      return 0;

    if (!data.StartsWith("GBIX"u8))
      return -1;

    var stated = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    if (stated <= 64 && data.Length >= 8 + stated + PvrtHeaderSize && data[(8 + (int)stated)..].StartsWith("PVRT"u8))
      return 8 + (int)stated;

    return data.Length >= 16 + PvrtHeaderSize && data[16..].StartsWith("PVRT"u8) ? 16 : -1;
  }

  public static DreamcastPvrFile FromSpan(ReadOnlySpan<byte> data) {
    var at = FindPvrt(data);
    if (at < 0)
      throw new InvalidDataException("Not a Dreamcast PVR texture: no PVRT chunk at the start or after a GBIX chunk.");

    var header = data[at..];
    var pixelFormat = (DreamcastPvrPixelFormat)header[8];
    var dataFormat = (DreamcastPvrDataFormat)header[9];
    var width = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);

    if (!DreamcastPvrCodec.IsKnown(dataFormat))
      throw new InvalidDataException($"Dreamcast PVR data format 0x{(byte)dataFormat:X2} is not a known layout.");

    var palettized = DreamcastPvrCodec.IndexBits(dataFormat) > 0;
    if (!palettized && !DreamcastPvrCodec.IsKnownTexel(pixelFormat))
      throw new InvalidDataException($"Dreamcast PVR pixel format 0x{(byte)pixelFormat:X2} is not a known texel format.");

    if (width is 0 or > _MAX_SIDE || height is 0 or > _MAX_SIDE)
      throw new InvalidDataException($"A Dreamcast PVR of {width}x{height} is no size.");

    if (!DreamcastPvrCodec.IsRaster(dataFormat)) {
      if (!DreamcastPvrCodec.IsPowerOfTwo(width) || !DreamcastPvrCodec.IsPowerOfTwo(height))
        throw new InvalidDataException($"A twiddled Dreamcast PVR needs sides that are powers of two; this one is {width}x{height}.");

      if (DreamcastPvrCodec.HasMipmaps(dataFormat) && width != height)
        throw new InvalidDataException($"A Dreamcast PVR with mipmaps must be square; this one is {width}x{height}.");
    }

    var (codebook, mipmaps, main) = DreamcastPvrCodec.Layout(dataFormat, width, height);
    var size = codebook + mipmaps + main;
    var payload = header[PvrtHeaderSize..];
    if (size > payload.Length)
      throw new InvalidDataException($"A {width}x{height} Dreamcast PVR ({dataFormat}) needs {size} bytes of texture data; {payload.Length} remain.");

    return new() {
      HasGlobalIndex = at > 0,
      GlobalIndex = at >= 12 ? BinaryPrimitives.ReadUInt32LittleEndian(data[8..]) : 0,
      PixelFormat = pixelFormat,
      DataFormat = dataFormat,
      Width = width,
      Height = height,
      Data = payload[..(int)size].ToArray(),
    };
  }

  /// <summary>Reads a PVPL palette (magic, length, entry format at 8, 16-bit count at 14, the entries from 16) to RGBA.</summary>
  /// <param name="data">The .pvp file.</param>
  /// <param name="entries">The colours the texture addresses; missing ones are left transparent black.</param>
  /// <param name="palette">The palette as RGBA, <paramref name="entries"/> colours long.</param>
  public static bool TryReadPalette(ReadOnlySpan<byte> data, int entries, out byte[] palette) {
    palette = [];
    if (data.Length < 16 || !data.StartsWith("PVPL"u8))
      return false;

    var format = (DreamcastPvrPixelFormat)data[8];
    if (format == (DreamcastPvrPixelFormat)0x07)
      format = DreamcastPvrPixelFormat.Argb8888;

    if (format is not (DreamcastPvrPixelFormat.Argb1555 or DreamcastPvrPixelFormat.Rgb565 or DreamcastPvrPixelFormat.Argb4444 or DreamcastPvrPixelFormat.Argb8888))
      return false;

    var count = BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);
    var entryBytes = DreamcastPvrCodec.PaletteEntryBytes(format);
    if (16 + count * entryBytes > data.Length)
      return false;

    var decoded = DreamcastPvrCodec.DecodePalette(format, data[16..], Math.Min((int)count, entries));
    palette = new byte[entries * 4];
    decoded.CopyTo(palette, 0);
    return true;
  }
}
