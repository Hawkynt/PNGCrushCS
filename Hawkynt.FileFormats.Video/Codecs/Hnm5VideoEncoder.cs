using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Ubb2;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes Cryo HNM5, the indexed band-and-column picture coding of UBB2 films, as the <c>PL</c> and
/// <c>IV</c> packets <see cref="Hnm5VideoDecoder"/> and NihAV's na_game_tool read.
/// </summary>
/// <remarks>
/// The coding is the one in <c>ubb2-format.md</c> (MultimediaWiki UBB, tables copied there). A
/// picture is cut into horizontal bands of four rows (two or three for the remainder) and each band
/// is coded column run by column run with the cheapest operation that reproduces it exactly:
/// <list type="bullet">
/// <item>a copy of up to 256 columns from the same place in the previous picture (<c>20 n</c>);</item>
/// <item>a fill of up to 256 columns with one index (<c>E0 00 n c</c>);</item>
/// <item>a block copy of a width from the band height's width table, with a one-byte motion vector
/// into the previous picture (band modes 5 to 7, vectors -8..7 in both directions) or into the
/// picture being built (band modes 33 and 41, vectors -16..15 across and -8..-1 up, with the mirror,
/// flip and transpose forms tried as well);</item>
/// <item>literal columns, one (<c>60</c>) or up to 257 (<c>A0 n</c>), column by column.</item>
/// </list>
/// Each band is coded once per applicable band mode and the shortest is kept; a four-row band is
/// also tried as two two-row bands, which reach the picture-building modes. Every operation is
/// checked against the decoder's exact semantics before it is chosen, so any picture comes back
/// exactly. The two alternating buffers of the format are tracked: the buffer a picture is written
/// into holds the picture before the previous one, and both start black, as in the reference player.
/// <para/>
/// The palette is six bits a component, widened by multiplication by four as the decoder (and
/// ScummVM) do; see <see cref="VgaIndexedPicture"/>. The first picture's group starts with the whole
/// palette, later groups with the changed ranges. Pictures are 1 to 640 pixels wide and 2 to 480
/// high — NihAV's limits; a band is at least two rows. UBB2 has no frame-rate field: silent films
/// play at 12.5 pictures a second (80 ms), which the stream description states.
/// </remarks>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class Hnm5VideoEncoder : IVideoCodecEncoder<Hnm5VideoEncoder> {

  private static ReadOnlySpan<byte> _Wide2 => [18, 20, 22, 24, 26, 28, 30, 32, 34, 36, 38, 40, 44, 48, 52, 56];
  private static ReadOnlySpan<byte> _Wide3 => [17, 18, 19, 20, 22, 24, 26, 28, 30, 32, 34, 36, 38, 40, 42, 44];
  private static ReadOnlySpan<byte> _Wide4 => [17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 28, 30, 32, 34, 36, 38];

  private readonly MediaStreamInfo _request;
  private readonly int _width;
  private readonly int _height;
  private readonly Queue<CodedPacket> _pending = new();
  private byte[] _palette = new byte[VgaIndexedPicture.PaletteBytes];
  private byte[] _reference;
  private byte[] _work;
  private bool _started;
  private long _frames;

  private Hnm5VideoEncoder(MediaStreamInfo request) {
    this._request = request;
    this._width = request.Width;
    this._height = request.Height;
    this._reference = new byte[request.Width * request.Height];
    this._work = new byte[request.Width * request.Height];
  }

  public static string CodecName => Hnm5VideoDecoder.CodecName;

  public static CodecTag Codec => Ubb2Container.VideoCodec;

  public static Hnm5VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Cryo HNM5 encodes video streams only.");
    if (stream.Width is < 1 or > 640 || stream.Height is < 2 or > 480)
      throw new NotSupportedException($"Cryo HNM5 is written 1 to 640 pixels wide and 2 to 480 high; {stream.Width}x{stream.Height} was requested.");
    if (stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException($"Cryo HNM5 is eight-bit indexed video, not {stream.BitsPerPixel}-bit.");
    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    foreach (var produced in this._Encode(frame))
      this._pending.Enqueue(produced);
    return this._pending.TryDequeue(out packet);
  }

  public IEnumerable<CodedPacket> EncodePackets(RawImage frame, long? presentationTimestamp) {
    foreach (var pending in this.Flush())
      yield return pending;
    foreach (var produced in this._Encode(frame))
      yield return produced;
  }

  public IEnumerable<CodedPacket> Flush() {
    while (this._pending.TryDequeue(out var packet))
      yield return packet;
  }

  public MediaStreamInfo DescribeStream() {
    var header = new byte[Ubb2Container.HeaderSize];
    "UBB2"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), (ushort)this._width);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (ushort)this._height);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), (uint)(this._width * this._height));
    return new() {
      Index = this._request.Index,
      Kind = MediaStreamKind.Video,
      Codec = Ubb2Container.VideoCodec,
      Handler = Ubb2Container.VideoCodec,
      TimeBase = new Rational(2, 25),
      FrameRate = new Rational(25, 2),
      DeclaredFrameCount = this._request.DeclaredFrameCount,
      Width = this._width,
      Height = this._height,
      BitsPerPixel = 8,
      ContainerPrivateData = header,
      Language = this._request.Language,
      Name = this._request.Name,
    };
  }

  private List<CodedPacket> _Encode(RawImage frame) {
    var (indices, palette) = VgaIndexedPicture.Index(frame, this._width, this._height, this._palette, VgaExpansion.Shift, false, CodecName);
    var result = new List<CodedPacket>(2);
    var timestamp = this._frames;

    var runs = this._started
      ? VgaIndexedPicture.ChangedRuns(this._palette, palette, 255)
      : [(0, 256)];
    if (runs.Count != 0)
      result.Add(new(this._request.Index, _PalettePayload(runs, palette), timestamp, timestamp,
        ContainerPrivateData: _Descriptor("PL"u8)));

    var picture = this._Picture(indices);
    (this._reference, this._work) = (this._work, this._reference);
    this._palette = palette;
    this._started = true;
    ++this._frames;
    result.Add(new(this._request.Index, picture, timestamp, timestamp, ContainerPrivateData: _Descriptor("IV"u8)));
    return result;
  }

  private static byte[] _Descriptor(ReadOnlySpan<byte> tag) => [0, tag[0], tag[1], 0, 0];

  private static byte[] _PalettePayload(List<(int Start, int Count)> runs, ReadOnlySpan<byte> palette) {
    var payload = new List<byte>();
    foreach (var (start, count) in runs) {
      payload.Add((byte)start);
      payload.Add((byte)(count & 255));
      for (var i = start * 3; i < (start + count) * 3; ++i)
        payload.Add(palette[i]);
    }
    payload.Add(0xFF);
    payload.Add(0xFF);
    return [.. payload];
  }

  /// <summary>Codes one picture into the work buffer (which then holds it) and returns the IV payload.</summary>
  private byte[] _Picture(byte[] target) {
    var output = new List<byte>(target.Length / 2);
    var y = 0;
    foreach (var height in this._BandHeights()) {
      var best = this._BestBand(target, y, height);
      if (height == 4) {
        var upper = this._BestBand(target, y, 2, this._work);
        var lower = this._BestBand(target, y + 2, 2, upper.Work);
        if (upper.Code.Length + lower.Code.Length < best.Code.Length)
          best = ([.. upper.Code, .. lower.Code], lower.Work);
      }
      output.AddRange(best.Code);
      this._work = best.Work;
      y += height;
    }
    output.Add(0xE0);
    output.Add(0x01);
    if (!this._work.AsSpan().SequenceEqual(target))
      throw new InvalidOperationException("The HNM5 coder produced a picture other than the one supplied.");
    return [.. output];
  }

  private IEnumerable<int> _BandHeights() {
    var fours = this._height / 4;
    switch (this._height % 4) {
      case 1:
        for (var i = 0; i < fours - 1; ++i)
          yield return 4;
        yield return 3;
        yield return 2;
        break;
      default:
        for (var i = 0; i < fours; ++i)
          yield return 4;
        if (this._height % 4 != 0)
          yield return this._height % 4;
        break;
    }
  }

  /// <summary>The shortest coding of one band over every band mode tried, with the work buffer it leaves.</summary>
  private (byte[] Code, byte[] Work) _BestBand(byte[] target, int y, int height, byte[]? work = null) {
    work ??= this._work;
    (byte[] Code, byte[] Work)? best = null;
    // Previous-picture modes with one-byte vectors: 5, 6, 7 for heights 2, 3, 4.
    var modes = new List<int> { 3 + height };
    // Picture-building modes with five-by-three-bit vectors: 33 and 41 for heights 2 and 3.
    if (height <= 3)
      modes.Add(height == 2 ? 33 : 41);
    foreach (var mode in modes) {
      var scratch = (byte[])work.Clone();
      var code = this._Band(target, scratch, y, height, mode);
      if (best == null || code.Length < best.Value.Code.Length)
        best = (code, scratch);
    }
    return best!.Value;
  }

  /// <summary>A copy candidate: displacement, the packed vector byte, and the transform bits.</summary>
  private readonly record struct Motion(int Displacement, byte Vector, int Transform);

  private byte[] _Band(byte[] target, byte[] work, int y, int height, int mode) {
    var w = this._width;
    var output = new List<byte> { 0xE0, (byte)mode };
    var fromReference = mode < 32;
    var candidates = this._Motions(fromReference);
    var origin = y * w;
    var literal = new List<int>();

    for (var x = 0; x < w;) {
      var bestColumns = 0;
      var bestCost = 0;
      var bestKind = 0;
      var bestMotion = default(Motion);

      // Same place in the previous picture.
      var same = 0;
      while (x + same < w && same < 256 && _ColumnEquals(target, this._reference, origin + x + same, height, w))
        ++same;
      if (same > 0)
        (bestColumns, bestCost, bestKind) = (same, 2, 1);

      // One index over the whole column run.
      var value = target[origin + x];
      var fill = 0;
      while (x + fill < w && fill < 256 && _ColumnIs(target, origin + x + fill, height, w, value))
        ++fill;
      if (fill > 0 && _Better(fill, 4, bestColumns, bestCost))
        (bestColumns, bestCost, bestKind) = (fill, 4, 2);

      foreach (var motion in candidates) {
        var columns = this._MotionColumns(target, work, fromReference ? this._reference : work, origin, x, height, motion);
        if (columns > 0 && _Better(columns, 2, bestColumns, bestCost))
          (bestColumns, bestCost, bestKind, bestMotion) = (columns, 2, 3, motion);
      }

      // A literal column costs its height; anything that does not beat that stays literal.
      if (bestKind == 0 || bestCost >= bestColumns * height) {
        literal.Add(x);
        for (var row = 0; row < height; ++row)
          work[origin + row * w + x] = target[origin + row * w + x];
        ++x;
        continue;
      }

      _FlushLiterals(output, literal, target, origin, height, w);
      var at = origin + x;
      switch (bestKind) {
        case 1:
          output.Add(0x20);
          output.Add((byte)(bestColumns - 1));
          for (var row = 0; row < height; ++row)
            this._reference.AsSpan(at + row * w, bestColumns).CopyTo(work.AsSpan(at + row * w));
          break;
        case 2:
          output.Add(0xE0);
          output.Add(0x00);
          output.Add((byte)(bestColumns - 1));
          output.Add(value);
          for (var row = 0; row < height; ++row)
            work.AsSpan(at + row * w, bestColumns).Fill(value);
          break;
        default:
          output.Add((byte)((bestMotion.Transform << 5) | _WidthIndex(height, bestColumns)));
          output.Add(bestMotion.Vector);
          _ApplyMotion(work, fromReference ? this._reference : work, at, height, bestColumns, bestMotion, w);
          break;
      }
      x += bestColumns;
    }
    _FlushLiterals(output, literal, target, origin, height, w);
    return [.. output];
  }

  private static bool _Better(int columns, int cost, int bestColumns, int bestCost)
    => bestColumns == 0 || (long)columns * bestCost > (long)bestColumns * cost
      || ((long)columns * bestCost == (long)bestColumns * cost && columns > bestColumns);

  private static bool _ColumnEquals(byte[] a, byte[] b, int at, int height, int w) {
    for (var row = 0; row < height; ++row)
      if (a[at + row * w] != b[at + row * w])
        return false;
    return true;
  }

  private static bool _ColumnIs(byte[] a, int at, int height, int w, byte value) {
    for (var row = 0; row < height; ++row)
      if (a[at + row * w] != value)
        return false;
    return true;
  }

  private static void _FlushLiterals(List<byte> output, List<int> literal, byte[] target, int origin, int height, int w) {
    var at = 0;
    while (at < literal.Count) {
      // Literal columns are contiguous between two coded operations.
      var count = Math.Min(257, literal.Count - at);
      if (count == 1)
        output.Add(0x60);
      else {
        output.Add(0xA0);
        output.Add((byte)(count - 2));
      }
      for (var c = 0; c < count; ++c)
      for (var row = 0; row < height; ++row)
        output.Add(target[origin + row * w + literal[at + c]]);
      at += count;
    }
    literal.Clear();
  }

  private static int _ColumnWidth(int height, int index)
    => index < 16 ? index + 1 : (height switch { 2 => _Wide2, 3 => _Wide3, _ => _Wide4 })[index - 16];

  /// <summary>The table index for exactly <paramref name="columns"/>; transformed copies of one column collide with the special operations.</summary>
  private static int _WidthIndex(int height, int columns) {
    for (var index = 31; index >= 0; --index)
      if (_ColumnWidth(height, index) == columns)
        return index;
    throw new InvalidOperationException($"No HNM5 width-table entry is {columns} wide.");
  }

  private Motion[] _Motions(bool fromReference) {
    var w = this._width;
    var list = new List<Motion>();
    if (fromReference) {
      // Modes 5..7: four bits each, biased by -8.
      for (var vector = 0; vector < 256; ++vector) {
        var dx = (vector & 15) - 8;
        var dy = (vector >> 4) - 8;
        if (dx == 0 && dy == 0)
          continue; // the same-place copy covers it more cheaply
        list.Add(new(dy * w + dx, (byte)vector, 0));
      }
      return [.. list];
    }
    // Modes 33 and 41: five bits across biased by -16, three bits up biased by -8.
    for (var transform = 0; transform < 8; ++transform)
    for (var vector = 0; vector < 256; ++vector) {
      var dx = (vector & 31) - 16;
      var dy = (vector >> 5) - 8;
      list.Add(new(dy * w + dx, (byte)vector, transform));
    }
    return [.. list];
  }

  /// <summary>How many columns, as a width the table holds, this copy reproduces exactly from <paramref name="x"/>.</summary>
  private int _MotionColumns(byte[] target, byte[] work, byte[] source, int origin, int x, int height, Motion motion) {
    var w = this._width;
    var available = Math.Min(w - x, height switch { 2 => 56, 3 => 44, _ => 38 });
    var (dx, dy) = _Steps(motion.Transform, w);
    var at = origin + x;
    var start = (long)at + motion.Displacement;

    // Reading the source as it stands is exact for the previous picture; for the picture being built
    // it is an estimate, settled below by running the copy exactly as the decoder would.
    var matched = 0;
    for (; matched < available; ++matched) {
      var ok = true;
      for (var row = 0; row < height; ++row) {
        var index = start + row * dy + matched * dx;
        if (index < 0 || index >= source.Length || source[index] != target[at + row * w + matched]) {
          ok = false;
          break;
        }
      }
      if (!ok)
        break;
    }

    var sameBuffer = ReferenceEquals(work, source);
    for (var columns = matched; columns > 0; --columns) {
      if (!_HasWidth(height, columns, motion.Transform))
        continue;
      if (!sameBuffer || _CopiesExactly(target, work, at, height, columns, start, dx, dy, w))
        return columns;
    }
    return 0;
  }

  private static (int Dx, int Dy) _Steps(int transform, int w) {
    var transpose = (transform & 4) != 0;
    return (((transform & 1) != 0 ? -1 : 1) * (transpose ? w : 1), ((transform & 2) != 0 ? -1 : 1) * (transpose ? 1 : w));
  }

  /// <summary>Runs a copy within the picture being built in the decoder's order — rows, then columns — on an overlay.</summary>
  private static bool _CopiesExactly(byte[] target, byte[] work, int at, int height, int columns, long start, int dx, int dy, int w) {
    Span<byte> written = stackalloc byte[4 * 56];
    for (var row = 0; row < height; ++row)
    for (var col = 0; col < columns; ++col) {
      var index = start + row * dy + col * dx;
      if (index < 0 || index >= work.Length)
        return false;
      var relative = (int)index - at;
      var r = relative >= 0 ? relative / w : -((-relative + w - 1) / w);
      var c = relative - r * w;
      var value = r >= 0 && r < height && c >= 0 && c < columns && (r < row || (r == row && c < col))
        ? written[r * columns + c]
        : work[index];
      if (value != target[at + row * w + col])
        return false;
      written[row * columns + col] = value;
    }
    return true;
  }

  private static bool _HasWidth(int height, int columns, int transform) {
    for (var index = 0; index < 32; ++index)
      if (_ColumnWidth(height, index) == columns)
        return index != 0 || (transform & 1) == 0;
    return false;
  }

  private static void _ApplyMotion(byte[] work, byte[] source, int at, int height, int columns, Motion motion, int w) {
    var (dx, dy) = _Steps(motion.Transform, w);
    var start = at + motion.Displacement;
    for (var row = 0; row < height; ++row)
    for (var col = 0; col < columns; ++col)
      work[at + row * w + col] = source[start + row * dy + col * dx];
  }
}
