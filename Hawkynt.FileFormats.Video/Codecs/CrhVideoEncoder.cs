using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes pictures as Kalisto CRH frames: three 5-bit component planes and a 20x20 tile map.</summary>
/// <remarks>
/// Each 20x20 tile picks the component that is stored as itself (tile modes 0-2) and, for the
/// other two, the step and offset of the linear prediction from it that leaves the smoothest
/// residual planes; a tile keeps the previous picture's parameters while they stay nearly as good,
/// so its residuals remain copyable. Every coding is exact over RGB555 (step zero and offset 16
/// always is), so a picture that is already RGB555 survives bit for bit; eight-bit colour is
/// reduced to five bits. The planes are coded with the run, current-plane and previous-plane copy
/// commands, choosing per position the command that covers the most pixels per bit. Dark Earth
/// (320x200) uses 16-bit references, Nightmare Creatures (320x240) 17-bit ones. Plane and tile
/// map sizes follow the original files, including the two spare bytes after each plane.
/// </remarks>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class CrhVideoEncoder : IVideoCodecEncoder<CrhVideoEncoder> {

  private const int _WIDTH = 320;
  private const int _TILE = 20;
  private const int _MAX_COUNT = 255;
  private const int _HASH_BITS = 15;
  private const int _MAX_CHAIN = 24;

  private readonly MediaStreamInfo _stream;
  private readonly int _height;
  private readonly int _offsetBits;
  private readonly int _tiles;
  private byte[][]? _previous;
  private (int Mode, int Step1, int Step2, int Offset1, int Offset2)[]? _parameters;
  private long _frame;

  private CrhVideoEncoder(MediaStreamInfo stream) {
    this._height = stream.Height;
    this._offsetBits = stream.Height == 200 ? 16 : 17;
    this._tiles = _WIDTH / _TILE * (stream.Height / _TILE);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, CodecId = stream.Height == 200 ? "crh-de" : "crh-nc",
      Width = _WIDTH, Height = stream.Height, BitsPerPixel = 15,
      TimeBase = new(1, 15), FrameRate = new(15, 1), DeclaredFrameCount = stream.DeclaredFrameCount,
    };
  }

  public static string CodecName => CrhVideoDecoder.CodecName;
  /// <summary>CRH files name no codec; this tag only lets a caller ask for the encoder, whose variant follows the height.</summary>
  public static CodecTag Codec => CodecTag.FromCharacters("CRH ");

  public static bool Accepts(MediaStreamInfo stream)
    => CrhVideoDecoder.Accepts(stream) || stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(Codec);

  public static CrhVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    var height = stream.CodecId switch { "crh-de" => 200, "crh-nc" => 240, _ => stream.Height };
    if (!Accepts(stream) || stream.Width != _WIDTH || stream.Height != height || height is not (200 or 240))
      throw new NotSupportedException("CRH encodes 320x200 Dark Earth (crh-de) or 320x240 Nightmare Creatures (crh-nc) pictures.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != _WIDTH || frame.Height != this._height || !frame.HasEnoughPixelData)
      throw new InvalidDataException($"CRH pictures of this stream are {_WIDTH}x{this._height}.");
    var rgb = frame.ToRgb24();

    var pixels = _WIDTH * this._height;
    var planes = new[] { new byte[pixels], new byte[pixels], new byte[pixels] };
    var parameters = new (int Mode, int Step1, int Step2, int Offset1, int Offset2)[this._tiles];
    var tile = 0;
    for (var ty = 0; ty < this._height; ty += _TILE)
      for (var tx = 0; tx < _WIDTH; tx += _TILE, ++tile)
        parameters[tile] = this._Tile(rgb, planes, tx, ty, this._parameters?[tile]);

    var key = this._previous == null;
    var coded = new byte[3][];
    for (var c = 0; c < 3; ++c)
      coded[c] = this._Plane(planes[c], this._previous?[c]);
    var map = _Map(parameters);

    var size = 16 + coded[0].Length + coded[1].Length + coded[2].Length + 4 + map.Length;
    var data = new byte[size];
    BinaryPrimitives.WriteInt32LittleEndian(data, size - 4);
    var at = 16;
    for (var c = 0; c < 3; ++c) {
      BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4 + 4 * c), coded[c].Length);
      coded[c].CopyTo(data, at);
      at += coded[c].Length;
    }
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), map.Length);
    map.CopyTo(data, at + 4);

    this._previous = planes;
    this._parameters = parameters;
    // CRH frames carry no timestamps; they are numbered at the fixed fifteen per second.
    packet = new(this._stream.Index, data, this._frame, this._frame, 1, key);
    ++this._frame;
    return true;
  }

  // Which channel each tile mode stores as itself, and which ones it predicts from it: the
  // component corrected by the second step/offset pair (plane 0) and by the first (plane 1).
  private static readonly int[] _Base = [2, 1, 0];
  private static readonly int[] _First = [0, 2, 1];
  private static readonly int[] _Second = [1, 0, 2];

  private (int Mode, int Step1, int Step2, int Offset1, int Offset2) _Tile(
      byte[] rgb, byte[][] planes, int tx, int ty, (int Mode, int Step1, int Step2, int Offset1, int Offset2)? previous) {
    Span<byte> channel0 = stackalloc byte[_TILE * _TILE];
    Span<byte> channel1 = stackalloc byte[_TILE * _TILE];
    Span<byte> channel2 = stackalloc byte[_TILE * _TILE];
    for (var y = 0; y < _TILE; ++y)
      for (var x = 0; x < _TILE; ++x) {
        var at = ((ty + y) * _WIDTH + tx + x) * 3;
        channel0[y * _TILE + x] = (byte)(rgb[at] >> 3);
        channel1[y * _TILE + x] = (byte)(rgb[at + 1] >> 3);
        channel2[y * _TILE + x] = (byte)(rgb[at + 2] >> 3);
      }

    var best = (Mode: 0, Step1: 0, Step2: 0, Offset1: 8, Offset2: 8);
    var bestCost = int.MaxValue;
    for (var mode = 0; mode < 3; ++mode) {
      var b = _Pick(channel0, channel1, channel2, _Base[mode]);
      var (step2, offset2, cost2) = _Fit(_Pick(channel0, channel1, channel2, _First[mode]), b);
      var (step1, offset1, cost1) = _Fit(_Pick(channel0, channel1, channel2, _Second[mode]), b);
      var cost = cost1 + cost2 + _Roughness(b, 0);
      if (cost < bestCost) {
        bestCost = cost;
        best = (mode, step1, step2, offset1, offset2);
      }
    }

    // Unchanged parameters keep the residuals of a still area identical to the previous picture's.
    if (previous is { } kept && _Cost(channel0, channel1, channel2, kept) is { } keptCost && keptCost <= bestCost + bestCost / 8 + 4)
      best = kept;

    var source = _Pick(channel0, channel1, channel2, _Base[best.Mode]);
    var first = _Pick(channel0, channel1, channel2, _First[best.Mode]);
    var second = _Pick(channel0, channel1, channel2, _Second[best.Mode]);
    for (var y = 0; y < _TILE; ++y)
      for (var x = 0; x < _TILE; ++x) {
        var i = y * _TILE + x;
        var plane = (ty + y) / 2 * (_WIDTH * 2) + (tx + x) * 2 + ((ty + y) & 1);
        var c2 = source[i];
        planes[2][plane] = c2;
        planes[0][plane] = (byte)(first[i] - _Correction(c2, best.Step2, best.Offset2));
        planes[1][plane] = (byte)(second[i] - _Correction(c2, best.Step1, best.Offset1));
      }
    return best;

    static Span<byte> _Pick(Span<byte> r, Span<byte> g, Span<byte> b, int channel) => channel switch { 0 => r, 1 => g, _ => b };
  }

  private static int _Correction(int c2, int step, int offset) => c2 * step * 4 / 32 + offset * 2 - 16;

  // The step whose residual is smoothest, and an offset that keeps every residual within five bits.
  private static (int Step, int Offset, int Cost) _Fit(ReadOnlySpan<byte> target, ReadOnlySpan<byte> source) {
    var best = (Step: 0, Offset: 8, Cost: int.MaxValue);
    Span<int> residual = stackalloc int[target.Length];
    for (var step = 0; step < 16; ++step) {
      var low = int.MaxValue;
      var high = int.MinValue;
      for (var i = 0; i < target.Length; ++i) {
        residual[i] = target[i] - source[i] * step * 4 / 32;
        low = Math.Min(low, residual[i]);
        high = Math.Max(high, residual[i]);
      }
      // The residual is r - (2 * offset - 16); it must lie in 0..31 for every pixel.
      var offset = Math.Min(15, (low + 16) >> 1);
      if (offset < 0 || 2 * offset - 16 < high - 31)
        continue;
      var cost = 0;
      for (var i = 1; i < residual.Length; ++i)
        if (i % _TILE != 0 && residual[i] != residual[i - 1])
          ++cost;
      for (var i = _TILE; i < residual.Length; ++i)
        if (residual[i] != residual[i - _TILE])
          ++cost;
      if (cost < best.Cost)
        best = (step, offset, cost);
    }
    return best;
  }

  private static int _Roughness(ReadOnlySpan<byte> values, int bias) {
    var cost = bias;
    for (var i = 1; i < values.Length; ++i)
      if (i % _TILE != 0 && values[i] != values[i - 1])
        ++cost;
    for (var i = _TILE; i < values.Length; ++i)
      if (values[i] != values[i - _TILE])
        ++cost;
    return cost;
  }

  private static int? _Cost(Span<byte> r, Span<byte> g, Span<byte> b, (int Mode, int Step1, int Step2, int Offset1, int Offset2) p) {
    var source = p.Mode switch { 0 => b, 1 => g, _ => r };
    var first = p.Mode switch { 0 => r, 1 => b, _ => g };
    var second = p.Mode switch { 0 => g, 1 => r, _ => b };
    Span<byte> a = stackalloc byte[source.Length];
    Span<byte> c = stackalloc byte[source.Length];
    for (var i = 0; i < source.Length; ++i) {
      var x = first[i] - _Correction(source[i], p.Step2, p.Offset2);
      var y = second[i] - _Correction(source[i], p.Step1, p.Offset1);
      if (x is < 0 or > 31 || y is < 0 or > 31)
        return null;
      a[i] = (byte)x;
      c[i] = (byte)y;
    }
    return _Roughness(a, 0) + _Roughness(c, 0) + _Roughness(source, 0);
  }

  private static byte[] _Map((int Mode, int Step1, int Step2, int Offset1, int Offset2)[] parameters) {
    var bits = new _BitWriter();
    bits.Write(_TILE, 8, true);
    bits.Write(_TILE, 8, true);
    foreach (var p in parameters) {
      bits.Write(p.Mode, 2, true);
      bits.Write(p.Step1, 4, true);
      bits.Write(p.Step2, 4, true);
      bits.Write(p.Offset1, 4, true);
      bits.Write(p.Offset2, 4, true);
    }
    return bits.ToArray(0);
  }

  // Greedy plane coding: at each position the run, the copy from the previous plane at the same
  // place, or the best hashed copy from the current or previous plane, whichever covers the most
  // pixels per coded bit.
  private byte[] _Plane(byte[] plane, byte[]? previous) {
    var length = plane.Length;
    var head = new int[1 << _HASH_BITS];
    var chain = new int[length];
    Array.Fill(head, -1);
    int[]? previousHead = null;
    int[]? previousChain = null;
    if (previous != null) {
      previousHead = new int[1 << _HASH_BITS];
      previousChain = new int[length];
      Array.Fill(previousHead, -1);
      for (var at = 0; at + 4 <= length; ++at) {
        var hash = _Hash(previous, at);
        previousChain[at] = previousHead[hash];
        previousHead[hash] = at;
      }
    }

    var copyBits = 2 + this._offsetBits + 8;
    var bits = new _BitWriter();
    var inserted = 0;
    var p = 0;
    while (p < length) {
      var limit = Math.Min(_MAX_COUNT, length - p);
      var run = 1;
      while (run < limit && plane[p + run] == plane[p])
        ++run;

      var (copy, fromPrevious, source) = (0, false, 0);
      if (previous != null) {
        copy = plane.AsSpan(p, limit).CommonPrefixLength(previous.AsSpan(p, limit));
        (fromPrevious, source) = (true, p);
      }
      if (p + 4 <= length) {
        var hash = _Hash(plane, p);
        var steps = 0;
        for (var candidate = head[hash]; candidate >= 0 && steps < _MAX_CHAIN; candidate = chain[candidate], ++steps) {
          var found = _Match(plane, p, plane, candidate, limit);
          if (found > copy)
            (copy, fromPrevious, source) = (found, false, candidate);
        }
        if (previousHead != null) {
          steps = 0;
          for (var candidate = previousHead[hash]; candidate >= 0 && steps < _MAX_CHAIN; candidate = previousChain![candidate], ++steps) {
            var found = _Match(plane, p, previous!, candidate, limit);
            if (found > copy)
              (copy, fromPrevious, source) = (found, true, candidate);
          }
        }
      }

      int count;
      if (copy * 14 > run * copyBits) {
        bits.Write(1, 1);
        bits.Write(fromPrevious ? 1 : 0, 1);
        bits.Write(source, this._offsetBits);
        bits.Write(copy, 8);
        count = copy;
      } else {
        bits.Write(0, 1);
        bits.Write(plane[p], 5);
        bits.Write(run, 8);
        count = run;
      }

      p += count;
      for (; inserted + 4 <= length && inserted < p; ++inserted) {
        var hash = _Hash(plane, inserted);
        chain[inserted] = head[hash];
        head[hash] = inserted;
      }
    }
    // The original planes end with two spare bytes after the last whole byte.
    return bits.ToArray(2);
  }

  private static int _Match(byte[] target, int at, byte[] reference, int from, int limit) {
    limit = Math.Min(limit, reference.Length - from);
    return target.AsSpan(at, limit).CommonPrefixLength(reference.AsSpan(from, limit));
  }

  private static int _Hash(byte[] data, int at)
    => (int)((uint)(data[at] | data[at + 1] << 8 | data[at + 2] << 16 | data[at + 3] << 24) * 2654435761u >> (32 - _HASH_BITS));

  /// <summary>LSB-first bit packing; a field is stored least significant bit first unless asked otherwise.</summary>
  private sealed class _BitWriter {
    private readonly MemoryStream _bytes = new();
    private int _current;
    private int _used;

    public void Write(int value, int count, bool mostSignificantFirst = false) {
      for (var i = 0; i < count; ++i) {
        var bit = (value >> (mostSignificantFirst ? count - 1 - i : i)) & 1;
        this._current |= bit << this._used;
        if (++this._used == 8) {
          this._bytes.WriteByte((byte)this._current);
          this._current = 0;
          this._used = 0;
        }
      }
    }

    public byte[] ToArray(int spare) {
      if (this._used > 0) {
        this._bytes.WriteByte((byte)this._current);
        this._current = 0;
        this._used = 0;
      }
      for (var i = 0; i < spare; ++i)
        this._bytes.WriteByte(0);
      return this._bytes.ToArray();
    }
  }
}
