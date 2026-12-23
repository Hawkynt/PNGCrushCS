using System;
using System.IO;
using FileFormat.Core;
using FileFormat.J2v;

namespace FileFormat.Codecs;

/// <summary>Encodes pictures as Jazz Jackrabbit 2 CineFeed frames: literal and previous-raster runs over one palette.</summary>
/// <remarks>
/// The first picture is a key frame in the layout of the original cutscenes: the palette, then every
/// row as one literal run. Later pictures send the palette only when it changed and code each row
/// as literal runs, runs copied from anywhere in reach of the previous raster (found through a hash
/// of four-index groups) and an early row end wherever the rest of the row is unchanged. Palette
/// slots are kept stable between pictures so unchanged colours keep their indices and stay
/// copyable. Indexed input keeps its indices and palette exactly; other input is exact up to 256
/// colours and median-cut beyond. Packets carry the four logical fragments the
/// <see cref="J2vWriter"/> compresses into the four interleaved zlib streams.
/// </remarks>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class J2vVideoEncoder : IVideoCodecEncoder<J2vVideoEncoder> {

  private const int _HASH_BITS = 16;
  private const int _MAX_CHAIN = 64;
  private const int _MIN_MOVED_COPY = 6;
  private const int _MIN_STILL_COPY = 4;
  private const int _MAX_RUN = ushort.MaxValue;
  private const int _SHORT_LITERAL = 127;
  private const int _SHORT_COPY_MIN = 24;
  private const int _SHORT_COPY_MAX = 149;
  private const int _SHORT_COPY_BIAS = 106;

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;
  private readonly StablePaletteIndexer _indexer;
  private readonly int[] _head = new int[1 << _HASH_BITS];
  private readonly int[] _chain;
  private byte[]? _previous;
  private long _frame;

  private J2vVideoEncoder(MediaStreamInfo stream, ushort delay) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._indexer = new(stream.Width, stream.Height, CodecName);
    this._chain = new int[stream.Width * stream.Height];
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec, CodecId = "jazz2",
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 8,
      TimeBase = new(delay, 1000), FrameRate = new(1000, delay),
      DeclaredFrameCount = stream.DeclaredFrameCount,
    };
  }

  public static string CodecName => J2vVideoDecoder.CodecName;
  public static CodecTag Codec => J2vFrame.Tag;
  public static bool Accepts(MediaStreamInfo stream) => J2vVideoDecoder.Accepts(stream);

  /// <summary>Builds an encoder; the frame delay is the stream's frame duration rounded to whole milliseconds.</summary>
  public static J2vVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("Not a jazz2 video stream.");
    J2vFrame.ValidateGeometry(stream.Width, stream.Height);
    if (stream.Width > ushort.MaxValue)
      throw new NotSupportedException("J2V previous-raster offsets address at most 65535 pixels per row.");
    return new(stream, _Delay(stream));
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var (indices, palette, changed) = this._indexer.Index(frame);
    var previous = this._previous;
    var key = previous == null;
    using var ops = new MemoryStream();
    using var xs = new MemoryStream();
    using var ys = new MemoryStream();
    using var colours = new MemoryStream();

    ops.WriteByte((byte)(key || changed ? 1 : 0));
    if (key || changed)
      for (var i = 0; i < 256; ++i) {
        colours.Write(palette, i * 3, 3);
        colours.WriteByte(0);
      }

    if (!key)
      this._Hash(previous!);

    // The demuxer calls a frame a key frame when it carries a palette and literals for every pixel.
    var independent = key || changed;

    for (var y = 0; y < this._height; ++y) {
      var row = y * this._width;
      var literal = 0;
      var x = 0;
      while (x < this._width) {
        // A row may end early: the decoder keeps the previous indices of an unwritten tail.
        if (!key && indices.AsSpan(row + x, this._width - x).SequenceEqual(previous.AsSpan(row + x, this._width - x))) {
          independent = false;
          break;
        }
        var (length, source) = key ? (0, 0) : this._FindCopy(indices, previous!, y, x);
        if (length == 0) {
          ++literal;
          ++x;
          continue;
        }
        _Literal(ops, colours, indices.AsSpan(row + x - literal, literal));
        literal = 0;
        independent = false;
        _Copy(ops, xs, ys, y, this._width, source, length);
        x += length;
      }
      _Literal(ops, colours, indices.AsSpan(row + x - literal, literal));
      ops.WriteByte(0x80);
    }

    this._previous = indices;
    byte[][] parts = [ops.ToArray(), xs.ToArray(), ys.ToArray(), colours.ToArray()];
    var data = new byte[parts[0].Length + parts[1].Length + parts[2].Length + parts[3].Length];
    var offsets = new int[4];
    var at = 0;
    for (var i = 0; i < 4; ++i) {
      offsets[i] = at;
      parts[i].CopyTo(data, at);
      at += parts[i].Length;
    }
    // CineFeed has no timestamps: frames are numbered consecutively from zero and the time base
    // carries the delay, so the packet is stamped with its ordinal whatever the caller passed.
    packet = new(this._stream.Index, data, this._frame, this._frame, 1, independent, offsets);
    ++this._frame;
    return true;
  }

  private static ushort _Delay(MediaStreamInfo stream) {
    var duration = stream.TimeBase.IsKnown && stream.TimeBase.Numerator > 0 && stream.TimeBase.Denominator > 0
      ? stream.TimeBase
      : stream.FrameRate.IsKnown && stream.FrameRate.Numerator > 0 && stream.FrameRate.Denominator > 0
        ? new Rational(stream.FrameRate.Denominator, stream.FrameRate.Numerator)
        : new Rational(1, 15);
    var milliseconds = Math.Round(1000.0 * duration.Numerator / duration.Denominator);
    if (milliseconds is < 1 or > ushort.MaxValue)
      throw new NotSupportedException("J2V frame delay must fit a positive 16-bit millisecond value.");
    return (ushort)milliseconds;
  }

  private static int _HashAt(byte[] data, int at)
    => (int)((uint)(data[at] | data[at + 1] << 8 | data[at + 2] << 16 | data[at + 3] << 24) * 2654435761u >> (32 - _HASH_BITS));

  private void _Hash(byte[] previous) {
    Array.Fill(this._head, -1);
    for (var at = 0; at + 4 <= previous.Length; ++at) {
      var hash = _HashAt(previous, at);
      this._chain[at] = this._head[hash];
      this._head[hash] = at;
    }
  }

  // The longest affordable copy for the pixel at (x, y): the same position first, then any
  // position the hash suggests whose row lies within the signed byte's reach.
  private (int Length, int Source) _FindCopy(byte[] indices, byte[] previous, int y, int x) {
    var at = y * this._width + x;
    var limit = this._width - x;
    var still = _MatchLength(indices, at, previous, at, limit);
    var best = still >= _MIN_STILL_COPY ? still : 0;
    var source = at;
    if (best >= limit || at + 4 > indices.Length)
      return (best, source);

    var low = Math.Max(0L, (long)(y - 127) * this._width);
    var high = (long)(y + 128) * this._width + ushort.MaxValue;
    var steps = 0;
    for (var candidate = this._head[_HashAt(indices, at)]; candidate >= 0 && steps < _MAX_CHAIN; candidate = this._chain[candidate], ++steps) {
      if (candidate < low || candidate > high || candidate == at)
        continue;
      var length = _MatchLength(indices, at, previous, candidate, limit);
      if (length >= _MIN_MOVED_COPY && length > best) {
        best = length;
        source = candidate;
        if (best >= limit)
          break;
      }
    }
    return (best, source);
  }

  private static int _MatchLength(byte[] target, int at, byte[] reference, int from, int limit) {
    limit = Math.Min(Math.Min(limit, reference.Length - from), _MAX_RUN);
    var span = target.AsSpan(at, limit);
    var common = span.CommonPrefixLength(reference.AsSpan(from, limit));
    return common;
  }

  private static void _Literal(MemoryStream ops, MemoryStream colours, ReadOnlySpan<byte> run) {
    while (!run.IsEmpty) {
      var count = Math.Min(run.Length, _MAX_RUN);
      if (count <= _SHORT_LITERAL)
        ops.WriteByte((byte)count);
      else {
        ops.WriteByte(0);
        _Word(ops, count);
      }
      colours.Write(run[..count]);
      run = run[count..];
    }
  }

  private static void _Copy(MemoryStream ops, MemoryStream xs, MemoryStream ys, int y, int width, int source, int count) {
    var row = Math.Clamp(source / width - y, -127, 128);
    var offset = source - (long)(y + row) * width;
    if (offset is < 0 or > ushort.MaxValue)
      throw new InvalidOperationException("J2V copy source lies outside the reach of its row and offset fields.");
    if (count is >= _SHORT_COPY_MIN and <= _SHORT_COPY_MAX)
      ops.WriteByte((byte)(count + _SHORT_COPY_BIAS));
    else {
      ops.WriteByte(129);
      _Word(ops, count);
    }
    _Word(xs, (int)offset);
    ys.WriteByte((byte)(row + 127));
  }

  private static void _Word(MemoryStream stream, int value) {
    stream.WriteByte((byte)value);
    stream.WriteByte((byte)(value >> 8));
  }
}
