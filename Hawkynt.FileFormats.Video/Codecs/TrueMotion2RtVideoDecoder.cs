using System;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Duck TrueMotion 2.0 Real Time (TR20) to native eight-bit YUV410 planes.</summary>
/// <remarks>
/// Adapted from FFmpeg libavcodec/truemotion2rt.c, LGPL-2.1-or-later.
/// Each packet is intra-coded; all three delta widths and both horizontal scales are read.
/// Incomplete chroma blocks, unwritten by the reference decoder, are extended deterministically.
/// </remarks>
public sealed class TrueMotion2RtVideoDecoder : IVideoCodecDecoder<TrueMotion2RtVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("TR20");

  public static string CodecName => "Duck TrueMotion 2.0 Real Time (TR20)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static TrueMotion2RtVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not TR20 video.");
    return new();
  }

  private TrueMotion2RtVideoDecoder() { }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.Data.IsEmpty) {
      frame = null!;
      return false;
    }

    var header = TrueMotion2RtFormat.ReadHeader(packet.Data.Span);
    var width = header.Width;
    var height = header.Height;
    var cw = TrueMotion2RtFormat.ChromaSize(width);
    var ch = TrueMotion2RtFormat.ChromaSize(height);
    var luma = width * height;
    var chroma = cw * ch;
    var pixels = new byte[luma + 2 * chroma];
    var payload = packet.Data.Span[header.Offset..];
    var deltas = TrueMotion2RtFormat.Deltas(header.DeltaBits);
    var position = 0;
    _Plane(payload, ref position, header, deltas, pixels.AsSpan(0, luma), width, height, width, height, true);
    _Plane(payload, ref position, header, deltas, pixels.AsSpan(luma, chroma), cw, ch, width / 4, height / 4, false);
    _Plane(payload, ref position, header, deltas, pixels.AsSpan(luma + chroma, chroma), cw, ch, width / 4, height / 4, false);

    frame = new() {
      Width = width, Height = height, Format = PixelFormat.Yuv410P8, PixelData = pixels,
      ColorInfo = RawImageColorInfo.Bt601Limited,
    };
    return true;
  }

  private static void _Plane(
    ReadOnlySpan<byte> payload, ref int position, TrueMotion2RtFormat.Header header,
    ReadOnlySpan<int> deltas, Span<byte> plane, int stride, int rows, int width, int height, bool luma) {
    if (width == 0 || height == 0) {
      plane.Fill(128);
      return;
    }

    for (var y = 0; y < height; ++y) {
      var difference = 0;
      var row = plane.Slice(y * stride, stride);
      for (var x = 0; x < width; x += header.Step) {
        difference += deltas[TrueMotion2RtFormat.ReadIndex(payload, ref position, header.DeltaBits)];
        var above = y == 0 ? (luma ? 0 : 128) : plane[(y - 1) * stride + x];
        var sample = (byte)Math.Clamp(above + difference, 0, 255);
        row[x] = sample;
        if (header.Step == 2 && x + 1 < width)
          row[x + 1] = sample;
      }
    }

    // Correction must not enter the vertical predictor. Extend only after every coded row is read.
    for (var y = 0; y < height; ++y) {
      var row = plane.Slice(y * stride, stride);
      for (var x = 0; x < width; ++x)
        row[x] = (byte)TrueMotion2RtFormat.Correct(row[x], luma);
      row[width..].Fill(row[width - 1]);
    }
    for (var y = height; y < rows; ++y)
      plane.Slice((height - 1) * stride, stride).CopyTo(plane.Slice(y * stride, stride));
  }
}
