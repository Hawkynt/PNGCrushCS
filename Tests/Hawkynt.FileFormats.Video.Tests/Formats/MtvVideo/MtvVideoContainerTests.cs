using System;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.MtvVideo;

namespace Hawkynt.FileFormats.Video.Tests.Formats.MtvVideo;

[TestFixture]
public sealed class MtvVideoContainerTests {

  private static RawImage _Rgb565SafePattern(int w, int h, int seed) {
    var rgb = new byte[w * h * 3];
    for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x) {
        var o = (y * w + x) * 3;
        var r5 = (x + seed * 3) & 31;
        var g6 = (y * 2 + seed * 5) & 63;
        var b5 = (x + y + seed) & 31;
        rgb[o] = (byte)((r5 << 3) | (r5 >> 2));
        rgb[o + 1] = (byte)((g6 << 2) | (g6 >> 4));
        rgb[o + 2] = (byte)((b5 << 3) | (b5 >> 2));
      }

    return new() { Width = w, Height = h, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  [Test]
  [Category("Unit")]
  public void MtvClip_RoundTripsRgb565FramesAndRemuxesBitExact() {
    var frames = new[] { _Rgb565SafePattern(32, 24, 0), _Rgb565SafePattern(32, 24, 1), _Rgb565SafePattern(32, 24, 2) };
    var encoder = RawVideoEncoder.Create(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.None,
      Width = 32,
      Height = 24,
      BitsPerPixel = 24,
      FrameRate = new Rational(16, 1),
    });

    var packets = frames.Select((f, i) => { Assert.That(encoder.TryEncode(f, i, out var p), Is.True); return p; }).ToList();
    var mtv = VideoIO.Mux<MtvVideoWriter>([encoder.DescribeStream()], packets);

    Assert.That(MtvVideoContainer.MatchesSignature(mtv), Is.True);
    Assert.That(VideoFormatRegistry.Detect(mtv), Is.EqualTo(VideoFormat.MtvVideo));

    var container = MtvVideoContainer.FromBytes(mtv);
    var streams = MtvVideoContainer.Streams(container);
    var demuxed = MtvVideoContainer.ReadPackets(container).ToList();

    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].Width, Is.EqualTo(32));
      Assert.That(streams[0].Height, Is.EqualTo(24));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(16, 1)));
      Assert.That(demuxed.Count(static p => p.StreamIndex == 0), Is.EqualTo(3));
      Assert.That(demuxed.Count(static p => p.StreamIndex == 1), Is.EqualTo(3));
    });

    var remuxed = VideoIO.Mux<MtvVideoWriter>(streams, demuxed);
    Assert.That(remuxed, Is.EqualTo(mtv));

    var decoded = VideoFormatRegistry.DecodeFrames(mtv).ToList();
    Assert.That(decoded, Has.Count.EqualTo(3));
    for (var i = 0; i < 3; ++i)
      Assert.That(decoded[i].Image.ToRgb24(), Is.EqualTo(frames[i].ToRgb24()), $"frame {i}");
  }

  [Test]
  [Category("Unit")]
  public void ZeroedAndTruncatedMtv_AreRejected() {
    Assert.That(MtvVideoContainer.MatchesSignature(new byte[64]), Is.Null);
    Assert.That(() => MtvVideoContainer.FromBytes(new byte[64]), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegDecodesOurMtvBitExact() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("mtv-oracle");
    try {
      var frames = new[] { _Rgb565SafePattern(32, 24, 0), _Rgb565SafePattern(32, 24, 1), _Rgb565SafePattern(32, 24, 2) };
      var encoder = RawVideoEncoder.Create(new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.None,
        Width = 32,
        Height = 24,
        BitsPerPixel = 24,
        FrameRate = new Rational(16, 1),
      });

      var packets = frames.Select((f, i) => { Assert.That(encoder.TryEncode(f, i, out var p), Is.True); return p; }).ToList();
      var mtv = VideoIO.Mux<MtvVideoWriter>([encoder.DescribeStream()], packets);
      var path = Path.Combine(dir.FullName, "clip.mtv");
      File.WriteAllBytes(path, mtv);

      var (ok, detail, ffRgb) = FFmpegOracle.TryDecodePictures(path, 32, 24, 3);
      Assert.That(ok, Is.True, detail);

      var fb = 32 * 24 * 3;
      for (var i = 0; i < 3; ++i)
        Assert.That(ffRgb.AsSpan(i * fb, fb).ToArray(), Is.EqualTo(frames[i].ToRgb24()), $"ffmpeg frame {i}");
    } finally {
      try { dir.Delete(recursive: true); } catch { /* ignore */ }
    }
  }
}
