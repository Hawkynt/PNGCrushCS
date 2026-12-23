using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Qoir;

/// <summary>Assembles QOIR files: QOIR, CICP, ICCP, QPIX, EXIF, XMP and QEND chunks in that order.</summary>
/// <remarks>
/// Tiles are encoded with qoir.h's op encoder and written as ops, or as literals where the ops
/// would not be shorter. LZ4 tile formats are never written: they are an optional compression
/// pass the format does not require. A lossy file is written back from its decoded values, which
/// the look-up tables restore exactly.
/// </remarks>
public static class QoirWriter {

  public static byte[] ToBytes(QoirFile file) {
    if (file.Width is < 0 or > QoirFile.MaxDimension || file.Height is < 0 or > QoirFile.MaxDimension)
      throw new ArgumentException($"A QOIR image of {file.Width}x{file.Height} cannot be stored: each side is a 24-bit field.", nameof(file));
    if (file.PixelFormat is not (QoirPixelFormat.Bgrx or QoirPixelFormat.BgraNonPremultiplied or QoirPixelFormat.BgraPremultiplied))
      throw new ArgumentException($"QOIR pixel format {file.PixelFormat} does not exist.", nameof(file));
    if (file.Lossiness is < 0 or > 7)
      throw new ArgumentException($"QOIR lossiness {file.Lossiness} is outside 0 to 7.", nameof(file));

    var pixelCount = (long)file.Width * file.Height;
    if (file.PixelData is not { } pixels || pixels.Length != pixelCount * 4)
      throw new ArgumentException($"A {file.Width}x{file.Height} QOIR image takes {pixelCount * 4} bytes of pixels; {file.PixelData?.Length ?? 0} were given.", nameof(file));

    using var output = new MemoryStream();
    Span<byte> header = stackalloc byte[QoirReader.MinHeaderPayload];
    BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)file.Width | (uint)file.PixelFormat << 24);
    BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)file.Height | (uint)file.Lossiness << 24);
    _Chunk(output, QoirReader.QoirType, header);
    if (file.Cicp != null)
      _Chunk(output, QoirReader.CicpType, file.Cicp);
    if (file.IccProfile != null)
      _Chunk(output, QoirReader.IccpType, file.IccProfile);
    _Chunk(output, QoirReader.QpixType, _EncodePixels(file));
    if (file.Exif != null)
      _Chunk(output, QoirReader.ExifType, file.Exif);
    if (file.Xmp != null)
      _Chunk(output, QoirReader.XmpType, file.Xmp);
    _Chunk(output, QoirReader.QendType, []);
    return output.ToArray();
  }

  private static void _Chunk(Stream output, uint type, ReadOnlySpan<byte> payload) {
    Span<byte> head = stackalloc byte[QoirReader.ChunkHeaderSize];
    BinaryPrimitives.WriteUInt32LittleEndian(head, type);
    BinaryPrimitives.WriteUInt64LittleEndian(head[4..], (ulong)payload.Length);
    output.Write(head);
    output.Write(payload);
  }

  private static byte[] _EncodePixels(QoirFile file) {
    var width = file.Width;
    var height = file.Height;
    using var output = new MemoryStream();
    var tile = new byte[4 * QoirTileCodec.TileSize * QoirTileCodec.TileSize];
    var ops = new byte[QoirTileCodec.MaxOpsLength];
    Span<byte> prefix = stackalloc byte[4];
    var hasAlpha = file.PixelFormat != QoirPixelFormat.Bgrx;
    for (var ty = 0; ty < height; ty += QoirTileCodec.TileSize)
      for (var tx = 0; tx < width; tx += QoirTileCodec.TileSize) {
        var tw = Math.Min(QoirTileCodec.TileSize, width - tx);
        var th = Math.Min(QoirTileCodec.TileSize, height - ty);
        var literals = tile.AsSpan(0, tw * th * 4);
        for (var row = 0; row < th; ++row)
          file.PixelData.AsSpan(((ty + row) * width + tx) * 4, tw * 4).CopyTo(literals[(row * tw * 4)..]);

        for (var i = 0; i < literals.Length; i += 4) {
          if (!hasAlpha)
            literals[i + 3] = 0xFF;
          if (file.Lossiness != 0)
            for (var c = 0; c < 4; ++c)
              literals[i + c] >>= file.Lossiness;
        }

        var opsLength = QoirTileCodec.Encode(literals, ops, hasAlpha);
        var useOps = opsLength < literals.Length;
        var body = useOps ? ops.AsSpan(0, opsLength) : literals;
        BinaryPrimitives.WriteUInt32LittleEndian(prefix, (uint)body.Length | (useOps ? 1u : 0u) << 24);
        output.Write(prefix);
        output.Write(body);
      }

    return output.ToArray();
  }
}
