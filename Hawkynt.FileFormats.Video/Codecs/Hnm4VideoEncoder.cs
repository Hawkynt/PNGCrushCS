using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Codecs.Hnm;
using FileFormat.Core;
using FileFormat.Hnm4;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes Cryo HNM4 (pair-interleaved, up to 320 wide) and HNM4A (column pairs, 640 wide) video as
/// the native chunks <see cref="Hnm4VideoDecoder"/>, FFmpeg's <c>hnm4video</c> and NihAV's
/// na_game_tool read.
/// </summary>
/// <remarks>
/// The bitstream is the one FFmpeg's LGPL-2.1-or-later <c>hnm4video.c</c> decodes (see
/// <c>Codecs/Hnm4/Specification.md</c>); FFmpeg has no HNM4 encoder, so the encoder decisions here
/// are original. The framing follows the original Lost Eden films:
/// <list type="bullet">
/// <item>one superchunk per picture, flagged 80 when it carries a palette;</item>
/// <item>a <c>PL</c> chunk before the picture whenever the palette changed — the whole palette for the
/// first picture, the changed ranges after that — with six-bit components;</item>
/// <item><c>IZ</c> for the first picture (LZ over the whole picture behind the four-byte picture
/// header) and <c>IU</c> for later ones; picture chunks are padded with zeros to a multiple of four
/// bytes, and their eighth header byte holds the low byte of the unpadded length, as in the
/// originals.</item>
/// </list>
/// An <c>IU</c> is built greedily from every operation the variant has: skips over pixels the older
/// buffer already holds (byte and word forms), literal pairs, repeated pairs (HNM4), and copies of up
/// to 31 pairs (HNM4) or 63 columns (HNM4A) from either the newest picture or the picture being
/// built, at short displacements, with the backline and pair-swap forms tried as well. Every
/// operation is checked against the exact sequential semantics of the decoder before it is chosen,
/// so the picture comes back exactly. A later picture is written as <c>IZ</c> when that is shorter.
/// FFmpeg refuses a copy that reaches the last pixel; the coders here never write one.
/// <para/>
/// Widths 256 to 320 use the pair variant and exactly 640 the column variant: FFmpeg picks the
/// column variant only at 640 and NihAV at anything over 320, so the widths in between have no
/// interpretation both readers share and are refused. Heights run from 150 to 480 and must be even;
/// those are FFmpeg's demuxer limits. The clock is the format's fixed 24 pictures a second.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Hnm4VideoEncoder : IVideoCodecEncoder<Hnm4VideoEncoder> {

  private const int _HEADER_BYTES = 8;
  private const int _LONGEST_PAIR_COPY = 31;
  private const int _LONGEST_COLUMN_COPY = 63;

  private readonly MediaStreamInfo _request;
  private readonly int _width;
  private readonly int _height;
  private readonly bool _columns;
  private readonly Queue<CodedPacket> _pending = new();
  private byte[] _palette = new byte[VgaIndexedPicture.PaletteBytes];
  private byte[]? _older;
  private byte[]? _newer;
  private long _frames;

  private Hnm4VideoEncoder(MediaStreamInfo request) {
    this._request = request;
    this._width = request.Width;
    this._height = request.Height;
    this._columns = request.Width == 640;
  }

  public static string CodecName => Hnm4VideoDecoder.CodecName;

  public static CodecTag Codec => Hnm4Container.VideoCodec;

  public static Hnm4VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Cryo HNM4 encodes video streams only.");
    if (stream.Width is not (>= 256 and <= 320 or 640))
      throw new NotSupportedException(
        $"Cryo HNM4 is written 256 to 320 pixels wide (HNM4) or exactly 640 (HNM4A); {stream.Width} has no reading FFmpeg and NihAV share.");
    if (stream.Height is < 150 or > 480 || (stream.Height & 1) != 0)
      throw new NotSupportedException($"Cryo HNM4 needs an even height from 150 to 480; {stream.Height} was requested.");
    if (stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException($"Cryo HNM4 is eight-bit indexed video, not {stream.BitsPerPixel}-bit.");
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
    var header = new byte[Hnm4Container.HeaderSize];
    "HNM4"u8.CopyTo(header);
    // Bytes 4 to 7 are 00 01 00 08 in every original film measured.
    header[5] = 1;
    header[7] = 8;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), (ushort)this._width);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (ushort)this._height);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), (uint)(this._width * this._height));
    return new() {
      Index = this._request.Index,
      Kind = MediaStreamKind.Video,
      Codec = Hnm4Container.VideoCodec,
      Handler = Hnm4Container.VideoCodec,
      CodecId = "hnm4video",
      TimeBase = new Rational(1, 24),
      FrameRate = new Rational(24, 1),
      DeclaredFrameCount = this._request.DeclaredFrameCount,
      Width = this._width,
      Height = this._height,
      BitsPerPixel = 8,
      CodecPrivateData = new[] { this._columns ? (byte)0x4a : (byte)0x40 },
      ContainerPrivateData = header,
      Language = this._request.Language,
      Name = this._request.Name,
    };
  }

  private List<CodedPacket> _Encode(RawImage frame) {
    var (indices, palette) = VgaIndexedPicture.Index(frame, this._width, this._height, this._palette, VgaExpansion.Shift, false, CodecName);
    var target = this._columns ? indices : this._ToCodedLayout(indices);

    var result = new List<CodedPacket>(2);
    byte[]? paletteChunk = null;
    if (this._older == null)
      paletteChunk = _PaletteChunk([(0, 256)], palette);
    else {
      var runs = VgaIndexedPicture.ChangedRuns(this._palette, palette, 255);
      if (runs.Count != 0)
        paletteChunk = _PaletteChunk(runs, palette);
    }

    var flags = paletteChunk == null ? (byte)0 : (byte)0x80;
    var timestamp = this._frames;
    if (paletteChunk != null)
      result.Add(new(this._request.Index, paletteChunk, timestamp, timestamp, ContainerPrivateData: new byte[] { flags, 0 }));

    byte[] picture;
    var intra = this._older == null;
    if (intra)
      picture = this._Intra(target);
    else {
      picture = this._columns ? this._Columns(target) : this._Pairs(target);
      if (picture.Length > target.Length / 4) {
        var key = this._Intra(target);
        if (key.Length < picture.Length) {
          picture = key;
          intra = true;
        }
      }
    }

    if (intra) {
      this._older = (byte[])target.Clone();
      this._newer = target;
    } else {
      this._older = this._newer;
      this._newer = target;
    }
    this._palette = palette;
    ++this._frames;
    result.Add(new(this._request.Index, picture, timestamp, timestamp, 1, IsKeyFrame: intra,
      ContainerPrivateData: new byte[] { flags, 1 }));
    return result;
  }

  private byte[] _ToCodedLayout(byte[] display) {
    var coded = new byte[display.Length];
    for (var y = 0; y < this._height; ++y)
    for (var x = 0; x < this._width; ++x)
      coded[(y & ~1) * this._width + 2 * x + (y & 1)] = display[y * this._width + x];
    return coded;
  }

  private static byte[] _PaletteChunk(List<(int Start, int Count)> runs, ReadOnlySpan<byte> palette) {
    var payload = new List<byte>();
    foreach (var (start, count) in runs) {
      payload.Add((byte)start);
      payload.Add((byte)(count & 255));
      for (var i = start * 3; i < (start + count) * 3; ++i)
        payload.Add(palette[i]);
    }
    payload.Add(0xFF);
    payload.Add(0xFF);
    var chunk = new byte[_HEADER_BYTES + payload.Count];
    _WriteChunkHeader(chunk, "PL"u8, 0);
    payload.CopyTo(chunk, _HEADER_BYTES);
    return chunk;
  }

  /// <summary>Builds a picture chunk padded to four bytes, its eighth byte the low byte of the unpadded length.</summary>
  private static byte[] _PictureChunk(ReadOnlySpan<byte> tag, ReadOnlySpan<byte> body) {
    var unpadded = _HEADER_BYTES + body.Length;
    var chunk = new byte[(unpadded + 3) & ~3];
    if (chunk.Length > Hnm4Container.MaximumChunkSize)
      throw new NotSupportedException("This picture does not fit an HNM4 chunk's 24-bit size.");
    _WriteChunkHeader(chunk, tag, (byte)unpadded);
    body.CopyTo(chunk.AsSpan(_HEADER_BYTES));
    return chunk;
  }

  private static void _WriteChunkHeader(Span<byte> chunk, ReadOnlySpan<byte> tag, byte lengthByte) {
    BinaryPrimitives.WriteUInt32LittleEndian(chunk, (uint)chunk.Length);
    tag.CopyTo(chunk[4..]);
    chunk[6] = 0;
    chunk[7] = lengthByte;
  }

  private byte[] _Intra(byte[] target) {
    var lz = CryoLzEncoder.Compress(target, CryoLzControl.Word32HighFirst, target.Length - 1);
    var body = new byte[4 + lz.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(body, (ushort)this._width);
    body[2] = (byte)this._height;
    body[3] = 0xFE;
    lz.CopyTo(body, 4);
    return _PictureChunk("IZ"u8, body);
  }

  // ---- HNM4 pair coding -------------------------------------------------------------------------

  /// <summary>A pair copy: which buffer, pair displacement, and the backline and swap forms.</summary>
  private readonly record struct PairCopy(bool FromNewer, int Pairs, bool Backline, bool Swap, bool Reverse = false);

  private byte[] _Pairs(byte[] target) {
    var work = (byte[])this._older!.Clone();
    var newer = this._newer!;
    var total = target.Length;
    var output = new List<byte>(total / 4);
    var copies = this._PairCopies();
    Span<byte> produced = stackalloc byte[2 * _LONGEST_PAIR_COPY];
    Span<byte> best = stackalloc byte[2 * _LONGEST_PAIR_COPY];

    // Where every two-pair pattern sits in the newest picture, and in the part of this one already
    // built (which equals the target there): long-range copies found through them.
    var newerIndex = new Dictionary<uint, List<int>>[8];
    var builtIndex = new Dictionary<uint, List<int>>[8];
    for (var form = 0; form < 8; ++form) {
      newerIndex[form] = [];
      builtIndex[form] = [];
    }
    for (var at = 0; at < total; at += 2)
      this._Index(newerIndex, newer, at);
    var indexed = 0;

    var position = 0;
    while (position < total) {
      for (; indexed < position; indexed += 2)
        this._Index(builtIndex, target, indexed);
      var skip = 0;
      while (position + 2 * skip < total && work[position + 2 * skip] == target[position + 2 * skip]
             && work[position + 2 * skip + 1] == target[position + 2 * skip + 1])
        ++skip;
      if (position + 2 * skip == total)
        break;

      // Options are compared by pairs covered per byte written.
      var bestPairs = 1;
      var bestCost = 3;
      var bestKind = 0; // 0 literal, 1 skip, 2 fill, 3 copy
      PairCopy bestCopy = default;

      if (skip > 0 && _Better(skip, skip > 255 ? 3 : 2, bestPairs, bestCost)) {
        (bestPairs, bestCost, bestKind) = (Math.Min(skip, 65535), skip > 255 ? 3 : 2, 1);
      }

      var value = target[position];
      var fill = 0;
      while (fill < 255 && position + 2 * fill < total && target[position + 2 * fill] == value && target[position + 2 * fill + 1] == value)
        ++fill;
      if (fill > 0 && _Better(fill, 3, bestPairs, bestCost))
        (bestPairs, bestCost, bestKind) = (fill, 3, 2);

      foreach (var copy in copies.Concat(this._Matches(target, position, newerIndex, builtIndex))) {
        var count = this._PairCopyLength(copy, position, target, work, newer, produced);
        if (count > 0 && _Better(count, 3, bestPairs, bestCost)) {
          (bestPairs, bestCost, bestKind, bestCopy) = (count, 3, 3, copy);
          produced[..(2 * count)].CopyTo(best);
        }
      }

      switch (bestKind) {
        case 1:
          if (bestPairs > 255) {
            output.Add(0x40);
            output.Add((byte)bestPairs);
            output.Add((byte)(bestPairs >> 8));
          } else {
            output.Add(0x20);
            output.Add((byte)bestPairs);
          }
          break;
        case 2:
          output.Add(0x60);
          output.Add((byte)bestPairs);
          output.Add(value);
          work.AsSpan(position, 2 * bestPairs).Fill(value);
          break;
        case 3:
          var word = ((bestCopy.Pairs + 16384) << 1) | (bestCopy.Swap ? 1 : 0);
          output.Add((byte)(bestPairs | (bestCopy.FromNewer ? 0x20 : 0) | (bestCopy.Backline ? 0x40 : 0) | (bestCopy.Reverse ? 0x80 : 0)));
          output.Add((byte)word);
          output.Add((byte)(word >> 8));
          best[..(2 * bestPairs)].CopyTo(work.AsSpan(position));
          break;
        default:
          output.Add(0x00);
          output.Add(target[position]);
          output.Add(target[position + 1]);
          work[position] = target[position];
          work[position + 1] = target[position + 1];
          break;
      }
      position += 2 * bestPairs;
    }

    output.Add(0xE0);
    _Verify(work, target, position, total);
    return _PictureChunk("IU"u8, output.ToArray());
  }

  private const int _MATCH_CANDIDATES = 16;

  /// <summary>The two pairs a copy of this form would produce first from <paramref name="offset"/>, as a key, or null where it cannot start.</summary>
  private uint? _Key(byte[] data, int offset, int form) {
    bool backline = (form & 1) != 0, swap = (form & 2) != 0, reverse = (form & 4) != 0;
    var key = 0u;
    for (var i = 0; i < 2; ++i) {
      var at = offset + (reverse ? -2 : 2) * i;
      var first = backline ? at - 2 * this._width + 1 : at;
      var second = backline ? at : at + 1;
      if (first < 0 || second < 0 || first >= data.Length || second >= data.Length)
        return null;
      var (a, b) = swap ? (data[second], data[first]) : (data[first], data[second]);
      key |= (uint)(a | (b << 8)) << (16 * i);
    }
    return key;
  }

  private void _Index(Dictionary<uint, List<int>>[] index, byte[] data, int offset) {
    for (var form = 0; form < index.Length; ++form)
      if (this._Key(data, offset, form) is { } key) {
        if (!index[form].TryGetValue(key, out var list))
          index[form][key] = list = [];
        list.Add(offset);
      }
  }

  /// <summary>Copies of every form from where the next two pairs occur, nearest first, within the 16-bit displacement.</summary>
  private IEnumerable<PairCopy> _Matches(byte[] target, int position, Dictionary<uint, List<int>>[] newer, Dictionary<uint, List<int>>[] built) {
    if (position + 4 > target.Length)
      yield break;
    var key = BinaryPrimitives.ReadUInt32LittleEndian(target.AsSpan(position));
    for (var form = 0; form < newer.Length; ++form) {
      bool backline = (form & 1) != 0, swap = (form & 2) != 0, reverse = (form & 4) != 0;
      if (newer[form].TryGetValue(key, out var list)) {
        var right = list.BinarySearch(position);
        if (right < 0)
          right = ~right;
        var left = right - 1;
        for (var taken = 0; taken < _MATCH_CANDIDATES && (left >= 0 || right < list.Count); ++taken) {
          var at = right >= list.Count || (left >= 0 && position - list[left] <= list[right] - position) ? list[left--] : list[right++];
          var pairs = (at - position) / 2;
          if (pairs is >= -16384 and <= 16383)
            yield return new(true, pairs, backline, swap, reverse);
        }
      }
      if (built[form].TryGetValue(key, out list))
        for (int i = list.Count - 1, taken = 0; i >= 0 && taken < _MATCH_CANDIDATES; --i, ++taken) {
          var pairs = (list[i] - position) / 2;
          if (pairs < -16384)
            break;
          yield return new(false, pairs, backline, swap, reverse);
        }
    }
  }

  private static void _Verify(byte[] work, byte[] target, int position, int total) {
    // Everything after the last operation already matched the older buffer, so the picture is complete.
    if (!work.AsSpan(0, Math.Min(position, total)).SequenceEqual(target.AsSpan(0, Math.Min(position, total))))
      throw new InvalidOperationException("The HNM4 interframe coder produced a picture other than the one supplied.");
  }

  private static bool _Better(int pairs, int cost, int bestPairs, int bestCost)
    => (long)pairs * bestCost > (long)bestPairs * cost || ((long)pairs * bestCost == (long)bestPairs * cost && pairs > bestPairs);

  private PairCopy[] _PairCopies() {
    var w = this._width;
    var list = new List<PairCopy>();
    foreach (var pairs in new[] { 0, -1, 1, -w, w, -w - 1, -w + 1, w - 1, w + 1, -2, 2 }) {
      list.Add(new(true, pairs, false, false));
      list.Add(new(true, pairs, false, true));
      list.Add(new(true, pairs, true, false));
    }
    foreach (var pairs in new[] { -1, -2, -w, -w - 1, -w + 1, -2 * w })
      list.Add(new(false, pairs, false, false));
    list.Add(new(false, 0, true, false));
    list.Add(new(false, -1, true, false));
    return [.. list];
  }

  /// <summary>How many pairs this copy reproduces exactly from <paramref name="position"/>, its output in <paramref name="produced"/>.</summary>
  private int _PairCopyLength(PairCopy copy, int position, byte[] target, byte[] work, byte[] newer, Span<byte> produced) {
    var total = target.Length;
    var offset = position + 2 * copy.Pairs;
    var floor = copy.Backline ? 2 * this._width - 1 : 0;
    if (offset < floor || offset > total - 2)
      return 0;
    var limit = Math.Min(_LONGEST_PAIR_COPY, (total - position) / 2);
    // Forward copies must stay inside the picture; reverse ones must not run below the floor (FFmpeg's checks).
    limit = Math.Min(limit, copy.Reverse ? (offset - floor) / 2 + 1 : (total - offset) / 2);
    if (limit <= 0)
      return 0;

    // Produce sequentially as FFmpeg does, reading the picture being built through what this copy
    // has already written, swaps applied to the whole run afterwards. Two forms read differently
    // in NihAV and are cut off where they would start: a swapped copy reading pairs it has written
    // (NihAV swaps each pair as it goes), and a backline read of the byte the same pair's first
    // write lands on (FFmpeg writes it before reading, NihAV reads both first).
    var source = copy.FromNewer ? newer : work;
    var step = copy.Reverse ? -2 : 2;
    for (var i = 0; i < limit; ++i) {
      var at = offset + step * i;
      var first = copy.Backline ? at - 2 * this._width + 1 : at;
      var second = copy.Backline ? at : at + 1;
      if (!copy.FromNewer && ((copy.Swap && Math.Max(first, second) >= position) || second == position + 2 * i)) {
        limit = i;
        break;
      }
      produced[2 * i] = _Read(source, first, copy.FromNewer, position, produced, i * 2);
      produced[2 * i + 1] = _Read(source, second, copy.FromNewer, position, produced, i * 2 + 1);
    }
    var count = 0;
    while (count < limit) {
      var a = produced[2 * count];
      var b = produced[2 * count + 1];
      if (copy.Swap)
        (a, b) = (b, a);
      if (a != target[position + 2 * count] || b != target[position + 2 * count + 1])
        break;
      ++count;
    }
    if (copy.Swap)
      for (var i = 0; i < count; ++i)
        (produced[2 * i], produced[2 * i + 1]) = (produced[2 * i + 1], produced[2 * i]);
    return count;
  }

  private static byte _Read(byte[] source, int at, bool fromNewer, int position, Span<byte> produced, int written)
    => !fromNewer && at >= position && at < position + written ? produced[at - position] : source[at];

  // ---- HNM4A column coding ----------------------------------------------------------------------

  private byte[] _Columns(byte[] target) {
    var w = this._width;
    var work = (byte[])this._older!.Clone();
    var newer = this._newer!;
    var output = new List<byte>(target.Length / 4);
    int[] newerOffsets = [0, -1, 1, -w, w, -2 * w, 2 * w, -2 * w - 1, -2 * w + 1];
    int[] workOffsets = [-1, -2, -w, -2 * w, -2 * w - 1, -2 * w + 1];
    Span<byte> produced = stackalloc byte[2 * _LONGEST_COLUMN_COPY];
    Span<byte> best = stackalloc byte[2 * _LONGEST_COLUMN_COPY];

    var position = 0;
    var pendingSkip = 0;
    var lastOperation = 0;
    for (var row = 0; row < this._height; row += 2) {
      var rowEnd = (row + 1) * w;
      while (position < rowEnd) {
        var skip = 0;
        while (position + skip < rowEnd && work[position + skip] == target[position + skip]
               && work[position + skip + w] == target[position + skip + w])
          ++skip;
        if (skip > 0) {
          pendingSkip += skip;
          position += skip;
          continue;
        }

        _FlushSkip(output, ref pendingSkip);
        var bestCount = 1;
        var bestOffset = 0;
        var bestNewer = false;
        foreach (var fromNewer in new[] { true, false })
        foreach (var displacement in fromNewer ? newerOffsets : workOffsets) {
          var count = this._ColumnCopyLength(fromNewer, displacement, position, rowEnd, target, work, newer, produced);
          if (count > bestCount) {
            (bestCount, bestOffset, bestNewer) = (count, displacement, fromNewer);
            produced[..(2 * count)].CopyTo(best);
          }
        }

        if (bestCount > 1) {
          var word = bestOffset < 0 ? bestOffset + 65536 : bestOffset;
          output.Add((byte)(bestCount | (bestNewer ? 0x40 : 0) | (bestOffset < 0 ? 0x80 : 0)));
          output.Add((byte)word);
          output.Add((byte)(word >> 8));
          for (var i = 0; i < bestCount; ++i) {
            work[position + i] = best[2 * i];
            work[position + i + w] = best[2 * i + 1];
          }
          position += bestCount;
        } else {
          output.Add(0x40);
          output.Add(target[position]);
          output.Add(target[position + w]);
          work[position] = target[position];
          work[position + w] = target[position + w];
          ++position;
        }
        lastOperation = output.Count;
      }
      // Step over the second row of the pair: as part of a pending skip, or as one advance.
      if (row + 2 < this._height) {
        if (pendingSkip > 0 && pendingSkip + w <= 255)
          pendingSkip += w;
        else {
          _FlushSkip(output, ref pendingSkip);
          output.Add(0x80);
        }
        position += w;
      }
    }

    // Skips and advances after the last operation change nothing.
    output.RemoveRange(lastOperation, output.Count - lastOperation);
    output.Add(0xC0);
    if (!work.AsSpan().SequenceEqual(target))
      throw new InvalidOperationException("The HNM4A interframe coder produced a picture other than the one supplied.");
    return _PictureChunk("IU"u8, output.ToArray());
  }

  private static void _FlushSkip(List<byte> output, ref int pending) {
    while (pending > 0) {
      var step = Math.Min(255, pending);
      output.Add(0x00);
      output.Add((byte)step);
      pending -= step;
    }
  }

  private int _ColumnCopyLength(bool fromNewer, int displacement, int position, int rowEnd, byte[] target, byte[] work, byte[] newer, Span<byte> produced) {
    var w = this._width;
    var total = target.Length;
    var offset = position + displacement;
    if (offset < 0)
      return 0;
    // FFmpeg refuses a copy whose second row reaches the last pixel, at the source or the destination.
    var limit = Math.Min(_LONGEST_COLUMN_COPY, rowEnd - position);
    limit = Math.Min(limit, total - 1 - w - position);
    limit = Math.Min(limit, total - 1 - w - offset);
    if (limit <= 0)
      return 0;

    var count = 0;
    for (; count < limit; ++count) {
      byte top, bottom;
      if (fromNewer) {
        top = newer[offset + count];
        bottom = newer[offset + count + w];
      } else {
        // Sequential, as the decoder runs it: the top pixel is written before the bottom one is read.
        top = _ReadColumn(work, offset + count, position, produced, count, count, w);
        produced[2 * count] = top;
        bottom = _ReadColumn(work, offset + count + w, position, produced, count + 1, count, w);
      }
      if (top != target[position + count] || bottom != target[position + count + w])
        break;
      produced[2 * count] = top;
      produced[2 * count + 1] = bottom;
    }
    return count;
  }

  /// <summary>Reads the picture being built through the top and bottom pixels this copy has written so far.</summary>
  private static byte _ReadColumn(byte[] work, int at, int position, Span<byte> produced, int topWritten, int bottomWritten, int w) {
    var column = at - position;
    if (column >= 0 && column < topWritten)
      return produced[2 * column];
    if (column - w >= 0 && column - w < bottomWritten)
      return produced[2 * (column - w) + 1];
    return work[at];
  }
}
