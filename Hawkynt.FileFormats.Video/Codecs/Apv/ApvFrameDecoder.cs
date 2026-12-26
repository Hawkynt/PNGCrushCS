using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs.Apv;

/// <summary>
/// Decodes the <c>frame()</c> syntax structure of RFC 9924, 5.3.4: a frame header and its tiles.
/// </summary>
/// <remarks>
/// The tile walk is converted from FFmpeg's <c>apv_decode_tile_component</c> and
/// <c>apv_derive_tile_info</c> (libavcodec/apv_decode.c, LGPL-2.1-or-later) and the tile syntax checks
/// from <c>cbs_apv_syntax_template.c</c>; both are RFC 9924, 5.3.12 to 5.3.14 read literally.
/// <para/>
/// Every tile component is entropy-coded from its own reset state and reads only its own
/// <c>tile_data_size</c> bytes, so the components could be decoded in any order or in parallel. They
/// are decoded in bitstream order here, which keeps the decoder simple and its output deterministic.
/// </remarks>
internal static class ApvFrameDecoder {

  /// <summary>Decodes one frame PBU's payload — everything after its four-byte <c>pbu_header()</c>.</summary>
  internal static ApvPicture Decode(ReadOnlySpan<byte> frame, out ApvFrameHeader header) {
    var bits = new ApvBitReader(frame);
    header = ApvFrameHeader.Parse(ref bits);
    var at = bits.BytesConsumed;

    header.RequireTilesFit(frame.Length - at);
    _RequirePayloadForPicture(header, frame.Length - at);

    var picture = ApvPicture.Allocate(header.Width, header.Height, header.ChromaFormatIdc, header.BitDepth);
    var components = header.ComponentCount;
    var tileHeaderSize = ApvFrameHeader.TileHeaderSize(components);
    Span<int> dataSizes = stackalloc int[components];
    Span<int> qps = stackalloc int[components];
    var maximumQp = 51 + header.QpBitDepthOffset;

    for (var tile = 0; tile < header.TileCount; ++tile) {
      if (frame.Length - at < 4)
        throw new InvalidDataException($"APV tile {tile} of {header.TileCount} is missing: the frame ends before its tile_size.");

      var tileSize = BinaryPrimitives.ReadUInt32BigEndian(frame[at..]);
      at += 4;
      if (tileSize < tileHeaderSize || tileSize > (uint)(frame.Length - at))
        throw new InvalidDataException(
          $"APV tile {tile} states tile_size {tileSize}; it needs at least {tileHeaderSize} bytes and the frame has {frame.Length - at} left.");

      if (header.TileSizesInFrameHeader is { } sizes && sizes[tile] != tileSize)
        throw new InvalidDataException(
          $"APV tile {tile} states tile_size {tileSize} where the frame header said {sizes[tile]}; RFC 9924, 5.3.8 requires them to be equal.");

      var tileBytes = frame.Slice(at, (int)tileSize);
      var stated = BinaryPrimitives.ReadUInt16BigEndian(tileBytes);
      if (stated != tileHeaderSize)
        throw new InvalidDataException($"APV tile {tile} states tile_header_size {stated}; with {components} components it is {tileHeaderSize}.");

      var index = BinaryPrimitives.ReadUInt16BigEndian(tileBytes[2..]);
      if (index != tile)
        throw new InvalidDataException($"APV tile {tile} states tile_index {index}; RFC 9924, 5.3.13 requires the tile's own position.");

      var remaining = (long)tileSize - tileHeaderSize;
      for (var c = 0; c < components; ++c) {
        var size = BinaryPrimitives.ReadUInt32BigEndian(tileBytes[(4 + 4 * c)..]);
        if (size == 0 || size > remaining)
          throw new InvalidDataException($"APV tile {tile} component {c} states tile_data_size {size} with {remaining} bytes of the tile left.");

        dataSizes[c] = (int)size;
        remaining -= size;
      }

      for (var c = 0; c < components; ++c) {
        qps[c] = tileBytes[4 + 4 * components + c];
        if (qps[c] > maximumQp)
          throw new InvalidDataException(
            $"APV tile {tile} component {c} states tile_qp {qps[c]}; at {header.BitDepth} bits RFC 9924, 5.3.13 allows 0 to {maximumQp}.");
      }

      if (tileBytes[tileHeaderSize - 1] != 0)
        throw new NotSupportedException($"APV tile {tile} sets the reserved_zero_8bits of its tile header, which RFC 9924, 5.3.13 reserves for a later version.");

      // Whatever follows the component data up to tile_size is tile_dummy_byte, 5.3.12, and is skipped.
      var dataAt = tileHeaderSize;
      for (var c = 0; c < components; ++c) {
        _DecodeTileComponent(header, picture, tile, c, qps[c], tileBytes.Slice(dataAt, dataSizes[c]));
        dataAt += dataSizes[c];
      }

      at += (int)tileSize;
    }

    // 5.3.4 closes a frame with filler(): nothing but 0xFF bytes may follow the last tile.
    for (var i = at; i < frame.Length; ++i)
      if (frame[i] != 0xFF)
        throw new InvalidDataException($"An APV frame has the byte 0x{frame[i]:X2} after its last tile, where only 0xFF filler may stand.");

    return picture;
  }

