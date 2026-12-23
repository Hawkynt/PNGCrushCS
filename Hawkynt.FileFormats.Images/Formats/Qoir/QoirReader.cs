using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Qoir;

/// <summary>Reads QOIR files: the chunk sequence, the tiled QPIX payload and the ancillary metadata chunks.</summary>
public static class QoirReader {

  /// <summary>Chunk type (4) and little-endian payload length (8).</summary>
  internal const int ChunkHeaderSize = 12;

  /// <summary>The smallest QOIR payload, which doubles as the format version.</summary>
  internal const int MinHeaderPayload = 8;

  /// <summary>The bytes a tile's LZ4 payload may unpack to at most: one 64x64 tile of literals.</summary>
  private const int _MAX_TILE_BYTES = 4 * QoirTileCodec.TileSize * QoirTileCodec.TileSize;

  internal const uint QoirType = 0x52494F51, QpixType = 0x58495051, QendType = 0x444E4551,
    CicpType = 0x50434943, IccpType = 0x50434349, ExifType = 0x46495845, XmpType = 0x20504D58;

  public static QoirFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("QOIR file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static QoirFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static QoirFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  private readonly record struct Header(int Width, int Height, QoirPixelFormat PixelFormat, int Lossiness, long PayloadLength);

  private static Header? _Header(ReadOnlySpan<byte> data) {
    if (data.Length < ChunkHeaderSize + MinHeaderPayload || BinaryPrimitives.ReadUInt32LittleEndian(data) != QoirType)
      return null;

    var payloadLength = BinaryPrimitives.ReadUInt64LittleEndian(data[4..]);
    if (payloadLength is < MinHeaderPayload or > long.MaxValue)
      return null;

    var header0 = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
    var header1 = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
    var pixelFormat = (QoirPixelFormat)((header0 >> 24) & 0x0F);
    if (pixelFormat is not (QoirPixelFormat.Bgrx or QoirPixelFormat.BgraNonPremultiplied or QoirPixelFormat.BgraPremultiplied))
      return null;

    return new((int)(header0 & 0xFFFFFF), (int)(header1 & 0xFFFFFF), pixelFormat, (int)((header1 >> 24) & 7), (long)payloadLength);
  }

  public static bool? MatchesHeader(ReadOnlySpan<byte> header) => _Header(header) != null;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (_Header(header) is not { } parsed)
      return null;

    var mode = parsed.PixelFormat switch {
      QoirPixelFormat.Bgrx => "BGRX",
      QoirPixelFormat.BgraNonPremultiplied => "BGRA",
      _ => "BGRA (premultiplied)",
    };
    return new(parsed.Width, parsed.Height, 32, mode, parsed.Lossiness == 0 ? "QOIR ops" : $"QOIR ops, lossiness {parsed.Lossiness}");
  }

  public static QoirFile FromSpan(ReadOnlySpan<byte> data) {
    if (_Header(data) is not { } header)
      throw new InvalidDataException("Not a QOIR file: no QOIR chunk, a payload shorter than 8 bytes, or an unknown pixel format.");

    // The QOIR chunk must leave room for at least a QPIX and a QEND header behind it.
    if (header.PayloadLength > data.Length - ChunkHeaderSize - 2 * ChunkHeaderSize)
      throw new InvalidDataException("The QOIR chunk runs past the end of the file.");

    var at = ChunkHeaderSize + (int)header.PayloadLength;
    byte[]? pixels = null;
    byte[]? cicp = null, iccp = null, exif = null, xmp = null;
    while (true) {
      if (data.Length - at < ChunkHeaderSize)
        throw new InvalidDataException("A QOIR file ends without its QEND chunk.");

      var type = BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
      var length = BinaryPrimitives.ReadUInt64LittleEndian(data[(at + 4)..]);
      at += ChunkHeaderSize;
      if (type == QoirType)
        throw new InvalidDataException("A QOIR file holds a second QOIR chunk.");

      if (type == QendType) {
        if (length != 0 || at != data.Length)
          throw new InvalidDataException("The QEND chunk must be empty and last.");
        break;
      }

      // Every other chunk must leave room for the QEND chunk behind it.
      if (length > (ulong)(data.Length - at) || (ulong)(data.Length - at) - length < ChunkHeaderSize)
        throw new InvalidDataException("A QOIR chunk runs past the end of the file.");

      var payload = data.Slice(at, (int)length);
      switch (type) {
        case QpixType when pixels != null:
          throw new InvalidDataException("A QOIR file holds a second QPIX chunk.");
        case QpixType:
          pixels = _DecodePixels(payload, header);
          break;
        case CicpType:
          cicp = _Unique(cicp, payload, "CICP");
          break;
        case IccpType:
          iccp = _Unique(iccp, payload, "ICCP");
          break;
        case ExifType:
          exif = _Unique(exif, payload, "EXIF");
          break;
        case XmpType:
          xmp = _Unique(xmp, payload, "XMP ");
          break;
      }

      at += (int)length;
    }

    if (pixels == null)
      throw new InvalidDataException("A QOIR file has no QPIX chunk.");

    return new() {
      Width = header.Width, Height = header.Height, PixelFormat = header.PixelFormat, Lossiness = header.Lossiness,
      PixelData = pixels, Cicp = cicp, IccProfile = iccp, Exif = exif, Xmp = xmp,
    };
  }

