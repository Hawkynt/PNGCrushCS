using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.VFlashPtx;

/// <summary>Reads V.Flash PTX pictures from bytes, streams, or file paths.</summary>
public static class VFlashPtxReader {

  /// <summary>The fewest header bytes that still hold the size and depth (FFmpeg's minimum).</summary>
  internal const int MinimumHeaderSize = 14;

  public static VFlashPtxFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PTX file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static VFlashPtxFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static VFlashPtxFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads the picture; the texels start where the first word says, whatever lies between the 44-byte header and there is kept.</summary>
  public static VFlashPtxFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < MinimumHeaderSize)
      throw new InvalidDataException($"A PTX picture needs at least {MinimumHeaderSize} header bytes; {data.Length} are present.");

    if (!IsHeader(data))
      throw new InvalidDataException("Not a V.Flash PTX picture: the data offset, the depth or the repeated size do not fit.");

    var offset = ReadUInt16(data, 0);
    var width = ReadUInt16(data, 8);
    var height = ReadUInt16(data, 10);
    if (!FitsTexels(data))
      throw new InvalidDataException($"A {width}x{height} PTX picture needs {(long)width * height * 2} bytes of texels after offset {offset}; {data.Length - offset} are present.");

    var texels = new ushort[width * height];
    var source = data.Slice(offset, texels.Length * 2);
    for (var i = 0; i < texels.Length; ++i)
      texels[i] = BinaryPrimitives.ReadUInt16LittleEndian(source[(i * 2)..]);

    var header = data[..offset];
    return new() {
      Width = width,
      Height = height,
      Field06 = header.Length >= 8 ? (ushort)ReadUInt16(header, 6) : (ushort)0,
      Field24 = header.Length >= 0x26 ? (ushort)ReadUInt16(header, 0x24) : (ushort)0,
      Field26 = header.Length >= 0x28 ? (ushort)ReadUInt16(header, 0x26) : (ushort)0,
      Field28 = header.Length >= VFlashPtxFile.HeaderSize ? BinaryPrimitives.ReadUInt32LittleEndian(header[0x28..]) : 0,
      HeaderPadding = header.Length > VFlashPtxFile.HeaderSize ? header[VFlashPtxFile.HeaderSize..].ToArray() : [],
      Texels = texels,
    };
  }

  /// <summary>Whether the header can be read: an offset inside the data, sixteen bits a texel, a size, and the repeated size where the header reaches it.</summary>
  internal static bool IsHeader(ReadOnlySpan<byte> data) {
    if (data.Length < MinimumHeaderSize)
      return false;

    var offset = ReadUInt16(data, 0);
    if (offset < MinimumHeaderSize || offset > data.Length || ReadUInt16(data, 12) != 16)
      return false;

    var width = ReadUInt16(data, 8);
    var height = ReadUInt16(data, 10);
    if (width == 0 || height == 0)
      return false;

    return offset < 0x24 || (ReadUInt16(data, 0x20) == width && ReadUInt16(data, 0x22) == height);
  }

  /// <summary>Longest header detection accepts; every file seen has 44 bytes, so far longer ones are left to other formats.</summary>
  private const int _MAX_DETECTED_HEADER_SIZE = 256;

  /// <summary>Whether every fixed field of the 44-byte header holds: the offset reaches past it (up to 256), the reserved words are nought and the size is repeated.</summary>
  /// <remarks>The file has no magic; this is what global detection relies on.</remarks>
  internal static bool IsFullHeader(ReadOnlySpan<byte> header)
    => header.Length >= VFlashPtxFile.HeaderSize
       && ReadUInt16(header, 0) is >= VFlashPtxFile.HeaderSize and <= _MAX_DETECTED_HEADER_SIZE
       && ReadUInt16(header, 2) == 0
       && ReadUInt16(header, 4) == 0
       && ReadUInt16(header, 12) == 16
       && ReadUInt16(header, 8) != 0
       && ReadUInt16(header, 10) != 0
       && ReadUInt16(header, 0x20) == ReadUInt16(header, 8)
       && ReadUInt16(header, 0x22) == ReadUInt16(header, 10)
       && header.Slice(14, 18).IndexOfAnyExcept((byte)0) < 0;

  /// <summary>Whether the texels the header states fit in the data after the offset.</summary>
  internal static bool FitsTexels(ReadOnlySpan<byte> data)
    => (long)ReadUInt16(data, 8) * ReadUInt16(data, 10) * 2 <= data.Length - ReadUInt16(data, 0);

  internal static int ReadUInt16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
}
