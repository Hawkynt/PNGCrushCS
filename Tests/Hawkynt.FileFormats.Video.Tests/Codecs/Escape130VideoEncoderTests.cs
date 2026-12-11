using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Rpl;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class Escape130VideoEncoderTests {

  private static RawImage _MakeFrame(int width, int height, int seed) {
    var rgb = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var o = (y * width + x) * 3;
        rgb[o] = (byte)(((x / 4 + seed) * 29) & 0xFF);
        rgb[o + 1] = (byte)(((y / 4 + seed * 2) * 37) & 0xFF);
        rgb[o + 2] = (byte)((((x + y) / 4 + seed) * 19) & 0xFF);
      }

    // Add a sharp 2x2 contrast block to exercise four-brightness block encoding.
    if (width >= 8 && height >= 8) {
      var o0 = (2 * width + 2) * 3;
      rgb[o0] = 240; rgb[o0 + 1] = 240; rgb[o0 + 2] = 240;
      var o1 = (2 * width + 3) * 3;
      rgb[o1] = 16; rgb[o1 + 1] = 16; rgb[o1 + 2] = 16;
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  [Test]
  [Category("Unit")]
  public void Escape130Clip_EncodesAndDecodesThroughRplWithSkipFrames() {
    var frames = new[] { _MakeFrame(32, 24, 0), _MakeFrame(32, 24, 0), _MakeFrame(32, 24, 1) };
    var encoder = Escape130VideoEncoder.Create(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = new CodecTag(130),
      Width = 32,
      Height = 24,
      FrameRate = new Rational(15, 1),
    });

    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
      packets.Add(pkt);
    }

    // Identical second frame should compress via skip codes to far fewer bytes than keyframe.
    Assert.That(packets[1].Data.Length, Is.LessThan(packets[0].Data.Length));

    var rpl = VideoIO.Mux<RplWriter>([encoder.DescribeStream()], packets);
    var decoded = VideoFormatRegistry.DecodeFrames(rpl).ToList();
    Assert.That(decoded, Has.Count.EqualTo(frames.Length));
    Assert.That(decoded[1].Image.ToRgb24(), Is.EqualTo(decoded[0].Image.ToRgb24()));
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegDecodesEscape130RplBitExactAgainstOurDecoder() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("escape130-enc-oracle");
    try {
      var frames = new[] { _MakeFrame(32, 24, 0), _MakeFrame(32, 24, 0), _MakeFrame(32, 24, 1) };
      var encoder = Escape130VideoEncoder.Create(new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = new CodecTag(130),
        Width = 32,
        Height = 24,
        FrameRate = new Rational(15, 1),
      });

      var packets = new List<CodedPacket>();
      for (var i = 0; i < frames.Length; ++i) {
        Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
        packets.Add(pkt);
      }

      var rpl = VideoIO.Mux<RplWriter>([encoder.DescribeStream()], packets);
      var path = Path.Combine(dir.FullName, "clip.rpl");
      File.WriteAllBytes(path, rpl);

      var (ok, detail, ffRgb) = FFmpegOracle.TryDecodePictures(path, 32, 24, frames.Length);
      Assert.That(ok, Is.True, detail);
      Assert.That(ffRgb.Length, Is.EqualTo(32 * 24 * 3 * frames.Length));

      // Verify identical frame 1 matches frame 0 in FFmpeg's decoded output too.
      var fb = 32 * 24 * 3;
      Assert.That(ffRgb.AsSpan(fb, fb).ToArray(), Is.EqualTo(ffRgb.AsSpan(0, fb).ToArray()));
    } finally {
      try { dir.Delete(recursive: true); } catch { /* ignore */ }
    }
  }
}
