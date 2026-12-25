using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Nd2;

/// <summary>Reads version 2 and 3 (chunked) Nikon NIS-Elements ND2 files.</summary>
public static class Nd2Reader {

  /// <summary>The magic every chunk starts with, little-endian.</summary>
  internal const uint ChunkMagic = 0x0ABECEDA;

  /// <summary>The magic of the JPEG 2000 based ND2 files of the first NIS-Elements versions.</summary>
  internal const uint LegacyMagic = 0x0C000000;

  internal static ReadOnlySpan<byte> FileSignature => "ND2 FILE SIGNATURE CHUNK NAME01!"u8;
  internal static ReadOnlySpan<byte> ChunkMapSignature => "ND2 CHUNK MAP SIGNATURE 0000001!"u8;
  internal static ReadOnlySpan<byte> FileMapSignature => "ND2 FILEMAP SIGNATURE NAME 0001!"u8;

  /// <summary>Chunk header: magic, name length, data length.</summary>
  internal const int ChunkHeaderSize = 16;

  /// <summary>Bytes of timestamp before an image chunk's pixels.</summary>
  internal const int FrameTimestampSize = 8;

  public static Nd2File FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("ND2 file not found.", file.FullName);
    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static Nd2File FromStream(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    using var buffer = new MemoryStream();
    stream.CopyTo(buffer);
    return FromSpan(buffer.ToArray());
  }

