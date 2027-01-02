using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes 320x192 palette pictures as Interplay M95 (Cyberia 2) tile frames.</summary>
/// <remarks>
/// Every 8x8 tile takes the cheapest exact mode the decoder offers: keeping the picture of two
/// frames back (E) or copying the previous one in place (3), an absolute 8x8 or four 4x4 copies
/// from the previous picture (2, 6) or from already decoded parts of this one (7), relative
/// 4x4 or 2x2 motion (C, 9), two-colour masks (8, A), the half-split four-colour blocks (B),
/// two-bit four-colour blocks (D), eight colours at three bits (1), and finally 64 literal
/// indices, which go through the frame's packed dictionary (4) when that is smaller than storing
/// them raw (F). Copies never take the row-wrapping or out-of-picture paths on which decoders
/// disagree. Palette slots are kept stable so unchanged colours keep their indices; indexed input
/// keeps its indices and palette exactly, other input is exact up to 256 colours and median-cut
/// beyond. Packets use the M95 packet layout: a flags byte, the coded picture and, when the
/// palette changed, its 768 RGB bytes.
/// </remarks>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class M95VideoEncoder : IVideoCodecEncoder<M95VideoEncoder> {

  private const int _WIDTH = 320;
  private const int _HEIGHT = 192;
  private const int _PIXELS = _WIDTH * _HEIGHT;
  private const int _MAX_CHAIN = 32;

  private readonly MediaStreamInfo _stream;
  private readonly StablePaletteIndexer _indexer;
  private byte[] _previous = new byte[_PIXELS];
  private byte[] _older = new byte[_PIXELS];
  private long _frame;

  private M95VideoEncoder(MediaStreamInfo stream) {
    this._indexer = new(_WIDTH, _HEIGHT, CodecName);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec, CodecId = "m95",
      Width = _WIDTH, Height = _HEIGHT, BitsPerPixel = 8,
      TimeBase = new(1, 14), FrameRate = new(14, 1), DeclaredFrameCount = stream.DeclaredFrameCount,
    };
  }

  public static string CodecName => M95VideoDecoder.CodecName;
  public static CodecTag Codec => CodecTag.FromCharacters("M95 ");
  public static bool Accepts(MediaStreamInfo stream) => M95VideoDecoder.Accepts(stream);

  public static M95VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.Width != _WIDTH || stream.Height != _HEIGHT)
      throw new NotSupportedException("M95 encodes 320x192 indexed pictures.");
    return new(stream);
  }

  /// <summary>The player shows fourteen pictures a second; the container itself stores no timing.</summary>
  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var (target, palette, changed) = this._indexer.Index(frame);
    var previousBlocks = new CyberiaTiles.BlockIndex(this._previous, 8);
    var previousQuads = new CyberiaTiles.BlockIndex(this._previous, 4);
    var currentQuads = new CyberiaTiles.BlockIndex(target, 4);

    var literal = new List<byte[]>();
    for (var y = 0; y < _HEIGHT; y += 8)
      for (var x = 0; x < _WIDTH; x += 8) {
        var (mode, payload) = this._Tile(target, x, y, previousBlocks, previousQuads, currentQuads);
        if (mode == 15)
          literal.Add(payload);
      }

    // The literal tiles, packed into the dictionary, against storing them raw.
    byte[]? dictionary = null;
    if (literal.Count != 0) {
      var all = new byte[literal.Count * 64];
      for (var i = 0; i < literal.Count; ++i)
        literal[i].CopyTo(all, i * 64);
      var packed = _PackDictionary(all);
      if (packed.Length < all.Length)
        dictionary = packed;
    }

    var picture = this._Assemble(target, dictionary, previousBlocks, previousQuads, currentQuads);
    var data = new byte[1 + picture.Length + (changed ? StablePaletteIndexer.PaletteBytes : 0)];
    data[0] = (byte)(changed ? 1 : 0);
    picture.CopyTo(data, 1);
    if (changed)
      palette.CopyTo(data, 1 + picture.Length);

    this._older = this._previous;
    this._previous = target;
    packet = new(this._stream.Index, data, this._frame, this._frame, 1);
    ++this._frame;
    return true;
  }

  // Codes the picture: the dictionary offset, the mode bytes interleaved with each tile's data,
  // then the dictionary. Tile choices are deterministic, so they are made again here in order.
  private byte[] _Assemble(byte[] target, byte[]? dictionary, CyberiaTiles.BlockIndex previousBlocks, CyberiaTiles.BlockIndex previousQuads, CyberiaTiles.BlockIndex currentQuads) {
    using var output = new MemoryStream();
    output.Write([0, 0]);
    var tile = 0;
    for (var y = 0; y < _HEIGHT; y += 8)
      for (var x = 0; x < _WIDTH; x += 16, tile += 2) {
        var first = this._Tile(target, x, y, previousBlocks, previousQuads, currentQuads);
        var second = this._Tile(target, x + 8, y, previousBlocks, previousQuads, currentQuads);
        var firstMode = first.Mode == 15 && dictionary != null ? 4 : first.Mode;
        var secondMode = second.Mode == 15 && dictionary != null ? 4 : second.Mode;
        output.WriteByte((byte)(firstMode | secondMode << 4));
        if (firstMode != 4)
          output.Write(first.Payload);
        if (secondMode != 4)
          output.Write(second.Payload);
      }

    var result = output.ToArray();
    if (dictionary == null)
      return result;
    if (result.Length > ushort.MaxValue)
      throw new InvalidOperationException("M95 tile commands exceed the 16-bit dictionary offset.");
    BinaryPrimitives.WriteUInt16LittleEndian(result, (ushort)result.Length);
    var combined = new byte[result.Length + dictionary.Length];
    result.CopyTo(combined, 0);
    dictionary.CopyTo(combined, result.Length);
    return combined;
  }

  private (int Mode, byte[] Payload) _Tile(byte[] target, int x, int y, CyberiaTiles.BlockIndex previousBlocks, CyberiaTiles.BlockIndex previousQuads, CyberiaTiles.BlockIndex currentQuads) {
    var at = y * _WIDTH + x;
    if (CyberiaTiles.Same(target, at, this._older, at, 8))
      return (14, []);
    if (CyberiaTiles.Same(target, at, this._previous, at, 8))
      return (3, []);
    if (previousBlocks.Find(target, at, static (_, _) => true) is { } block) {
      var payload = new byte[2];
      BinaryPrimitives.WriteUInt16LittleEndian(payload, (ushort)block);
      return (2, payload);
    }

    var colours = CyberiaTiles.Colours(target, x, y, 8);

    // Four relative 4x4 vectors (C), then absolute 4x4 copies from the previous (6) or this picture (7).
    if (this._Relative(target, x, y, 4) is { } relative)
      return (12, relative);
    if (CyberiaTiles.Quads(target, x, y, previousQuads, static (_, _) => true) is { } previous)
      return (6, previous);
    if (CyberiaTiles.Quads(target, x, y, currentQuads, (source, destination) => CyberiaTiles.Decoded(source, destination, x, y)) is { } current)
      return (7, current);

    if (colours.Count <= 2)
      return (8, CyberiaTiles.TwoColour(target, x, y, colours));
    if (CyberiaTiles.PerQuad(target, x, y, 2) is { } twoColour)
      return (10, twoColour);
    if (this._Relative(target, x, y, 2) is { } small)
      return (9, small);
    if (CyberiaTiles.Split(target, x, y) is { } split)
      return (11, split);
    if (CyberiaTiles.PerQuad(target, x, y, 4) is { } fourColour)
      return (13, fourColour);
    if (colours.Count <= 8)
      return (1, _EightColour(target, x, y, colours));

    var raw = new byte[64];
    for (var row = 0; row < 8; ++row)
      target.AsSpan(at + row * _WIDTH, 8).CopyTo(raw.AsSpan(row * 8));
    return (15, raw);
  }

  // One signed-nibble vector per sub-block, within the picture as both decoders bound it.
  private byte[]? _Relative(byte[] target, int x, int y, int size) {
    var count = 64 / (size * size);
    var payload = new byte[count];
    var perRow = 8 / size;
    for (var s = 0; s < count; ++s) {
      var bx = x + s % perRow * size;
      var by = y + s / perRow * size;
      var at = by * _WIDTH + bx;
      var found = false;
      for (var radius = 0; radius <= 8 && !found; ++radius)
        for (var dy = -radius; dy <= radius && !found; ++dy)
          for (var dx = -radius; dx <= radius && !found; ++dx) {
            if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != radius || dx is < -8 or > 7 || dy is < -8 or > 7)
              continue;
            var sx = bx + dx;
            var sy = by + dy;
            if (sx < 0 || sx > _WIDTH - size || sy < 0 || sy > _HEIGHT - size)
              continue;
            if (!CyberiaTiles.Same(target, at, this._previous, sy * _WIDTH + sx, size))
              continue;
            payload[s] = (byte)((dx & 15) | (dy & 15) << 4);
            found = true;
          }
      if (!found)
        return null;
    }
    return payload;
  }

  private static byte[] _EightColour(byte[] target, int x, int y, List<byte> colours) {
    var payload = new byte[32];
    for (var i = 0; i < 8; ++i)
      payload[i] = colours[Math.Min(i, colours.Count - 1)];
    for (var row = 0; row < 8; ++row) {
      var mask = 0;
      for (var col = 0; col < 8; ++col)
        mask |= colours.IndexOf(target[(y + row) * _WIDTH + x + col]) << (col * 3);
      payload[8 + row * 3] = (byte)mask;
      payload[9 + row * 3] = (byte)(mask >> 8);
      payload[10 + row * 3] = (byte)(mask >> 16);
    }
    return payload;
  }

  // The dictionary packing: 16-bit tags read low bit first, a set bit a literal byte, a clear bit
  // a 16-bit match (ten bits of distance, six of length minus three) and a zero match the end.
  private static byte[] _PackDictionary(byte[] data) {
    using var output = new MemoryStream();
    var tagAt = -1L;
    var tag = 0;
    var used = 16;
    var head = new Dictionary<int, List<int>>();

    void Bit(bool set) {
      if (used == 16) {
        if (tagAt >= 0)
          _Patch(output, tagAt, tag);
        tagAt = output.Position;
        output.Write([0, 0]);
        tag = 0;
        used = 0;
      }
      if (set)
        tag |= 1 << used;
      ++used;
    }

    var at = 0;
    while (at < data.Length) {
      var (distance, length) = (0, 0);
      if (at + 3 <= data.Length && head.TryGetValue(data[at] | data[at + 1] << 8 | data[at + 2] << 16, out var positions)) {
        var limit = Math.Min(66, data.Length - at);
        for (int i = positions.Count - 1, steps = 0; i >= 0 && steps < _MAX_CHAIN; --i, ++steps) {
          var candidate = positions[i];
          if (at - candidate > 1023)
            break;
          var found = 0;
          while (found < limit && data[candidate + found] == data[at + found])
            ++found;
          if (found > length)
            (distance, length) = (at - candidate, found);
        }
      }

      var step = 1;
      if (length >= 3) {
        Bit(false);
        var token = distance | (length - 3) << 10;
        output.WriteByte((byte)token);
        output.WriteByte((byte)(token >> 8));
        step = length;
      } else {
        Bit(true);
        output.WriteByte(data[at]);
      }
      for (var end = at + step; at < end; ++at)
        if (at + 3 <= data.Length) {
          var key = data[at] | data[at + 1] << 8 | data[at + 2] << 16;
          if (!head.TryGetValue(key, out var list))
            head.Add(key, list = []);
          list.Add(at);
        }
    }

    Bit(false);
    output.Write([0, 0]);
    _Patch(output, tagAt, tag);
    return output.ToArray();
  }

  private static void _Patch(MemoryStream output, long at, int tag) {
    var end = output.Position;
    output.Position = at;
    output.WriteByte((byte)tag);
    output.WriteByte((byte)(tag >> 8));
    output.Position = end;
  }
}
