using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Pva;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Pva;

[TestFixture]
public sealed class PvaContainerTests {

  private static RawImage _Pattern(int w, int h, int seed) {
    var rgb = new byte[w * h * 3];
    for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x) {
        var o = (y * w + x) * 3;
        rgb[o] = (byte)((x * 5 + seed * 41) & 0xFF);
        rgb[o + 1] = (byte)((y * 9 + seed * 23) & 0xFF);
        rgb[o + 2] = (byte)(((x + y) * 3 + seed * 17) & 0xFF);
      }

    return new() { Width = w, Height = h, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  [Test]
  [Category("Unit")]
  public void PvaMpeg2AndAudioPes_RoundTripAndDecodeCleanly() {
    var frames = new[] { _Pattern(64, 48, 0), _Pattern(64, 48, 1), _Pattern(64, 48, 2) };
    var encoder = Mpeg2VideoEncoder.Create(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("MPG2"),
      Width = 64,
      Height = 48,
      FrameRate = new Rational(25, 1),
      TimeBase = new Rational(1, 25),
    });

    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i)
      if (encoder.TryEncode(frames[i], i, out var pkt))
        packets.Add(pkt);
    packets.AddRange(encoder.Flush());

    // Include a dummy MP2 audio packet to verify PES wrapping/unwrapping and 90 kHz PTS preservation.
    var audioStream = new MediaStreamInfo {
      Index = 1,
      Kind = MediaStreamKind.Audio,
      Codec = CodecTag.FromCharacters(".mp2"),
      TimeBase = new Rational(1, 90000),
    };
    var audioPayload = new byte[64];
    audioPayload[0] = 0xFF; audioPayload[1] = 0xFD;
    var allPackets = new List<CodedPacket>(packets) {
      new(1, audioPayload, PresentationTimestamp: 7200, DecodeTimestamp: 7200, IsKeyFrame: true),
    };

    var pva = VideoIO.Mux<PvaWriter>([encoder.DescribeStream(), audioStream], allPackets);
    Assert.That(PvaContainer.MatchesSignature(pva), Is.True);
    Assert.That(VideoFormatRegistry.Detect(pva), Is.EqualTo(VideoFormat.Pva));

    var container = PvaContainer.FromBytes(pva);
    var streams = PvaContainer.Streams(container);
    var demuxed = PvaContainer.ReadPackets(container).ToList();

    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("MPG2")));
      Assert.That(demuxed.Count(static p => p.StreamIndex == 0), Is.EqualTo(frames.Length));
      var audioOut = demuxed.Single(static p => p.StreamIndex == 1);
      Assert.That(audioOut.Data.ToArray(), Is.EqualTo(audioPayload));
      Assert.That(audioOut.PresentationTimestamp, Is.EqualTo(7200));
    });

    var decoded = VideoFormatRegistry.DecodeFrames(pva).ToList();
    Assert.That(decoded, Has.Count.EqualTo(frames.Length));
  }

  [Test]
  [Category("Unit")]
  public void ZeroedAndTruncatedPva_AreRejected() {
    Assert.That(PvaContainer.MatchesSignature(new byte[64]), Is.Null);
    Assert.That(() => PvaContainer.FromBytes(new byte[64]), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegDecodesOurPvaMpeg2Stream() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("pva-oracle");
    try {
      var frames = new[] { _Pattern(64, 48, 0), _Pattern(64, 48, 1), _Pattern(64, 48, 2) };
      var encoder = Mpeg2VideoEncoder.Create(new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("MPG2"),
        Width = 64,
        Height = 48,
        FrameRate = new Rational(25, 1),
        TimeBase = new Rational(1, 25),
      });

      var packets = new List<CodedPacket>();
      for (var i = 0; i < frames.Length; ++i)
        if (encoder.TryEncode(frames[i], i, out var pkt))
          packets.Add(pkt);
      packets.AddRange(encoder.Flush());

      var pva = VideoIO.Mux<PvaWriter>([encoder.DescribeStream()], packets);
      var path = Path.Combine(dir.FullName, "capture.pva");
      File.WriteAllBytes(path, pva);

      // FFmpeg's pva demuxer omits .p.extensions and caps pva_probe at 50 (< mpegvideo_probe's 51 on video-only PVA),
      // so specify -f pva explicitly to test FFmpeg's PVA demuxer on our video-only PVA output.
      var (ok, detail, ffRgb) = FFmpegOracle.TryDecodePictures(path, 64, 48, frames.Length, inputFormat: "pva");
      Assert.That(ok, Is.True, detail);
      Assert.That(ffRgb.Length, Is.EqualTo(64 * 48 * 3 * frames.Length));
    } finally {
      try { dir.Delete(recursive: true); } catch { /* ignore */ }
    }
  }
}