  public static Nd2File FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Whether the bytes start with the ND2 signature chunk.</summary>
  internal static bool HasSignature(ReadOnlySpan<byte> data)
    => data.Length >= 112
       && BinaryPrimitives.ReadUInt32LittleEndian(data) == ChunkMagic
       && BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) == 32
       && data.Slice(16, 32).SequenceEqual(FileSignature);

  public static Nd2File FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length >= 12 && BinaryPrimitives.ReadUInt32LittleEndian(data) == LegacyMagic && data.Slice(4, 4).SequenceEqual("jP  "u8))
      throw new NotSupportedException("JPEG 2000 based ND2 files (NIS-Elements before version 3) are not supported.");
    if (!HasSignature(data))
      throw new InvalidDataException("Not an ND2 file: the signature chunk is missing.");

    var version = Encoding.ASCII.GetString(data.Slice(48, 64)).TrimEnd('\0');
    if (!version.StartsWith("Ver", StringComparison.Ordinal) || version.Length < 6 || version[3] is not ('2' or '3'))
      throw new NotSupportedException($"ND2 version '{version}' is not supported.");

    var chunks = _ChunkMap(data);
    var major = version[3] - '0';
    if (major < 3)
      throw new NotSupportedException("ND2 version 2 files keep their attributes as XML, which is not supported.");

    var attributes = Nd2ClxLite.Decode(_Chunk(data, chunks, "ImageAttributesLV!"));
    var level = Nd2ClxLite.Find(attributes, "SLxImageAttributes") as Dictionary<string, object?> ?? attributes;
    var width = _Number(level, "uiWidth");
    var height = _Number(level, "uiHeight");
    var components = _Number(level, "uiComp");
    var bits = _Number(level, "uiBpcInMemory");
    var significant = _Number(level, "uiBpcSignificant");
    var widthBytes = _Number(level, "uiWidthBytes");
    var compression = level.TryGetValue("eCompression", out var c) && c is long code ? (int)code : 2;

    if (width is < 1 or > 1 << 20 || height is < 1 or > 1 << 20 || components is < 1 or > 1024 || bits is not (8 or 16 or 32))
      throw new InvalidDataException($"ND2 attributes describe an unusable image: {width}x{height}, {components} components of {bits} bits.");
    if (widthBytes == 0)
      widthBytes = width * components * bits / 8;
    if (widthBytes < width * components * (bits / 8))
      throw new InvalidDataException($"ND2 row of {widthBytes} bytes is shorter than {width} pixels of {components} components.");
    if (compression == 1)
      throw new NotSupportedException("Lossy (JPEG) compressed ND2 frames are not supported.");

    var channels = 1L;
    if (chunks.ContainsKey("ImageMetadataSeqLV|0!")) {
      var metadata = Nd2ClxLite.Decode(_Chunk(data, chunks, "ImageMetadataSeqLV|0!"));
      if (Nd2ClxLite.Find(metadata, "SLxPictureMetadata", "sPicturePlanes", "uiCount") is long count && count >= 1 && components % count == 0)
        channels = count;
    }

    var frames = new SortedDictionary<int, byte[]>();
    foreach (var (name, (offset, _)) in chunks) {
      if (!name.StartsWith("ImageDataSeq|", StringComparison.Ordinal) || !name.EndsWith('!'))
        continue;
      if (!int.TryParse(name.AsSpan(13, name.Length - 14), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
        continue;
      var chunk = _ChunkAt(data, offset);
      if (chunk.Length < FrameTimestampSize)
        throw new InvalidDataException($"ND2 frame {index} is shorter than its timestamp.");
      frames[index] = chunk[FrameTimestampSize..].ToArray();
    }

    if (frames.Count == 0)
      throw new InvalidDataException("ND2 file holds no image frames.");

    var frameBytes = (long)widthBytes * height;
    foreach (var (index, frame) in frames)
      if (compression == 0 ? frame.Length * 1032L + 64 < frameBytes : frame.Length < frameBytes)
        throw new InvalidDataException($"ND2 frame {index} holds {frame.Length} bytes; {width}x{height} needs {frameBytes}.");

    return new() {
      Version = version,
      Width = (int)width,
      Height = (int)height,
      Components = (int)components,
      Channels = (int)channels,
      BitsPerComponent = (int)bits,
      SignificantBits = (int)significant,
      RowBytes = (int)widthBytes,
      IsCompressed = compression == 0,
      Frames = [.. frames.Values],
    };
  }

  private static long _Number(Dictionary<string, object?> level, string name)
    => level.TryGetValue(name, out var value) && value is long number ? number : 0;

  /// <summary>The chunk map: the last 40 bytes name it and its offset; it lists every chunk's name, offset and size.</summary>
  private static Dictionary<string, (long Offset, long Size)> _ChunkMap(ReadOnlySpan<byte> data) {
    if (data.Length < 112 + 40 || !data.Slice(data.Length - 40, 32).SequenceEqual(ChunkMapSignature))
      throw new InvalidDataException("ND2 file lacks its chunk map signature at the end.");

    var location = BinaryPrimitives.ReadUInt64LittleEndian(data[^8..]);
    if (location > (ulong)(data.Length - ChunkHeaderSize))
      throw new InvalidDataException("ND2 chunk map lies past the end of the file.");

    var header = data[(int)location..];
    var nameLength = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
    if (BinaryPrimitives.ReadUInt32LittleEndian(header) != ChunkMagic || nameLength < 32 || nameLength > header.Length - ChunkHeaderSize
        || !header.Slice(ChunkHeaderSize, 32).SequenceEqual(FileMapSignature))
      throw new InvalidDataException("ND2 chunk map chunk is damaged.");

    var map = _ChunkAt(data, (long)location);
    var chunks = new Dictionary<string, (long, long)>(StringComparer.Ordinal);
    var at = 0;
    while (at < map.Length) {
      var end = map[at..].IndexOf((byte)'!');
      if (end < 0)
        throw new InvalidDataException("ND2 chunk map entry has no terminating '!'.");
      var name = map.Slice(at, end + 1);
      at += end + 1;
      if (name.SequenceEqual(ChunkMapSignature))
        return chunks;
      if (map.Length - at < 16)
        throw new InvalidDataException("ND2 chunk map entry is truncated.");
      var offset = BinaryPrimitives.ReadUInt64LittleEndian(map[at..]);
      var size = BinaryPrimitives.ReadUInt64LittleEndian(map[(at + 8)..]);
      at += 16;
      if (offset > (ulong)data.Length)
        throw new InvalidDataException($"ND2 chunk '{Encoding.ASCII.GetString(name)}' lies past the end of the file.");
      chunks[Encoding.ASCII.GetString(name)] = ((long)offset, (long)Math.Min(size, (ulong)data.Length));
    }

    throw new InvalidDataException("ND2 chunk map does not end with its signature.");
  }

  private static ReadOnlySpan<byte> _Chunk(ReadOnlySpan<byte> data, Dictionary<string, (long Offset, long Size)> chunks, string name)
    => chunks.TryGetValue(name, out var entry) ? _ChunkAt(data, entry.Offset) : throw new InvalidDataException($"ND2 file lacks its {name} chunk.");

  /// <summary>The data of the chunk whose header starts at <paramref name="offset"/>.</summary>
  private static ReadOnlySpan<byte> _ChunkAt(ReadOnlySpan<byte> data, long offset) {
    if (offset < 0 || offset > data.Length - ChunkHeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(data[(int)offset..]) != ChunkMagic)
      throw new InvalidDataException($"ND2 chunk at byte {offset} lacks its magic.");

    var nameLength = (long)BinaryPrimitives.ReadUInt32LittleEndian(data[((int)offset + 4)..]);
    var dataLength = BinaryPrimitives.ReadUInt64LittleEndian(data[((int)offset + 8)..]);
    var start = offset + ChunkHeaderSize + nameLength;
    if (start > data.Length || dataLength > (ulong)(data.Length - start))
      throw new InvalidDataException($"ND2 chunk at byte {offset} runs past the end of the file.");

    return data.Slice((int)start, (int)dataLength);
  }
}
