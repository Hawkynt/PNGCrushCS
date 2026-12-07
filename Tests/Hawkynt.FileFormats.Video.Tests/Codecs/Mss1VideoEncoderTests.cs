using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class Mss1VideoEncoderTests {

  private static RawImage _MakeIndexedScreen(int width, int height, int frameIndex) {
    var palette = new byte[256 * 3];
    for (var i = 0; i < 256; ++i) {
      palette[i * 3] = (byte)((i * 11 + 17) & 0xFF);
      palette[i * 3 + 1] = (byte)((i * 23 + 31) & 0xFF);
      palette[i * 3 + 2] = (byte)((i * 37 + 53) & 0xFF);
    }

    var pixels = new byte[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        pixels[y * width + x] = (byte)((x / 4 + y / 4 * 5) & 0x1F);

    if (frameIndex > 0) {
      for (var y = 4; y < 12; ++y)
        for (var x = 4; x < 16; ++x)
          pixels[y * width + x] = (byte)(40 + frameIndex * 7 + (x & 3));
    }

    return new() {
      Width = width,
      Height = height,
      Format = PixelFormat.Indexed8,
      PixelData = pixels,
      Palette = palette,
      PaletteCount = 256,
    };
  }

  [Test]
  [Category("Unit")]
  public void Mss1IndexedClip_EncodesAndDecodesBitExactThroughAvi() {
    var frames = new[] { _MakeIndexedScreen(32, 24, 0), _MakeIndexedScreen(32, 24, 0), _MakeIndexedScreen(32, 24, 1) };
    var encoder = Mss1VideoEncoder.Create(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("MSS1"),
      Width = 32,
      Height = 24,
      FrameRate = new Rational(15, 1),
    });

    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
      packets.Add(pkt);
    }

    // Identical interframe must be tiny compared to the keyframe.
    Assert.That(packets[1].Data.Length, Is.LessThan(packets[0].Data.Length));

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
    var decoded = VideoFormatRegistry.DecodeFrames(avi).ToList();
    Assert.That(decoded, Has.Count.EqualTo(frames.Length));

    for (var i = 0; i < frames.Length; ++i)
      Assert.That(decoded[i].Image.ToRgb24(), Is.EqualTo(frames[i].ToRgb24()), $"frame {i}");
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegDecodesMss1AviBitExactAgainstSourceFrames() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("mss1-enc-oracle");
    try {
      var frames = new[] { _MakeIndexedScreen(32, 24, 0), _MakeIndexedScreen(32, 24, 0), _MakeIndexedScreen(32, 24, 1) };
      var encoder = Mss1VideoEncoder.Create(new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("MSS1"),
        Width = 32,
        Height = 24,
        FrameRate = new Rational(15, 1),
      });

      var packets = new List<CodedPacket>();
      for (var i = 0; i < frames.Length; ++i) {
        Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
        packets.Add(pkt);
      }

      var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
      var path = Path.Combine(dir.FullName, "clip.avi");
      File.WriteAllBytes(path, avi);

      var (ok, detail, ffRgb) = FFmpegOracle.TryDecodePictures(path, 32, 24, frames.Length);
      Assert.That(ok, Is.True, detail);

      var fb = 32 * 24 * 3;
      for (var i = 0; i < frames.Length; ++i)
        Assert.That(ffRgb.AsSpan(i * fb, fb).ToArray(), Is.EqualTo(frames[i].ToRgb24()), $"ffmpeg frame {i}");
    } finally {
      try { dir.Delete(recursive: true); } catch { /* ignore */ }
    }
  }
}
