using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes 320x192 palette pictures as Interplay C93 (Cyberia) tile pictures.</summary>
/// <remarks>
/// Every 8x8 tile takes the cheapest exact mode: keeping the picture of two frames back (E), an
/// 8x8 or four 4x4 copies from the previous picture (2, 6) or from tiles of this one that are
/// already decoded (7), two colours for the tile (8) or for each quarter (A), the grouped (B) and
/// the free four-colour quarters (D), and otherwise its 64 indices (F). Copies never wrap around a
/// row. Indexed input keeps its indices and palette exactly; other input is exact up to 256 colours
/// and median-cut beyond. A palette is written only where it changes.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class C93VideoEncoder : IVideoCodecEncoder<C93VideoEncoder> {

  private const byte _HAS_PALETTE = 1;
  private const byte _FIRST_PICTURE = 2;

  private readonly MediaStreamInfo _stream;
  private readonly StablePaletteIndexer _indexer = new(C93VideoDecoder.Width, C93VideoDecoder.Height, C93VideoDecoder.CodecName);
  private byte[]? _previous;
  private byte[]? _older;

  private C93VideoEncoder(MediaStreamInfo stream) => this._stream = new() {
    Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec,
    CodecId = "c93", Width = C93VideoDecoder.Width, Height = C93VideoDecoder.Height,
    BitsPerPixel = 8, FrameRate = new(25, 2), TimeBase = new(2, 25),
    DeclaredFrameCount = stream.DeclaredFrameCount,
  };

  public static string CodecName => C93VideoDecoder.CodecName;
  public static CodecTag Codec => C93VideoDecoder.Tag;

  public static C93VideoEncoder Create(MediaStreamInfo stream) {
    C93VideoDecoder.Validate(stream);
    return new(stream);
  }

  /// <summary>The format has one rate, twelve and a half pictures a second, whatever the source had.</summary>
  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var (target, palette, paletteChanged) = this._indexer.Index(frame);
    var isFirst = this._previous == null;

    using var output = new MemoryStream();
    output.WriteByte((byte)((isFirst ? _FIRST_PICTURE : 0) | (paletteChanged ? _HAS_PALETTE : 0)));
    this._WriteTiles(output, target);
    if (paletteChanged)
      output.Write(palette);

    this._older = this._previous;
    this._previous = target;
    packet = new(this._stream.Index, output.ToArray(), presentationTimestamp, presentationTimestamp, 1, isFirst);
    return true;
  }

  private void _WriteTiles(MemoryStream output, byte[] target) {
    var previousTiles = this._previous == null ? null : new CyberiaTiles.BlockIndex(this._previous, 8);
    var previousQuarters = this._previous == null ? null : new CyberiaTiles.BlockIndex(this._previous, 4);
    var currentQuarters = new CyberiaTiles.BlockIndex(target, 4);

    for (var y = 0; y < C93VideoDecoder.Height; y += 8)
      for (var x = 0; x < C93VideoDecoder.Width; x += 16) {
        var left = this._Tile(target, x, y, previousTiles, previousQuarters, currentQuarters);
        var right = this._Tile(target, x + 8, y, previousTiles, previousQuarters, currentQuarters);
        output.WriteByte((byte)(left.Mode | right.Mode << 4));
        output.Write(left.Payload);
        output.Write(right.Payload);
      }
  }

  private (int Mode, byte[] Payload) _Tile(
    byte[] target, int x, int y,
    CyberiaTiles.BlockIndex? previousTiles, CyberiaTiles.BlockIndex? previousQuarters, CyberiaTiles.BlockIndex currentQuarters) {
    var at = y * C93VideoDecoder.Width + x;
    if (this._older != null && CyberiaTiles.Same(target, at, this._older, at, 8))
      return (14, []);

    if (previousTiles?.Find(target, at, static (_, _) => true) is { } source) {
      var offset = new byte[2];
      BinaryPrimitives.WriteUInt16LittleEndian(offset, (ushort)source);
      return (2, offset);
    }

    if (previousQuarters != null && CyberiaTiles.Quads(target, x, y, previousQuarters, static (_, _) => true) is { } moved)
      return (6, moved);
    if (CyberiaTiles.Quads(target, x, y, currentQuarters, (from, to) => CyberiaTiles.Decoded(from, to, x, y)) is { } repeated)
      return (7, repeated);

    var colours = CyberiaTiles.Colours(target, x, y, 8);
    if (colours.Count <= 2)
      return (8, CyberiaTiles.TwoColour(target, x, y, colours));
    if (CyberiaTiles.PerQuad(target, x, y, 2) is { } twoColours)
      return (10, twoColours);
    if (CyberiaTiles.Split(target, x, y) is { } grouped)
      return (11, grouped);
    if (CyberiaTiles.PerQuad(target, x, y, 4) is { } fourColours)
      return (13, fourColours);

    var literal = new byte[64];
    for (var row = 0; row < 8; ++row)
      target.AsSpan(at + row * C93VideoDecoder.Width, 8).CopyTo(literal.AsSpan(row * 8));
    return (15, literal);
  }
}