  /// <summary>
  /// Refuses a frame whose stated size its coded data could not fill, before the picture is allocated.
  /// </summary>
  /// <remarks>
  /// Every 8x8 block costs at least two bits — its DC difference and a zero run — so a frame whose tiles
  /// hold fewer bits than twice its block count is damaged whatever else it says. This is the check
  /// that keeps a flipped size bit from becoming a gigabyte allocation.
  /// </remarks>
  private static void _RequirePayloadForPicture(ApvFrameHeader header, long payloadBytes) {
    var blocks = ApvPicture.SampleCount(header.Width, header.Height, header.ChromaFormatIdc) / 64;
    if (blocks * 2 > payloadBytes * 8)
      throw new InvalidDataException(
        $"An APV frame of {header.Width}x{header.Height} codes {blocks} blocks, which need at least {blocks / 4} bytes; its tiles hold {payloadBytes}.");
  }

  private static void _DecodeTileComponent(
    ApvFrameHeader header, ApvPicture picture, int tile, int component, int qp, ReadOnlySpan<byte> data) {
    var column = tile % header.TileColumns;
    var row = tile / header.TileColumns;
    var startX = header.ColumnStart(column);
    var startY = header.RowStart(row);
    var mbColumns = (header.ColumnStart(column + 1) - startX) / ApvFrameHeader.MB_SIZE;
    var mbRows = (header.RowStart(row + 1) - startY) / ApvFrameHeader.MB_SIZE;

    var shift = picture.HorizontalShift(component);
    var blocksAcross = 2 >> shift;
    var plane = picture.Planes[component];
    var stride = picture.Stride(component);

    Span<int> scaledMatrix = stackalloc int[64];
    ApvTransform.ScaledMatrix(header.QuantizationMatrix[component], qp, scaledMatrix);
    var qpShift = qp / 6;

    Span<int> coefficients = stackalloc int[64];
    var state = ApvEntropyState.Initial;
    var bits = new ApvBitReader(data);
    for (var mbY = 0; mbY < mbRows; ++mbY)
      for (var mbX = 0; mbX < mbColumns; ++mbX)
        for (var blockY = 0; blockY < 2; ++blockY)
          for (var blockX = 0; blockX < blocksAcross; ++blockX) {
            var x = (startX + ApvFrameHeader.MB_SIZE * mbX + 8 * blockX) >> shift;
            var y = startY + ApvFrameHeader.MB_SIZE * mbY + 8 * blockY;
            coefficients.Clear();
            ApvEntropy.DecodeBlock(ref bits, coefficients, ref state);
            ApvTransform.Reconstruct(coefficients, scaledMatrix, qpShift, header.BitDepth, plane, y * stride + x, stride);
          }
  }
}
