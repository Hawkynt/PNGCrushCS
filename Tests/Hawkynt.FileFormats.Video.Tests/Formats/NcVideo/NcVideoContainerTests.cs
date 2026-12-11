using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.NcVideo;

namespace Hawkynt.FileFormats.Video.Tests.Formats.NcVideo;

[TestFixture]
public sealed class NcVideoContainerTests {

  private static RawImage _Pattern(int w, int h, int seed) {
    var rgb = new byte[w * h * 3];
    for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x) {
        var o = (y * w + x) * 3;
        rgb[o] = (byte)((x * 5 + seed * 37) & 0xFF);
        rgb[o + 1] = (byte)((y * 7 + seed * 29) & 0xFF);
        rgb[o + 2] = (byte)(((x + y) * 3 + seed * 19) & 0xFF);
      }

    return new() { Width = w, Height = h, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  [Test]
  [Category("Unit")]
  public void NcCameraFeedMpeg4_RoundTripsAndDecodesCleanly() {
    var frames = new[] { _Pattern(32, 24, 0), _Pattern(32, 24, 1), _Pattern(32, 24, 2) };
    var encoder = Mpeg4VideoEncoder.Create(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("mp4v"),
      Width = 32,
      Height = 24,
      FrameRate = new Rational(25, 1),
    });

    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i)
      if (encoder.TryEncode(frames[i], i, out var pkt))
        packets.Add(pkt);
    packets.AddRange(encoder.Flush());

    var nc = VideoIO.Mux<NcVideoWriter>([encoder.DescribeStream()], packets);
    Assert.That(NcVideoContainer.MatchesSignature(nc), Is.True);
    Assert.That(VideoFormatRegistry.Detect(nc), Is.EqualTo(VideoFormat.NcVideo));

    var container = NcVideoContainer.FromBytes(nc);
    var streams = NcVideoContainer.Streams(container);
    var demuxed = NcVideoContainer.ReadPackets(container).ToList();

    Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("mp4v")));
    Assert.That(demuxed, Has.Count.EqualTo(packets.Count));
    Assert.That(VideoIO.Mux<NcVideoWriter>(streams, demuxed), Is.EqualTo(nc));

    var decoded = VideoFormatRegistry.DecodeFrames(nc).ToList();
    Assert.That(decoded, Has.Count.EqualTo(frames.Length));
  }

  [Test]
  [Category("Unit")]
  public void ZeroedAndTruncatedNcFeed_AreRejected() {
    Assert.That(NcVideoContainer.MatchesSignature(new byte[64]), Is.Null);
    Assert.That(() => NcVideoContainer.FromBytes(new byte[64]), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegDecodesOurNcCameraFeed() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("nc-oracle");
    try {
      var frames = new[] { _Pattern(32, 24, 0), _Pattern(32, 24, 1), _Pattern(32, 24, 2) };
      var encoder = Mpeg4VideoEncoder.Create(new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("mp4v"),
        Width = 32,
        Height = 24,
        FrameRate = new Rational(25, 1),
      });

      var packets = new List<CodedPacket>();
      for (var i = 0; i < frames.Length; ++i)
        if (encoder.TryEncode(frames[i], i, out var pkt))
          packets.Add(pkt);
      packets.AddRange(encoder.Flush());

      var nc = VideoIO.Mux<NcVideoWriter>([encoder.DescribeStream()], packets);
      var path = Path.Combine(dir.FullName, "cam.v");
      File.WriteAllBytes(path, nc);

      var (okFirst, firstDetail) = FFmpegOracle.TryDecodeFirstFrame(path, 32, 24);
      Assert.That(okFirst, Is.True, firstDetail);

      var (ok, detail, ffRgb) = FFmpegOracle.TryDecodeUnscaled(path, "rgb24");
      Assert.That(ok, Is.True, detail);
      Assert.That(ffRgb.Length, Is.EqualTo(32 * 24 * 3 * frames.Length));
    } finally {
      try { dir.Delete(recursive: true); } catch { /* ignore */ }
    }
  }
}
