using System;
using System.Buffers.Binary;

namespace FileFormat.Codecs.Apv;

/// <summary>
/// Codes one picture into an APV access unit: <c>aPv1</c>, one primary-frame PBU, its frame header and
/// its tiles, and a metadata PBU when there is metadata, RFC 9924, 5.3.
/// </summary>
/// <remarks>
/// A constant-QP encoder: every tile component is quantised at the QP the settings give, with
/// OpenAPV's transform, quantiser and dead zones, and entropy-coded with the codes of RFC 9924, 7.2.
/// There is no rate control and no rate-distortion optimisation — OpenAPV's RDOQ and bit-rate modes
/// are left out — so the coefficients are exactly the dead-zone quantiser's and the stream is as
/// large as the QP makes it.
/// </remarks>
internal static class ApvFrameEncoder {

  /// <summary>The <c>group_id</c> the primary frame is written with; zero is reserved for non-frame PBUs.</summary>
  internal const int GROUP_ID = 1;

  /// <summary>The access unit of one picture; <paramref name="metadata"/> is the payload of a metadata PBU behind the frame, empty for none.</summary>
  internal static byte[] EncodeAccessUnit(ApvPicture picture, ApvFrameHeader template, ReadOnlySpan<int> tileQp, ReadOnlySpan<byte> metadata = default) {
    var frame = EncodeFrame(picture, template, tileQp);
    var accessUnit = new byte[4 + _PBU_OVERHEAD + frame.Length + (metadata.IsEmpty ? 0 : _PBU_OVERHEAD + metadata.Length)];
    var span = accessUnit.AsSpan();
    BinaryPrimitives.WriteUInt32BigEndian(span, ApvAccessUnit.SIGNATURE);
    _WritePbu(span[4..], ApvPbu.PRIMARY_FRAME, frame);
    if (!metadata.IsEmpty)
      _WritePbu(span[(4 + _PBU_OVERHEAD + frame.Length)..], ApvPbu.METADATA, metadata);

    return accessUnit;
  }

  /// <summary><c>pbu_size</c> and <c>pbu_header()</c>.</summary>
  private const int _PBU_OVERHEAD = 8;

  private static void _WritePbu(Span<byte> target, int type, ReadOnlySpan<byte> payload) {
    BinaryPrimitives.WriteUInt32BigEndian(target, checked((uint)(4 + payload.Length)));
    target[4] = (byte)type;
    BinaryPrimitives.WriteUInt16BigEndian(target[5..], GROUP_ID);
    target[7] = 0;
    payload.CopyTo(target[_PBU_OVERHEAD..]);
  }

  /// <summary>
  /// The <c>frame()</c> payload. The header's tile sizes are filled in from the tiles, which is why
  /// the tiles are coded before the header is written.
  /// </summary>
  internal static byte[] EncodeFrame(ApvPicture picture, ApvFrameHeader template, ReadOnlySpan<int> tileQp) {
    _PadToMacroblocks(picture);

    var tiles = new byte[template.TileCount][];
    for (var tile = 0; tile < tiles.Length; ++tile)
      tiles[tile] = _EncodeTile(picture, template, tile, tileQp);

    var sizes = new uint[tiles.Length];
    for (var i = 0; i < tiles.Length; ++i)
      sizes[i] = (uint)tiles[i].Length;

    var header = new ApvFrameHeader {
      ProfileIdc = template.ProfileIdc, LevelIdc = template.LevelIdc, BandIdc = template.BandIdc,
      Width = template.Width, Height = template.Height,
      ChromaFormatIdc = template.ChromaFormatIdc, BitDepth = template.BitDepth,
      CaptureTimeDistance = template.CaptureTimeDistance,
      ColorDescriptionPresent = template.ColorDescriptionPresent,
      ColorPrimaries = template.ColorPrimaries, TransferCharacteristics = template.TransferCharacteristics,
      MatrixCoefficients = template.MatrixCoefficients, FullRange = template.FullRange,
      UseQuantizationMatrix = template.UseQuantizationMatrix, QuantizationMatrix = template.QuantizationMatrix,
      TileWidthInMbs = template.TileWidthInMbs, TileHeightInMbs = template.TileHeightInMbs,
      TileSizePresentInFrameHeader = template.TileSizePresentInFrameHeader,
      TileSizesInFrameHeader = template.TileSizePresentInFrameHeader ? sizes : null,
    };

    var bits = new ApvBitWriter();
    header.Write(bits);
    foreach (var tile in tiles) {
      bits.UInt32((uint)tile.Length);
      bits.Bytes(tile);
    }

    return bits.ToArray();
  }

