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
    var previousBlocks = new _BlockIndex(this._previous, 8);
    var previousQuads = new _BlockIndex(this._previous, 4);
    var currentQuads = new _BlockIndex(target, 4);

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
  private byte[] _Assemble(byte[] target, byte[]? dictionary, _BlockIndex previousBlocks, _BlockIndex previousQuads, _BlockIndex currentQuads) {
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

  private (int Mode, byte[] Payload) _Tile(byte[] target, int x, int y, _BlockIndex previousBlocks, _BlockIndex previousQuads, _BlockIndex currentQuads) {
    var at = y * _WIDTH + x;
    if (_Same(target, at, this._older, at, 8))
      return (14, []);
    if (_Same(target, at, this._previous, at, 8))
      return (3, []);
    if (previousBlocks.Find(target, at, static (_, _) => true) is { } block) {
      var payload = new byte[2];
      BinaryPrimitives.WriteUInt16LittleEndian(payload, (ushort)block);
      return (2, payload);
    }

    var colours = _Colours(target, x, y, 8);

    // Four relative 4x4 vectors (C), then absolute 4x4 copies from the previous (6) or this picture (7).
    if (this._Relative(target, x, y, 4) is { } relative)
      return (12, relative);
    if (_Quads(target, x, y, previousQuads, static (_, _) => true) is { } previous)
      return (6, previous);
    if (_Quads(target, x, y, currentQuads, (source, destination) => _Decoded(source, destination, x, y)) is { } current)
      return (7, current);

    if (colours.Count <= 2)
      return (8, _TwoColour(target, x, y, colours));
    if (_PerQuad(target, x, y, 2) is { } twoColour)
      return (10, twoColour);
    if (this._Relative(target, x, y, 2) is { } small)
      return (9, small);
    if (_Split(target, x, y) is { } split)
      return (11, split);
    if (_PerQuad(target, x, y, 4) is { } fourColour)
      return (13, fourColour);
    if (colours.Count <= 8)
      return (1, _EightColour(target, x, y, colours));

    var raw = new byte[64];
    for (var row = 0; row < 8; ++row)
      target.AsSpan(at + row * _WIDTH, 8).CopyTo(raw.AsSpan(row * 8));
    return (15, raw);
  }

  private static bool _Same(byte[] a, int at, byte[] b, int from, int size) {
    for (var row = 0; row < size; ++row)
      if (!a.AsSpan(at + row * _WIDTH, size).SequenceEqual(b.AsSpan(from + row * _WIDTH, size)))
        return false;
    return true;
  }

  private static List<byte> _Colours(byte[] target, int x, int y, int size) {
    var colours = new List<byte>(8);
    for (var row = 0; row < size; ++row)
      for (var col = 0; col < size; ++col) {
        var value = target[(y + row) * _WIDTH + x + col];
        if (!colours.Contains(value)) {
          colours.Add(value);
          if (colours.Count > 8)
            return colours;
        }
      }
    return colours;
  }

  // A 4x4 copy from this picture is safe only from pixels both decoders have already written:
  // whole tile rows above, or tiles to the left in this tile row.
  private static bool _Decoded(int source, int destination, int tileX, int tileY) {
    var sy = source / _WIDTH;
    var sx = source % _WIDTH;
    return sy + 4 <= tileY || (sy >= tileY && sy + 4 <= tileY + 8 && sx + 4 <= tileX);
  }

  private static byte[]? _Quads(byte[] target, int x, int y, _BlockIndex index, Func<int, int, bool> allowed) {
    var payload = new byte[8];
    for (var q = 0; q < 4; ++q) {
      var at = (y + (q >> 1) * 4) * _WIDTH + x + (q & 1) * 4;
      if (index.Find(target, at, allowed) is not { } source)
        return null;
      BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(q * 2), (ushort)source);
    }
    return payload;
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
            if (!_Same(target, at, this._previous, sy * _WIDTH + sx, size))
              continue;
            payload[s] = (byte)((dx & 15) | (dy & 15) << 4);
            found = true;
          }
      if (!found)
        return null;
    }
    return payload;
  }

  private static byte[] _TwoColour(byte[] target, int x, int y, List<byte> colours) {
    var payload = new byte[10];
    payload[0] = colours[0];
    payload[1] = colours.Count > 1 ? colours[1] : colours[0];
    for (var row = 0; row < 8; ++row) {
      var mask = 0;
      for (var col = 0; col < 8; ++col)
        if (target[(y + row) * _WIDTH + x + col] != payload[0])
          mask |= 1 << col;
      payload[2 + row] = (byte)mask;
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

  // Modes A and D: every 4x4 sub-block with at most two (one-bit mask) or four (two-bit) colours.
  private static byte[]? _PerQuad(byte[] target, int x, int y, int colours) {
    var bits = colours == 2 ? 1 : 2;
    var size = colours + 2 * bits;
    var payload = new byte[4 * size];
    for (var q = 0; q < 4; ++q) {
      var qx = x + (q & 1) * 4;
      var qy = y + (q >> 1) * 4;
      var palette = _Colours(target, qx, qy, 4);
      if (palette.Count > colours)
        return null;
      var block = payload.AsSpan(q * size, size);
      for (var i = 0; i < colours; ++i)
        block[i] = palette[Math.Min(i, palette.Count - 1)];
      var mask = 0u;
      for (var row = 0; row < 4; ++row)
        for (var col = 0; col < 4; ++col)
          mask |= (uint)palette.IndexOf(target[(qy + row) * _WIDTH + qx + col]) << ((row * 4 + col) * bits);
      if (bits == 1)
        BinaryPrimitives.WriteUInt16LittleEndian(block[colours..], (ushort)mask);
      else
        BinaryPrimitives.WriteUInt32LittleEndian(block[colours..], mask);
    }
    return payload;
  }

  // Mode B: per 4x4 sub-block, colours 0/3 for the upper/lower half where a mask bit is clear and
  // colours 1/2 for the left/right half where it is set.
  private static byte[]? _Split(byte[] target, int x, int y) {
    var payload = new byte[24];
    Span<byte> pixels = stackalloc byte[16];
    for (var q = 0; q < 4; ++q) {
      var qx = x + (q & 1) * 4;
      var qy = y + (q >> 1) * 4;
      for (var row = 0; row < 4; ++row)
        target.AsSpan((qy + row) * _WIDTH + qx, 4).CopyTo(pixels[(row * 4)..]);
      if (!_SplitQuad(pixels, payload.AsSpan(q * 6, 6)))
        return null;
    }
    return payload;
  }

  private static bool _SplitQuad(ReadOnlySpan<byte> pixels, Span<byte> block) {
    // Each 2x2 quadrant draws from its row colour (0 above, 3 below) and its column colour
    // (1 left, 2 right). Try the quadrants' own colours for the four roles.
    Span<byte> candidates = stackalloc byte[16];
    var count = 0;
    foreach (var value in pixels)
      if (candidates[..count].IndexOf(value) < 0)
        candidates[count++] = value;
    if (count > 4)
      return false;
    for (var c0 = 0; c0 < count; ++c0)
      for (var c1 = 0; c1 < count; ++c1)
        for (var c2 = 0; c2 < count; ++c2)
          for (var c3 = 0; c3 < count; ++c3) {
            var mask = 0;
            var fits = true;
            for (var i = 0; i < 16 && fits; ++i) {
              var row = i >> 2;
              var col = i & 3;
              var clear = row < 2 ? candidates[c0] : candidates[c3];
              var set = col < 2 ? candidates[c1] : candidates[c2];
              if (pixels[i] == clear)
                continue;
              if (pixels[i] == set)
                mask |= 1 << i;
              else
                fits = false;
            }
            if (!fits)
              continue;
            (block[0], block[1], block[2], block[3]) = (candidates[c0], candidates[c1], candidates[c2], candidates[c3]);
            BinaryPrimitives.WriteUInt16LittleEndian(block[4..], (ushort)mask);
            return true;
          }
    return false;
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

  /// <summary>Every in-bounds block position of a picture, found by content.</summary>
  /// <remarks>Only positions whose block does not wrap past the row end are indexed, which is where
  /// the decoders agree on what an absolute offset copies.</remarks>
  private sealed class _BlockIndex {
    private readonly byte[] _picture;
    private readonly int _size;
    private readonly Dictionary<ulong, List<int>> _positions = [];

    public _BlockIndex(byte[] picture, int size) {
      this._picture = picture;
      this._size = size;
      for (var y = 0; y <= _HEIGHT - size; ++y)
        for (var x = 0; x <= _WIDTH - size; ++x) {
          var at = y * _WIDTH + x;
          var key = this._Key(picture, at);
          if (!this._positions.TryGetValue(key, out var list))
            this._positions.Add(key, list = []);
          if (list.Count < 64)
            list.Add(at);
        }
    }

    public int? Find(byte[] target, int at, Func<int, int, bool> allowed) {
      if (!this._positions.TryGetValue(this._Key(target, at), out var list))
        return null;
      foreach (var candidate in list)
        if (allowed(candidate, at) && _Same(target, at, this._picture, candidate, this._size))
          return candidate;
      return null;
    }

    private ulong _Key(byte[] picture, int at) {
      var hash = 14695981039346656037ul;
      for (var row = 0; row < this._size; ++row)
        for (var col = 0; col < this._size; ++col)
          hash = (hash ^ picture[at + row * _WIDTH + col]) * 1099511628211ul;
      return hash;
    }
  }
}
