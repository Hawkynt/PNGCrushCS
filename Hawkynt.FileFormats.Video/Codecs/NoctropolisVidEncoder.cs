using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes Noctropolis VID palette, run-length intra, delta and partial-delta pictures.</summary>
/// <remarks>
/// Each picture is coded in whichever of the decoder's picture chunks is smallest: a fill/literal
/// raster (03), a skip/literal delta over the whole raster (01) or from the first changed row (04),
/// or the raw raster (00) where run-length coding would only add bytes. The palette is sent as a
/// full six-bit DAC chunk (02) before the first picture and before any picture whose colours differ.
/// Pictures are lossless over the palette; colours a VGA DAC cannot hold are refused.
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class NoctropolisVidEncoder : IVideoCodecEncoder<NoctropolisVidEncoder> {

  private const int _MAX_RUN = 127;
  private readonly MediaStreamInfo _stream;
  private readonly IndexedPictureMapper _mapper;
  private readonly int _delay;
  private byte[]? _previous;
  private byte[]? _previousPalette;
  private long _time;
  private readonly Queue<CodedPacket> _pending = new();

  private NoctropolisVidEncoder(MediaStreamInfo stream, int delay) {
    this._delay = delay;
    this._mapper = new(stream.Width, stream.Height, CodecName, sixBit: true, recycle: true);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, CodecId = "Noctropolis VID",
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 8,
      TimeBase = new Rational(1, 60), FrameRate = new Rational(60, delay),
      DeclaredFrameCount = stream.DeclaredFrameCount, Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => NoctropolisVidDecoder.CodecName;
  public static CodecTag Codec { get; } = CodecTag.FromCharacters("VID ");
  public static bool Accepts(MediaStreamInfo stream) => NoctropolisVidDecoder.Accepts(stream);

  public static NoctropolisVidEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue
        || (long)stream.Width * stream.Height > 64 * 1024 * 1024)
      throw new NotSupportedException("Noctropolis VID needs 16-bit dimensions within the decoder's 64 Mi pixel limit.");

    // The header counts frame delay in 1/60 s ticks; the original movies use four (15 fps).
    var delay = 4.0;
    if (stream.FrameRate is { IsKnown: true } rate && rate.Numerator > 0)
      delay = Math.Round(60.0 * rate.Denominator / rate.Numerator);
    if (delay is < 1 or > ushort.MaxValue)
      throw new NotSupportedException("Noctropolis VID frame rate is not representable in 1/60 s delay ticks.");
    return new(stream, (int)delay);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    foreach (var produced in this._Encode(frame))
      this._pending.Enqueue(produced);
    return this._pending.TryDequeue(out packet!);
  }

  /// <summary>Yields a palette chunk when the colours changed, then exactly one picture chunk.</summary>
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

  private IEnumerable<CodedPacket> _Encode(RawImage frame) {
    var indices = this._mapper.Map(frame);
    var palette = this._mapper.SixBitPalette();
    if (this._previousPalette == null || !palette.AsSpan().SequenceEqual(this._previousPalette)) {
      var chunk = new byte[769];
      chunk[0] = 2;
      palette.CopyTo(chunk, 1);
      this._previousPalette = palette;
      yield return new(this._stream.Index, chunk);
    }

    var picture = this._EncodePicture(indices);
    this._previous = indices;
    var timestamp = this._time;
    this._time += this._delay;
    yield return new(this._stream.Index, picture, timestamp, timestamp, this._delay, IsKeyFrame: picture[0] is 0 or 3);
  }

  private byte[] _EncodePicture(byte[] indices) {
    var best = _Intra(indices);
    if (best.Length > 3 + indices.Length) {
      best = new byte[3 + indices.Length];
      indices.CopyTo(best, 3);
    }

    if (this._previous is { } previous) {
      var first = 0;
      while (first < indices.Length && indices[first] == previous[first])
        ++first;
      var row = first / this._stream.Width;
      var delta = _Delta(indices, previous, 0, 1);
      if (delta.Length <= best.Length)
        best = delta;
      if (row > 0 && row < this._stream.Height) {
        var partial = _Delta(indices, previous, row * this._stream.Width, 4, row);
        if (partial.Length < best.Length)
          best = partial;
      }
    }

    return best;
  }

  // 03: a byte with the high bit set fills that many pixels with the following byte, otherwise that
  // many literal pixels follow. Three equal pixels are the shortest run worth a fill command.
  private static byte[] _Intra(ReadOnlySpan<byte> pixels) {
    using var output = new MemoryStream(pixels.Length / 2 + 16);
    output.WriteByte(3);
    output.WriteByte(0);
    output.WriteByte(0);
    var at = 0;
    while (at < pixels.Length) {
      var run = _Run(pixels, at);
      if (run >= 3) {
        output.WriteByte((byte)(0x80 | run));
        output.WriteByte(pixels[at]);
        at += run;
        continue;
      }

      var start = at++;
      while (at < pixels.Length && at - start < _MAX_RUN && _Run(pixels, at) < 3)
        ++at;
      output.WriteByte((byte)(at - start));
      output.Write(pixels[start..at]);
    }

    return output.ToArray();
  }

  // 01/04: a byte with the high bit set skips that many unchanged pixels, otherwise literals follow;
  // a zero byte ends the picture and leaves the rest unchanged. Unchanged gaps of up to two pixels
  // inside a changed stretch are cheaper sent again than skipped.
  private static byte[] _Delta(ReadOnlySpan<byte> pixels, ReadOnlySpan<byte> previous, int start, byte type, int row = 0) {
    using var output = new MemoryStream();
    output.WriteByte(type);
    output.WriteByte(0);
    output.WriteByte(0);
    if (type == 4) {
      output.WriteByte((byte)row);
      output.WriteByte((byte)(row >> 8));
    }

    var at = start;
    while (true) {
      var unchanged = at;
      while (unchanged < pixels.Length && pixels[unchanged] == previous[unchanged])
        ++unchanged;
      if (unchanged == pixels.Length)
        break;
      for (var skip = unchanged - at; skip > 0; skip -= Math.Min(skip, _MAX_RUN))
        output.WriteByte((byte)(0x80 | Math.Min(skip, _MAX_RUN)));
      at = unchanged;

      var end = at;
      while (end < pixels.Length && end - at < _MAX_RUN) {
        if (pixels[end] != previous[end]) {
          ++end;
          continue;
        }
        var gap = end;
        while (gap < pixels.Length && gap - end < 3 && pixels[gap] == previous[gap])
          ++gap;
        if (gap - end >= 3 || gap == pixels.Length || gap - at > _MAX_RUN)
          break;
        end = gap;
      }

      output.WriteByte((byte)(end - at));
      output.Write(pixels[at..end]);
      at = end;
    }

    output.WriteByte(0);
    return output.ToArray();
  }

  private static int _Run(ReadOnlySpan<byte> pixels, int at) {
    var count = 1;
    while (at + count < pixels.Length && count < _MAX_RUN && pixels[at + count] == pixels[at])
      ++count;
    return count;
  }
}