  private static byte[] _EncodeTile(ApvPicture picture, ApvFrameHeader header, int tile, ReadOnlySpan<int> tileQp) {
    var components = header.ComponentCount;
    var data = new byte[components][];
    for (var c = 0; c < components; ++c)
      data[c] = _EncodeTileComponent(picture, header, tile, c, tileQp[c]);

    var headerSize = ApvFrameHeader.TileHeaderSize(components);
    var total = headerSize;
    foreach (var component in data)
      total += component.Length;

    var bytes = new byte[total];
    var span = bytes.AsSpan();
    BinaryPrimitives.WriteUInt16BigEndian(span, (ushort)headerSize);
    BinaryPrimitives.WriteUInt16BigEndian(span[2..], checked((ushort)tile));
    for (var c = 0; c < components; ++c) {
      BinaryPrimitives.WriteUInt32BigEndian(span[(4 + 4 * c)..], (uint)data[c].Length);
      span[4 + 4 * components + c] = (byte)tileQp[c];
    }

    span[headerSize - 1] = 0;
    var at = headerSize;
    foreach (var component in data) {
      component.CopyTo(span[at..]);
      at += component.Length;
    }

    return bytes;
  }

  private static byte[] _EncodeTileComponent(ApvPicture picture, ApvFrameHeader header, int tile, int component, int qp) {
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

    Span<int> weights = stackalloc int[64];
    ApvTransform.QuantiserWeights(header.QuantizationMatrix[component], qp, weights);
    var deadZone = component == 0 ? ApvTransform.LUMA_DEAD_ZONE : ApvTransform.CHROMA_DEAD_ZONE;

    Span<int> coefficients = stackalloc int[64];
    var state = ApvEntropyState.Initial;
    var bits = new ApvBitWriter();
    for (var mbY = 0; mbY < mbRows; ++mbY)
      for (var mbX = 0; mbX < mbColumns; ++mbX)
        for (var blockY = 0; blockY < 2; ++blockY)
          for (var blockX = 0; blockX < blocksAcross; ++blockX) {
            var x = (startX + ApvFrameHeader.MB_SIZE * mbX + 8 * blockX) >> shift;
            var y = startY + ApvFrameHeader.MB_SIZE * mbY + 8 * blockY;
            ApvTransform.Forward(plane, y * stride + x, stride, header.BitDepth, coefficients);
            ApvTransform.Quantise(coefficients, weights, qp, header.BitDepth, deadZone);
            ApvEntropy.EncodeBlock(bits, coefficients, ref state);
          }

    // 5.3.14 ends tile_data() on a byte boundary.
    return bits.ToArray();
  }

  /// <summary>
  /// Fills the coded area outside the visible picture by repeating the last visible column and row,
  /// which costs the fewest coefficients for the blocks that straddle the edge.
  /// </summary>
  private static void _PadToMacroblocks(ApvPicture picture) {
    for (var c = 0; c < picture.ComponentCount; ++c) {
      var plane = picture.Planes[c];
      var stride = picture.Stride(c);
      var visible = picture.VisibleWidth(c);
      for (var y = 0; y < picture.Height; ++y) {
        var row = plane.AsSpan(y * stride, stride);
        row[visible..].Fill(row[visible - 1]);
      }

      var last = plane.AsSpan((picture.Height - 1) * stride, stride);
      for (var y = picture.Height; y < picture.CodedHeight; ++y)
        last.CopyTo(plane.AsSpan(y * stride, stride));
    }
  }

  /// <summary>
  /// RFC 9924, Table 4: the maximum luma sample rate of each level, with the level_idc (thirty times
  /// the level number) it is signalled by.
  /// </summary>
  private static readonly (int LevelIdc, long MaximumLumaSampleRate)[] _Levels = [
    (30, 3_041_280), (33, 6_082_560), (60, 15_667_200), (63, 31_334_400), (90, 66_846_720),
    (93, 133_693_440), (120, 265_420_800), (123, 530_841_600), (150, 1_061_683_200), (153, 2_123_366_400),
    (180, 4_777_574_400), (183, 8_493_465_600), (210, 16_986_931_200), (213, 33_973_862_400),
  ];

  /// <summary>The lowest level whose luma sample rate covers the stream; the highest when none does.</summary>
  internal static int LevelFor(int width, int height, double framesPerSecond) {
    var rate = (long)Math.Ceiling((double)width * height * framesPerSecond);
    foreach (var (levelIdc, maximum) in _Levels)
      if (rate <= maximum)
        return levelIdc;

    return _Levels[^1].LevelIdc;
  }

  /// <summary>profile_idc for the chroma format and depth of each RFC 9924, 9.3 profile; 0 when none.</summary>
  internal static int ProfileFor(int chromaFormatIdc, int bitDepth) => (chromaFormatIdc, bitDepth) switch {
    (2, 10) => 33,
    (2, 12) => 44,
    (3, 10) => 55,
    (3, 12) => 66,
    (4, 10) => 77,
    (4, 12) => 88,
    (0, 10) => 99,
    _ => 0,
  };
}
