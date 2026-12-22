using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.LithTechDtx;

/// <summary>Reads LithTech DTX textures.</summary>
public static class LithTechDtxReader {

  /// <summary>Where each face's top mip-map starts in the payload, where a 32-bit palette starts, and how many bytes the whole texture needs.</summary>
  internal readonly record struct DtxLayout(int[] FaceOffsets, int PaletteOffset, long Required);

  public static LithTechDtxFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("DTX file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static LithTechDtxFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static LithTechDtxFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static LithTechDtxFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < LithTechDtxFile.BaseHeaderSize)
      throw new InvalidDataException("Data too small for a DTX header.");

    if (BinaryPrimitives.ReadUInt32LittleEndian(data) != 0)
      throw new InvalidDataException("DTX resource type is not 0 (texture).");

    var version = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
    if (version is not (LithTechDtxFile.VersionLithTech1 or LithTechDtxFile.VersionLithTech15 or LithTechDtxFile.VersionLithTech2))
      throw new InvalidDataException($"Unsupported DTX version {version}; -2, -3 and -5 are known.");

    int width = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
    int height = BinaryPrimitives.ReadUInt16LittleEndian(data[10..]);
    int mips = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
    int sections = BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);
    var flags = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
    var userFlags = BinaryPrimitives.ReadUInt32LittleEndian(data[20..]);
    if (width == 0 || height == 0)
      throw new InvalidDataException("DTX has no pixels.");

    if (mips is < 1 or > LithTechDtxFile.MaxMipMaps)
      throw new InvalidDataException($"DTX declares {mips} mip-maps; the engine accepts 1 to 8.");

    var headerSize = LithTechDtxFile.BaseHeaderSize + (version == LithTechDtxFile.VersionLithTech1 ? 0 : LithTechDtxFile.CommandStringLength);
    if (data.Length < headerSize)
      throw new InvalidDataException("Data too small for a DTX header with its command string.");

    var file = new LithTechDtxFile {
      Version = version,
      Width = width,
      Height = height,
      MipMapCount = mips,
      SectionCount = sections,
      Flags = flags,
      UserFlags = userFlags,
      Extra = data.Slice(24, 12).ToArray(),
      CommandString = data[LithTechDtxFile.BaseHeaderSize..headerSize].ToArray(),
    };

    var format = file.PixelFormat;
    if (format is not (LithTechDtxPixelFormat.Palettized8 or LithTechDtxPixelFormat.Bgra32 or LithTechDtxPixelFormat.Dxt1
        or LithTechDtxPixelFormat.Dxt3 or LithTechDtxPixelFormat.Dxt5 or LithTechDtxPixelFormat.Palettized32))
      throw new NotSupportedException($"DTX pixel format {format} ({file.Extra[2]}) is not supported: no sample or description of its layout.");

    if (format == LithTechDtxPixelFormat.Palettized32 && file.IsCubeMap)
      throw new NotSupportedException("A cube map with a 32-bit palette is not supported: no sample.");

    var payload = data[headerSize..];
    var layout = Layout(version, format, width, height, mips, file.IsCubeMap);
    if (layout.Required > payload.Length)
      throw new InvalidDataException($"DTX needs {layout.Required} bytes of pixels and has {payload.Length}.");

    return file with { Payload = payload.ToArray() };
  }

  /// <summary>Lays the mip-maps out the way the engine reads them: each face's chain from the largest, halving each side.</summary>
  internal static DtxLayout Layout(int version, LithTechDtxPixelFormat format, int width, int height, int mips, bool cube) {
    long chain = 0;
    for (var level = 0; level < mips; ++level)
      chain += _LevelSize(format, width >> level, height >> level);

    // Versions -2 and -3 open with an 8-byte palette header and 256 four-byte entries.
    var start = format == LithTechDtxPixelFormat.Palettized8 ? 8 + 1024 : 0;
    if (cube) {
      var offsets = new int[6];
      offsets[0] = start;
      for (var face = 1; face < 6; ++face)
        offsets[face] = (int)Math.Min(int.MaxValue, start + face * chain + LithTechDtxFile.SectionHeaderSize);

      return new(offsets, 0, start + 6 * chain + LithTechDtxFile.SectionHeaderSize);
    }

    // The 32-bit palette is the one section, after the mip-maps.
    if (format == LithTechDtxPixelFormat.Palettized32) {
      var palette = start + chain + LithTechDtxFile.SectionHeaderSize;
      return new([start], (int)Math.Min(int.MaxValue, palette), palette + 1024);
    }

    return new([start], 0, start + chain);
  }

  private static long _LevelSize(LithTechDtxPixelFormat format, int width, int height) => format switch {
    LithTechDtxPixelFormat.Bgra32 => 4L * width * height,
    LithTechDtxPixelFormat.Dxt1 => 8L * ((width + 3) / 4) * ((height + 3) / 4),
    LithTechDtxPixelFormat.Dxt3 or LithTechDtxPixelFormat.Dxt5 => 16L * ((width + 3) / 4) * ((height + 3) / 4),
    _ => (long)width * height,
  };
}
