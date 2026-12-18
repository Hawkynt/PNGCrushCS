using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.PvrLegacy;

/// <summary>Reads legacy (version 1 and 2) PowerVR textures from bytes, streams, or file paths.</summary>
public static class PvrLegacyReader {

  /// <summary>The largest side accepted; PowerVR hardware of the legacy era stops far below it.</summary>
  private const int _MAX_SIDE = 1 << 15;

  public static PvrLegacyFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Legacy PVR texture not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static PvrLegacyFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static PvrLegacyFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads the header and the texture data it describes.</summary>
  /// <remarks>
  /// For a pixel type decoded here, the data must hold every surface with all its mipmap levels;
  /// anything after them is dropped. For other types the header is kept with all the bytes after
  /// it, and decoding refuses the type by name.
  /// </remarks>
  public static PvrLegacyFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < PvrLegacyFile.HeaderSizeV1)
      throw new InvalidDataException($"A legacy PVR texture needs at least a {PvrLegacyFile.HeaderSizeV1}-byte header; {data.Length} bytes are present.");

    var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(data);
    if (headerSize == PvrLegacyFile.HeaderSizeV2 && (data.Length < PvrLegacyFile.HeaderSizeV2 || BinaryPrimitives.ReadUInt32LittleEndian(data[44..]) != PvrLegacyFile.IdentifierV2))
      throw new InvalidDataException("A 52-byte legacy PVR header must carry PVR! at offset 44.");

    if (headerSize is not (PvrLegacyFile.HeaderSizeV1 or PvrLegacyFile.HeaderSizeV2))
      throw new InvalidDataException($"Not a legacy PVR texture: the header size is {headerSize}, not 44 or 52.");

    var file = ReadHeader(data);
    if (file.Width is <= 0 or > _MAX_SIDE || file.Height is <= 0 or > _MAX_SIDE)
      throw new InvalidDataException($"A legacy PVR texture of {file.Width}x{file.Height} is not accepted.");

    if (file.MipMapCount is < 0 or > 31)
      throw new InvalidDataException($"A legacy PVR texture cannot have {file.MipMapCount} mipmap levels.");

    var payload = data[(int)headerSize..];
    if (!PvrLegacyCodec.IsSupported(file.PixelType))
      return file with { Data = payload.ToArray() };

    var total = file.SurfaceSize * file.SurfaceCount;
    if (total > payload.Length)
      throw new InvalidDataException($"The {file.SurfaceCount} surfaces of this {file.Width}x{file.Height} {file.PixelType} texture with {file.LevelCount} levels need {total} bytes; {payload.Length} are present.");

    return file with { Data = payload[..(int)total].ToArray() };
  }

  /// <summary>The header fields, with no data.</summary>
  internal static PvrLegacyFile ReadHeader(ReadOnlySpan<byte> header) {
    var version2 = BinaryPrimitives.ReadUInt32LittleEndian(header) == PvrLegacyFile.HeaderSizeV2;
    var format = _U32(header, 16);
    return new() {
      Version = version2 ? 2 : 1,
      Height = (int)Math.Min(_U32(header, 4), int.MaxValue),
      Width = (int)Math.Min(_U32(header, 8), int.MaxValue),
      MipMapCount = (int)Math.Min(_U32(header, 12), int.MaxValue),
      PixelType = (PvrLegacyPixelType)(byte)format,
      Flags = format & ~0xFFu,
      BitCount = (int)Math.Min(_U32(header, 24), int.MaxValue),
      RedMask = _U32(header, 28),
      GreenMask = _U32(header, 32),
      BlueMask = _U32(header, 36),
      AlphaMask = _U32(header, 40),
      NumSurfaces = version2 ? (int)Math.Min(_U32(header, 48), 1 << 16) : 1,
      Data = [],
    };
  }

  /// <summary>Whether the header is a legacy PVR header.</summary>
  /// <remarks>
  /// Version 2 is identified by its size word and <c>PVR!</c>. Version 1 has nothing but its size
  /// word, 44, so the rest has to be plausible as well: a known pixel type with the bit count it
  /// implies, sides of at most 32768, a mipmap count no larger than the sides allow and no flags
  /// outside the defined ones.
  /// </remarks>
  internal static bool IsHeader(ReadOnlySpan<byte> header) {
    if (header.Length < PvrLegacyFile.HeaderSizeV1)
      return false;

    var size = BinaryPrimitives.ReadUInt32LittleEndian(header);
    if (size == PvrLegacyFile.HeaderSizeV2)
      return header.Length >= PvrLegacyFile.HeaderSizeV2 && _U32(header, 44) == PvrLegacyFile.IdentifierV2;

    if (size != PvrLegacyFile.HeaderSizeV1)
      return false;

    var height = _U32(header, 4);
    var width = _U32(header, 8);
    var mipmaps = _U32(header, 12);
    var format = _U32(header, 16);
    var type = (PvrLegacyPixelType)(byte)format;
    if (width is 0 or > _MAX_SIDE || height is 0 or > _MAX_SIDE || !PvrLegacyCodec.IsSupported(type))
      return false;

    if ((format & 0xFFFE0000u) != 0 || _U32(header, 24) != PvrLegacyCodec.BitsPerPixel(type))
      return false;

    var longest = Math.Max(width, height);
    var levels = 1u;
    while ((1u << (int)levels) <= longest)
      ++levels;

    return mipmaps < levels;
  }

  private static uint _U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
}
