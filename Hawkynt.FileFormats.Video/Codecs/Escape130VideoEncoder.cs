using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Escape130;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes Eidos Escape 130 (<c>130</c>) video carried by ARMovie/RPL files: persistent 2x2 blocks in
/// full-range Y'Pb'Pr' coded with tiered skip runs, single-colour blocks, four-brightness patterns,
/// and reuse codes.
/// </summary>
/// <remarks>
/// Packet framing and block syntax match <see cref="Escape130VideoDecoder"/>, the Eidos Escape 130
/// technical specification, and FFmpeg's LGPL-2.1-or-later <c>libavcodec/escape130.c</c>. Lossy by
/// construction because luma is quantised to 6-bit Y' and chroma to 5-bit nonlinear Pb'/Pr'.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Escape130VideoEncoder : IVideoCodecEncoder<Escape130VideoEncoder> {

  private static readonly CodecTag _Tag = new(130);
  private const int _FrameHeaderLength = 16;
  private const ushort _FrameMagic = 0x0130;
  private const int _MaxSingleSkip = 32767 + 263 - 1; // 15-bit max skip value

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;
  private readonly int _blocksWide;
  private readonly int _blocksHigh;
  private readonly Escape130Block[] _grid;
  private bool _hasPrevious;

  private Escape130VideoEncoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._blocksWide = stream.Width / 2;
    this._blocksHigh = stream.Height / 2;
    this._grid = new Escape130Block[this._blocksWide * this._blocksHigh];
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate.IsKnown ? stream.FrameRate : new Rational(15, 1),
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = 16,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => Escape130VideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;

  public static Escape130VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Escape 130 can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new NotSupportedException($"Escape 130 requires positive dimensions; received {stream.Width}x{stream.Height}.");
    if ((stream.Width & 1) != 0 || (stream.Height & 1) != 0)
      throw new NotSupportedException($"Escape 130 codes whole 2x2 blocks; {stream.Width}x{stream.Height} is not even.");
    if ((long)stream.Width * stream.Height * 3 > int.MaxValue)
      throw new NotSupportedException($"Escape 130 dimensions {stream.Width}x{stream.Height} exceed managed buffer limits.");

    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException($"Escape 130 geometry is {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data.");

    var rgb = frame.ToRgb24();
    var isKeyFrame = !this._hasPrevious;
    var writer = new _BitWriter();
    var total = this._grid.Length;
    var pendingSkip = 0;
    var frameStartDefault = default(Escape130Block);

    for (var index = 0; index < total; ++index) {
      var bx = (index % this._blocksWide) * 2;
      var by = (index / this._blocksWide) * 2;
      var target = _QuantizeBlock(rgb, this._width, bx, by);

      if (!isKeyFrame && _BlocksEqual(in target, in this._grid[index])) {
        ++pendingSkip;
        continue;
      }

      // Emit skip run before coding this block (chunked if exceeding 15-bit skip tier).
      while (pendingSkip > _MaxSingleSkip) {
        _WriteSkip(ref writer, _MaxSingleSkip);
        // Re-emit the skipped boundary block unchanged to keep index aligned.
        var boundaryIndex = index - pendingSkip + _MaxSingleSkip;
        ref var boundaryPrev = ref boundaryIndex > 0 ? ref this._grid[boundaryIndex - 1] : ref frameStartDefault;
        _WriteBlock(ref writer, in boundaryPrev, in this._grid[boundaryIndex]);
        pendingSkip -= _MaxSingleSkip + 1;
      }

      _WriteSkip(ref writer, pendingSkip);
      pendingSkip = 0;

      ref var prev = ref index > 0 ? ref this._grid[index - 1] : ref frameStartDefault;
      _WriteBlock(ref writer, in prev, in target);
      this._grid[index] = target;
    }

    if (pendingSkip > 0)
      _WriteSkip(ref writer, pendingSkip);

    var payload = writer.ToArray();
    var totalLength = checked(_FrameHeaderLength + payload.Length);
    var bytes = new byte[totalLength];
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0, 2), _FrameMagic);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), checked((uint)totalLength));
    payload.CopyTo(bytes, _FrameHeaderLength);

    this._hasPrevious = true;
    packet = new(
      StreamIndex: this._stream.Index,
      Data: bytes,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      IsKeyFrame: isKeyFrame);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  private static Escape130Block _QuantizeBlock(byte[] rgb, int width, int x, int y) {
    Span<int> y6 = stackalloc int[4];
    var uSum = 0.0;
    var vSum = 0.0;

    for (var dy = 0; dy < 2; ++dy)
      for (var dx = 0; dx < 2; ++dx) {
        var o = ((y + dy) * width + (x + dx)) * 3;
        var r = rgb[o];
        var g = rgb[o + 1];
        var b = rgb[o + 2];

        var luma = 0.299 * r + 0.587 * g + 0.114 * b;
        y6[dy * 2 + dx] = Math.Clamp((int)Math.Round(luma / 4.0), 0, 63);
        uSum += (-0.168736 * r - 0.331264 * g + 0.5 * b) / 256.0;
        vSum += (0.5 * r - 0.418688 * g - 0.081312 * b) / 256.0;
      }

    var pb = _NearestChromaIndex(uSum * 0.25);
    var pr = _NearestChromaIndex(vSum * 0.25);
    var meanY = Math.Clamp((y6[0] + y6[1] + y6[2] + y6[3] + 2) >> 2, 0, 63);

    var flatErr = 0;
    for (var i = 0; i < 4; ++i) {
      var d = y6[i] - meanY;
      flatErr += d * d;
    }

    if (flatErr <= 4)
      return new() { Y = meanY, Pb = pb, Pr = pr, IsFourBrightness = false };

    // Try four-brightness patterns (base Y is even: 5-bit field * 2).
    var baseY = Math.Clamp((meanY + 1) & ~1, 0, 62);
    var bestErr = flatErr;
    var bestSign = 0;
    var bestDiff = 0;
    var signs = Escape130Tables.BrightnessSign;
    var strengths = Escape130Tables.BrightnessStrength;

    for (var diff = 0; diff < 4; ++diff) {
      var s = strengths[diff];
      for (var sign = 1; sign <= 0x35; ++sign) {
        var (lt, rt, lb, rb) = signs[sign];
        if (lt == 0 && rt == 0 && lb == 0 && rb == 0)
          continue;

        var d0 = Math.Clamp(baseY + lt * s, 0, 63) - y6[0];
        var d1 = Math.Clamp(baseY + rt * s, 0, 63) - y6[1];
        var d2 = Math.Clamp(baseY + lb * s, 0, 63) - y6[2];
        var d3 = Math.Clamp(baseY + rb * s, 0, 63) - y6[3];
        var err = d0 * d0 + d1 * d1 + d2 * d2 + d3 * d3;
        if (err < bestErr) {
          bestErr = err;
          bestSign = sign;
          bestDiff = diff;
        }
      }
    }

    return bestSign != 0
      ? new() { Y = baseY, Pb = pb, Pr = pr, IsFourBrightness = true, Sign = bestSign, Diff = bestDiff }
      : new() { Y = meanY, Pb = pb, Pr = pr, IsFourBrightness = false };
  }

  private static int _NearestChromaIndex(double fraction) {
    var table = Escape130Tables.ChromaFraction;
    var bestIdx = 16;
    var bestDist = Math.Abs(fraction - table[16]);
    for (var i = 0; i < table.Length; ++i) {
      var d = Math.Abs(fraction - table[i]);
      if (d < bestDist) {
        bestDist = d;
        bestIdx = i;
      }
    }

    return bestIdx;
  }

  private static bool _BlocksEqual(in Escape130Block a, in Escape130Block b)
    => a.Y == b.Y && a.Pb == b.Pb && a.Pr == b.Pr
       && a.IsFourBrightness == b.IsFourBrightness
       && (!a.IsFourBrightness || (a.Sign == b.Sign && a.Diff == b.Diff));

  private static void _WriteSkip(ref _BitWriter writer, int skipCount) {
    var skipped = skipCount + 1;
    if (skipped == 1) {
      writer.WriteBit(1);
      return;
    }

    writer.WriteBit(0);
    if (skipped <= 8) {
      writer.WriteBits(skipped - 1, 3);
      return;
    }

    writer.WriteBits(0, 3);
    if (skipped <= 263) {
      writer.WriteBits(skipped - 8, 8);
      return;
    }

    writer.WriteBits(0, 8);
    writer.WriteBits(skipped - 263, 15);
  }

  private static void _WriteBlock(ref _BitWriter writer, in Escape130Block prev, in Escape130Block target) {
    // Reuse previous block verbatim (works for both flat and four-brightness blocks).
    if (_BlocksEqual(in prev, in target)) {
      writer.WriteBit(0); // single/reuse path
      writer.WriteBit(0); // chroma-only / reuse
      writer.WriteBit(0); // reuse
      return;
    }

    // Chroma-only change preserving prev's Y and pattern.
    if (target.Y == prev.Y && target.IsFourBrightness == prev.IsFourBrightness
        && (!target.IsFourBrightness || (target.Sign == prev.Sign && target.Diff == prev.Diff))) {
      writer.WriteBit(0);
      writer.WriteBit(0);
      writer.WriteBit(1); // chroma change
      _WriteChromaChange(ref writer, prev.Pb, prev.Pr, target.Pb, target.Pr);
      return;
    }

    if (target.IsFourBrightness) {
      writer.WriteBit(1);
      writer.WriteBits(target.Sign & 0x3F, 6);
      writer.WriteBits(target.Diff & 3, 2);
      writer.WriteBits((target.Y >> 1) & 0x1F, 5);
      _WriteChromaTail(ref writer, prev.Pb, prev.Pr, target.Pb, target.Pr);
      return;
    }

    // Single-colour block (flat Y + chroma tail).
    writer.WriteBit(0);
    writer.WriteBit(1);
    var dy = target.Y - prev.Y;
    var yAdj = _FindYAdjustment(dy);
    if (yAdj >= 0) {
      writer.WriteBit(0);
      writer.WriteBits(yAdj, 3);
    } else {
      writer.WriteBit(1);
      writer.WriteBits(target.Y & 0x3F, 6);
    }

    _WriteChromaTail(ref writer, prev.Pb, prev.Pr, target.Pb, target.Pr);
  }

  private static void _WriteChromaTail(ref _BitWriter writer, int prevPb, int prevPr, int pb, int pr) {
    if (pb == prevPb && pr == prevPr) {
      writer.WriteBit(0);
      return;
    }

    writer.WriteBit(1);
    _WriteChromaChange(ref writer, prevPb, prevPr, pb, pr);
  }

  private static void _WriteChromaChange(ref _BitWriter writer, int prevPb, int prevPr, int pb, int pr) {
    var dPb = pb - prevPb;
    var dPr = pr - prevPr;
    var adj = _FindChromaAdjustment(dPb, dPr);
    if (adj >= 0) {
      writer.WriteBit(0);
      writer.WriteBits(adj, 3);
    } else {
      writer.WriteBit(1);
      writer.WriteBits(pb & 0x1F, 5);
      writer.WriteBits(pr & 0x1F, 5);
    }
  }

  private static int _FindYAdjustment(int delta) {
    var table = Escape130Tables.YAdjustment;
    for (var i = 0; i < table.Length; ++i)
      if (table[i] == delta)
        return i;

    return -1;
  }

  private static int _FindChromaAdjustment(int dPb, int dPr) {
    var table = Escape130Tables.ChromaAdjustment;
    for (var i = 0; i < table.Length; ++i)
      if (table[i].Pb == dPb && table[i].Pr == dPr)
        return i;

    return -1;
  }

  private struct _BitWriter {
    private readonly List<byte> _bytes;
    private byte _current;
    private int _bitCount;

    public _BitWriter() {
      this._bytes = [];
      this._current = 0;
      this._bitCount = 0;
    }

    public void WriteBit(int bit) {
      this._current |= (byte)((bit & 1) << this._bitCount);
      if (++this._bitCount == 8) {
        this._bytes.Add(this._current);
        this._current = 0;
        this._bitCount = 0;
      }
    }

    public void WriteBits(int value, int count) {
      for (var i = 0; i < count; ++i)
        this.WriteBit((value >> i) & 1);
    }

    public byte[] ToArray() {
      if (this._bitCount > 0) {
        this._bytes.Add(this._current);
        this._current = 0;
        this._bitCount = 0;
      }

      return [.. this._bytes];
    }
  }
}