  private static byte[] _Unique(byte[]? existing, ReadOnlySpan<byte> payload, string name)
    => existing == null ? payload.ToArray() : throw new InvalidDataException($"A QOIR file holds a second {name} chunk.");

  private static byte[] _DecodePixels(ReadOnlySpan<byte> payload, Header header) {
    var width = header.Width;
    var height = header.Height;
    if (width == 0 || height == 0)
      return payload.IsEmpty ? [] : throw new InvalidDataException("An empty QOIR image carries tiles.");

    // A tile spends at least five bytes (prefix and one op) on up to 4096 pixels, so a payload
    // too short for the tile count is refused before the picture is allocated.
    var tilesAcross = (width + QoirTileCodec.TileSize - 1) / QoirTileCodec.TileSize;
    var tilesDown = (height + QoirTileCodec.TileSize - 1) / QoirTileCodec.TileSize;
    if ((long)tilesAcross * tilesDown * 5 > payload.Length || (long)width * height * 4 > Array.MaxLength)
      throw new InvalidDataException($"A {payload.Length}-byte QPIX chunk cannot hold a {width}x{height} picture.");

    var pixels = new byte[(long)width * height * 4];
    var tile = new byte[_MAX_TILE_BYTES];
    var at = 0;
    for (var ty = 0; ty < height; ty += QoirTileCodec.TileSize)
      for (var tx = 0; tx < width; tx += QoirTileCodec.TileSize) {
        var tw = Math.Min(QoirTileCodec.TileSize, width - tx);
        var th = Math.Min(QoirTileCodec.TileSize, height - ty);
        var tileBytes = tw * th * 4;
        if (payload.Length - at < 4)
          throw new InvalidDataException("The QPIX chunk ends before its last tile.");

        var prefix = BinaryPrimitives.ReadUInt32LittleEndian(payload[at..]);
        at += 4;
        var length = (int)(prefix & 0xFFFFFF);
        var format = prefix >> 24;
        if (length > _MAX_TILE_BYTES)
          throw new InvalidDataException($"A QOIR tile of {length} bytes is longer than the format allows.");
        if (payload.Length - at < length)
          throw new InvalidDataException("A QOIR tile runs past the end of the QPIX chunk.");

        var encoded = payload.Slice(at, length);
        at += length;
        var target = tile.AsSpan(0, tileBytes);
        switch (format) {
          case 0:
            if (length != tileBytes)
              throw new InvalidDataException("A literals tile does not hold exactly its pixels.");
            encoded.CopyTo(target);
            break;
          case 1:
            QoirTileCodec.Decode(encoded, target);
            break;
          case 2:
            var literals = Lz4Block.UnpackAtMost(encoded, _MAX_TILE_BYTES);
            if (literals.Length != tileBytes)
              throw new InvalidDataException("An LZ4 literals tile does not unpack to exactly its pixels.");
            literals.CopyTo(target);
            break;
          case 3:
            QoirTileCodec.Decode(Lz4Block.UnpackAtMost(encoded, _MAX_TILE_BYTES), target);
            break;
          default:
            throw new InvalidDataException($"QOIR tile format {format} is not supported.");
        }

        if (header.Lossiness != 0)
          for (var i = 0; i < target.Length; ++i)
            target[i] = QoirLossiness.Restore(header.Lossiness, target[i]);

        for (var row = 0; row < th; ++row)
          target.Slice(row * tw * 4, tw * 4).CopyTo(pixels.AsSpan(((ty + row) * width + tx) * 4));
      }

    if (at != payload.Length)
      throw new InvalidDataException("The QPIX chunk carries bytes after its last tile.");

    return pixels;
  }
}
