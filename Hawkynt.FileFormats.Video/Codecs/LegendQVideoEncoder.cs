using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.LegendQ;

namespace FileFormat.Codecs;

/// <summary>Encodes Legend Entertainment Q version 4 pictures, lossless over a VGA palette.</summary>
/// <remarks>
/// Writes what Legend's silent version 4 movies (<c>logosvga.q</c>, <c>open1.q</c>, <c>still06.q</c>)
/// hold: a full palette and a raw-tile mode marker before the first picture, a pattern table where it
/// pays, and full-picture chunks of 4x4 tiles. Each tile takes the cheapest exact form among skip runs
/// (<c>FF</c>, <c>F9</c>), copies of the left tile (<c>F9</c>), relative copies (<c>FD</c>/<c>FE</c>),
/// motion copies (<c>FC</c>), solid fills, two-colour masks (pattern-table index or inline) and raw
/// tiles in runs (<c>FB</c>: sixteen indices, or two- or three-bit packed indices with three to eight
/// colours). Opcodes take the bytes from <c>F8</c> up, so a tile can only start with such a colour in
/// a packed raw tile: solid and two-colour tiles in entries F8-FF are packed instead, and the one tile
/// that cannot be stored exactly — more than eight colours, the first of them F8 or above — has that
/// colour replaced by the nearest entry below F8. NihAV Game Tool 0.6.0 decoded the muxed output
/// pixel-exactly.
/// </remarks>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class LegendQVideoEncoder : IVideoCodecEncoder<LegendQVideoEncoder> {

  /// <summary>The first byte value that is an opcode rather than a colour where a tile starts.</summary>
  internal const int Opcodes = 0xF8;

  /// <summary>The frame rate of Legend's movies, used when the request states none.</summary>
  internal const int DefaultFramesPerSecond = 10;

  internal const int HeaderSize = 26;

  private readonly MediaStreamInfo _stream;
  private readonly VgaPaletteMapper _mapper = new(256, replicate: true);
  private readonly int _columns;
  private readonly int _rows;
  private readonly byte[] _canvas;
  private readonly ushort[] _patterns = new ushort[128];
  private readonly Dictionary<ushort, byte> _patternIndex = [];
  private byte[]? _palette;

  private LegendQVideoEncoder(MediaStreamInfo requested, int fps) {
    this._columns = requested.Width / 4;
    this._rows = requested.Height / 4;
    this._canvas = new byte[requested.Width * requested.Height];
    var header = new byte[HeaderSize];
    header[0] = 0x39;
    header[1] = 0x68;
    header[2] = 4;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)this._columns);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), (ushort)this._rows);
    header[8] = 4;
    header[9] = 4;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (ushort)Math.Clamp(requested.DeclaredFrameCount ?? 1, 1, ushort.MaxValue));
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), HeaderSize);
    header[16] = (byte)fps;
    // Constant in Legend's version 4 files; bytes 18 and 19 vary between them and are left zero.
    header[17] = 0xF6;
    header[20] = 1;
    header[21] = 3;
    this._stream = new() {
      Index = requested.Index, Kind = MediaStreamKind.Video, Codec = Codec, CodecId = "q",
      Width = requested.Width, Height = requested.Height, BitsPerPixel = 8,
      TimeBase = new(1, fps), FrameRate = new(fps, 1), DeclaredFrameCount = requested.DeclaredFrameCount,
      CodecPrivateData = header,
    };
  }

  /// <inheritdoc />
  public static string CodecName => LegendQVideoDecoder.CodecName;

  /// <summary>The local tag the Q demuxer gives its video.</summary>
  public static CodecTag Codec => LegendQContainer.VideoCodec;

  /// <inheritdoc />
  public static bool Accepts(MediaStreamInfo stream) => LegendQVideoDecoder.Accepts(stream);

  /// <summary>Creates an encoder for 4x4-aligned pictures up to 800x600 at 1-255 whole frames per second.</summary>
  public static LegendQVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("Legend Q encodes 8-bit indexed QVID video.");
    if (stream.Width is < 4 or > 800 || stream.Height is < 4 or > 600 || stream.Width % 4 != 0 || stream.Height % 4 != 0)
      throw new NotSupportedException("Legend Q pictures are 4x4-aligned and at most 800x600.");

    int fps;
    if (stream.FrameRate is { Denominator: 1, Numerator: >= 1 and <= 255 } rate)
      fps = (int)rate.Numerator;
    else if (stream.TimeBase is { Numerator: 1, Denominator: >= 1 and <= 255 } clock)
      fps = (int)clock.Denominator;
    else if (!stream.FrameRate.IsKnown && !stream.TimeBase.IsKnown)
      fps = DefaultFramesPerSecond;
    else
      throw new NotSupportedException("Legend Q stores a whole frame rate of 1 to 255 frames per second.");
    return new(stream, fps);
  }

  /// <inheritdoc />
  public MediaStreamInfo DescribeStream() => this._stream;

  /// <inheritdoc />
  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var (indices, palette) = this._mapper.Map(frame, this._stream.Width, this._stream.Height);
    var first = this._palette == null;
    var output = new MemoryStream();

    var changed = -1;
    for (var i = 0; i < 256; ++i)
      if (first || !palette.AsSpan(i * 3, 3).SequenceEqual(this._palette.AsSpan(i * 3, 3)))
        changed = i;
    if (changed >= 0)
      _Chunk(output, 1, palette.AsSpan(0, (changed + 1) * 3));
    if (first)
      _Chunk(output, 7, []);

    var tiles = this._Tiles(indices);
    var table = this._ChoosePatterns(tiles);
    if (table != null) {
      var bytes = new byte[table.Length * 2];
      for (var i = 0; i < table.Length; ++i)
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), table[i]);
      _Chunk(output, 5, bytes);
      table.CopyTo(this._patterns, 0);
      this._patternIndex.Clear();
      for (var i = 0; i < 128; ++i)
        this._patternIndex.TryAdd(this._patterns[i], (byte)i);
    }

    _Chunk(output, 2, this._Picture(tiles, first, palette));
    this._palette = palette;
    packet = new(this._stream.Index, output.ToArray(), presentationTimestamp, presentationTimestamp, 1, IsKeyFrame: first);
    return true;
  }

  private static void _Chunk(MemoryStream output, ushort kind, ReadOnlySpan<byte> payload) {
    Span<byte> header = stackalloc byte[LegendQContainer.ChunkHeaderSize];
    BinaryPrimitives.WriteUInt16LittleEndian(header, kind);
    BinaryPrimitives.WriteUInt32LittleEndian(header[2..], (uint)payload.Length);
    output.Write(header);
    output.Write(payload);
  }

  // Splits the picture into tiles of sixteen indices in raster order.
  private byte[][] _Tiles(byte[] indices) {
    var width = this._stream.Width;
    var tiles = new byte[this._columns * this._rows][];
    for (var t = 0; t < tiles.Length; ++t) {
      var tile = tiles[t] = new byte[16];
      var offset = t / this._columns * width * 4 + t % this._columns * 4;
      for (var row = 0; row < 4; ++row)
        indices.AsSpan(offset + row * width, 4).CopyTo(tile.AsSpan(row * 4));
    }
    return tiles;
  }

  // A two-colour tile's mask with the colour of pixel 8 as the second colour, so the mask's first
  // byte has its top bit set and can be stored inline.
  private static bool _TwoColours(byte[] tile, out byte first, out byte second, out ushort mask) {
    second = tile[8];
    first = second;
    mask = 0;
    for (var i = 0; i < 16; ++i) {
      if (tile[i] == second) {
        mask |= (ushort)(0x8000 >> i);
        continue;
      }
      if (first == second)
        first = tile[i];
      else if (tile[i] != first)
        return false;
    }
    return first != second;
  }

  // Picks a new pattern table when its uses this picture outweigh the current table's plus the chunk.
  private ushort[]? _ChoosePatterns(byte[][] tiles) {
    var counts = new Dictionary<ushort, int>();
    foreach (var tile in tiles)
      if (_TwoColours(tile, out _, out _, out var mask))
        counts[mask] = counts.GetValueOrDefault(mask) + 1;

    var current = 0;
    foreach (var (mask, count) in counts)
      if (this._patternIndex.ContainsKey(mask))
        current += count;

    var ranked = new List<KeyValuePair<ushort, int>>(counts);
    ranked.RemoveAll(static p => p.Value < 3);
    ranked.Sort(static (a, b) => b.Value != a.Value ? b.Value.CompareTo(a.Value) : a.Key.CompareTo(b.Key));
    if (ranked.Count > 128)
      ranked.RemoveRange(128, ranked.Count - 128);

    var gain = 0;
    foreach (var (_, count) in ranked)
      gain += count;
    if (gain - LegendQContainer.ChunkHeaderSize - 2 * ranked.Count <= current)
      return null;

    var table = new ushort[ranked.Count];
    for (var i = 0; i < table.Length; ++i)
      table[i] = ranked[i].Key;
    return table;
  }

  private enum Last { Start, Skip, Relative, Other }

  private byte[] _Picture(byte[][] tiles, bool first, byte[] palette) {
    var output = new List<byte>();
    var raw = new List<byte[]>();
    var last = Last.Start;
    var count = tiles.Length;
    var tile = 0;
    while (tile < count) {
      var target = tiles[tile];

      // More than eight colours and an opcode byte first: no form holds that tile exactly.
      if (target[0] >= Opcodes && _Distinct(target) > 8 && (first || !this._Equals(tile, target))) {
        target = (byte[])target.Clone();
        var replaced = target[0];
        var replacement = _Nearest(palette, replaced);
        for (var i = 0; i < 16; ++i)
          if (target[i] == replaced)
            target[i] = replacement;
        tiles[tile] = target;
      }

      // A run of tiles the canvas already shows.
      if (!first && this._Equals(tile, target)) {
        _Flush(output, raw, ref last);
        var run = 1;
        while (tile + run < count && this._Equals(tile + run, tiles[tile + run]))
          ++run;
        output.Add(0xFF);
        var left = run - 1;
        while (left > 0) {
          var part = Math.Min(255, left);
          output.Add(0xF9);
          output.Add((byte)part);
          left -= part;
          if (left > 0) {
            output.Add(0xFF);
            --left;
          }
        }
        last = Last.Skip;
        tile += run;
        continue;
      }

      // A run of tiles equal to the tile on their left, after an operation that lets F9 copy it.
      if (tile > 0 && (last is Last.Other || raw.Count != 0) && _Same(tiles[tile - 1], target)) {
        _Flush(output, raw, ref last);
        var run = 1;
        while (run < 255 && tile + run < count && _Same(tiles[tile + run - 1], tiles[tile + run]))
          ++run;
        output.Add(0xF9);
        output.Add((byte)run);
        for (var i = 0; i < run; ++i)
          this._Store(tile + i, tiles[tile + i]);
        tile += run;
        continue;
      }

      var solid = Array.TrueForAll(target, value => value == target[0]);
      byte colour0 = 0, colour1 = 0;
      ushort mask = 0;
      var two = !solid && _TwoColours(target, out colour0, out colour1, out mask);
      byte? patternIndex = null;
      if (two && colour0 >= Opcodes) {
        // Only a table mask can name the colours the other way round.
        if (colour1 < Opcodes && this._patternIndex.TryGetValue((ushort)~mask, out var inverted)) {
          (colour0, colour1) = (colour1, colour0);
          patternIndex = inverted;
        } else
          two = false;
      } else if (two && this._patternIndex.TryGetValue(mask, out var index))
        patternIndex = index;

      if (solid && target[0] >= Opcodes)
        solid = false;

      if (solid) {
        _Flush(output, raw, ref last);
        output.Add(target[0]);
        output.Add(target[0]);
        last = Last.Other;
      } else if (this._Copy(tile, target, first) is { } copy) {
        _Flush(output, raw, ref last);
        output.Add(copy.Opcode);
        output.Add(copy.Operand);
        last = copy.Opcode == 0xFC ? Last.Other : Last.Relative;
      } else if (two) {
        _Flush(output, raw, ref last);
        output.Add(colour0);
        output.Add(colour1);
        if (patternIndex is { } stored)
          output.Add(stored);
        else {
          output.Add((byte)mask);
          output.Add((byte)(mask >> 8));
        }
        last = Last.Other;
      } else {
        raw.Add(target);
        if (raw.Count == 255)
          _Flush(output, raw, ref last);
      }

      this._Store(tile, target);
      ++tile;
    }

    _Flush(output, raw, ref last);
    return [.. output];
  }

  private bool _Equals(int tile, byte[] target) {
    var width = this._stream.Width;
    var offset = tile / this._columns * width * 4 + tile % this._columns * 4;
    for (var row = 0; row < 4; ++row)
      if (!this._canvas.AsSpan(offset + row * width, 4).SequenceEqual(target.AsSpan(row * 4, 4)))
        return false;
    return true;
  }

  private void _Store(int tile, byte[] target) {
    var width = this._stream.Width;
    var offset = tile / this._columns * width * 4 + tile % this._columns * 4;
    for (var row = 0; row < 4; ++row)
      target.AsSpan(row * 4, 4).CopyTo(this._canvas.AsSpan(offset + row * width, 4));
  }

  private static bool _Same(byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b);

  private static int _Distinct(byte[] tile) {
    Span<bool> seen = stackalloc bool[256];
    var count = 0;
    foreach (var value in tile)
      if (!seen[value]) {
        seen[value] = true;
        ++count;
      }
    return count;
  }

  // The palette entry below F8 closest to the given one, by squared RGB distance.
  private static byte _Nearest(byte[] palette, byte entry) {
    int r = palette[entry * 3], g = palette[entry * 3 + 1], b = palette[entry * 3 + 2];
    var best = 0;
    var bestDistance = int.MaxValue;
    for (var i = 0; i < Opcodes; ++i) {
      int dr = palette[i * 3] - r, dg = palette[i * 3 + 1] - g, db = palette[i * 3 + 2] - b;
      var distance = dr * dr + dg * dg + db * db;
      if (distance < bestDistance) {
        best = i;
        bestDistance = distance;
      }
    }
    return (byte)best;
  }

  // A two-byte copy from the canvas as it stands while this tile is decoded: tiles before it already
  // hold this picture, tiles after it still hold the previous one. The first picture copies only from
  // tiles it has drawn, since players need not start from a black canvas.
  private (byte Opcode, byte Operand)? _Copy(int tile, byte[] target, bool first) {
    var columns = this._columns;
    var count = columns * this._rows;
    foreach (var delta in (ReadOnlySpan<int>)[1, columns, columns - 1, columns + 1]) {
      if (delta is < 1 or > 256)
        continue;
      if (delta <= tile && this._Equals(tile - delta, target))
        return (0xFE, (byte)(delta - 1));
      if (!first && tile + delta < count && this._Equals(tile + delta, target))
        return (0xFD, (byte)(delta - 1));
    }

    int x = tile % columns, y = tile / columns;
    for (var code = 0; code < 256; ++code) {
      var dx = _MotionX(code & 15);
      var dy = _MotionY(code >> 4);
      var reference = (y + dy) * columns + x + dx;
      if ((uint)(x + dx) < (uint)columns && (uint)(y + dy) < (uint)this._rows && (!first || reference < tile) && this._Equals(reference, target))
        return (0xFC, (byte)code);
    }
    return null;
  }

  private static int _MotionX(int code) => code < 8 ? code : code == 8 ? -8 : 8 - code;

  private static int _MotionY(int code) => code switch { 0 => 8, 1 => 9, 8 => -8, 9 => -9, _ => _MotionX(code) };

  // Writes the pending raw tiles as one FB run in mode 7.
  private static void _Flush(List<byte> output, List<byte[]> raw, ref Last last) {
    if (raw.Count == 0)
      return;
    output.Add(0xFB);
    output.Add((byte)raw.Count);
    foreach (var tile in raw)
      _RawTile(output, tile);
    raw.Clear();
    last = Last.Other;
  }

  private static void _RawTile(List<byte> output, byte[] tile) {
    Span<byte> colours = stackalloc byte[16];
    var count = 0;
    foreach (var value in tile)
      if (colours[..count].IndexOf(value) < 0)
        colours[count++] = value;

    var literalCost = 16;
    var packedCost = count <= 4 ? 5 + Math.Max(3, count) : count <= 8 ? 7 + count : int.MaxValue;
    if (literalCost <= packedCost && tile[0] < Opcodes) {
      output.AddRange(tile);
      return;
    }

    var used = Math.Max(3, count);
    for (var i = count; i < used; ++i)
      colours[i] = colours[0];
    var bits = used <= 4 ? 2 : 3;
    output.Add((byte)(0xF6 + used));
    ulong packed = 0;
    for (var i = 0; i < 16; ++i)
      packed |= (ulong)colours[..count].IndexOf(tile[i]) << (bits * i);
    if (bits == 2) {
      for (var i = 0; i < 4; ++i)
        output.Add((byte)(packed >> (8 * i)));
    } else {
      // Two 24-bit words: rows 0-1, then rows 2-3.
      for (var i = 0; i < 3; ++i)
        output.Add((byte)(packed >> (8 * i)));
      for (var i = 0; i < 3; ++i)
        output.Add((byte)(packed >> (24 + 8 * i)));
    }
    for (var i = 0; i < used; ++i)
      output.Add(colours[i]);
  }
}
