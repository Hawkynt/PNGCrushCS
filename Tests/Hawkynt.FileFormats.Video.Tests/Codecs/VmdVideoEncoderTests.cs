using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Vmd;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class VmdVideoEncoderTests {

  private static RawImage _MakeIndexedFrame(int width, int height, int frameIndex) {
    var palette = new byte[256 * 3];
    for (var i = 0; i < 256; ++i) {
      // Exact 6-bit VGA-representable values (ChannelScaling.Expand6(v)).
      var r6 = (i * 3 + frameIndex * 5) & 63;
      var g6 = (i * 5 + 7) & 63;
      var b6 = (i * 7 + 13) & 63;
      palette[i * 3] = ChannelScaling.Expand6(r6);
      palette[i * 3 + 1] = ChannelScaling.Expand6(g6);
      palette[i * 3 + 2] = ChannelScaling.Expand6(b6);
    }

    var pixels = new byte[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        pixels[y * width + x] = (byte)((x * 3 + y * 5) & 0xFF);

    if (frameIndex > 0) {
      for (var y = 4; y < 12; ++y)
        for (var x = 4; x < 12; ++x)
          pixels[y * width + x] = (byte)((frameIndex * 31 + x + y) & 0xFF);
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
  public void VmdIndexedClip_EncodesAndDecodesBitExactThroughVmdContainer() {
    var f0 = _MakeIndexedFrame(32, 24, 0);
    var f1 = _MakeIndexedFrame(32, 24, 0); // identical
    var f2 = _MakeIndexedFrame(32, 24, 1); // palette + pixel delta
    var frames = new[] { f0, f1, f2 };

    var encoder = VmdVideoEncoder.Create(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("VMDV"),
      Width = 32,
      Height = 24,
      FrameRate = new Rational(10, 1),
    });

    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
      packets.Add(pkt);
    }

    Assert.That(packets[1].Data.Length, Is.LessThan(packets[0].Data.Length));

    var vmd = VideoIO.Mux<VmdWriter>([encoder.DescribeStream()], packets);
    var decoded = VideoFormatRegistry.DecodeFrames(vmd).ToList();
    Assert.That(decoded, Has.Count.EqualTo(frames.Length));

    for (var i = 0; i < frames.Length; ++i)
      Assert.That(decoded[i].Image.ToRgb24(), Is.EqualTo(frames[i].ToRgb24()), $"frame {i}");
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegDecodesVmdBitExactAgainstOurDecoder() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("vmd-enc-oracle");
    try {
      var frames = new[] { _MakeIndexedFrame(32, 24, 0), _MakeIndexedFrame(32, 24, 0), _MakeIndexedFrame(32, 24, 1) };
      var encoder = VmdVideoEncoder.Create(new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("VMDV"),
        Width = 32,
        Height = 24,
        FrameRate = new Rational(10, 1),
      });

      var packets = new List<CodedPacket>();
      for (var i = 0; i < frames.Length; ++i) {
        Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
        packets.Add(pkt);
      }

      var vmd = VideoIO.Mux<VmdWriter>([encoder.DescribeStream()], packets);
      var path = Path.Combine(dir.FullName, "clip.vmd");
      File.WriteAllBytes(path, vmd);

      var (ok, detail, ffRgb) = FFmpegOracle.TryDecodePictures(path, 32, 24, frames.Length);
      Assert.That(ok, Is.True, detail);

      var ourDecoded = VideoFormatRegistry.DecodeFrames(vmd).Select(static f => f.Image.ToRgb24()).ToList();
      var fb = 32 * 24 * 3;
      for (var i = 0; i < frames.Length; ++i)
        Assert.That(ffRgb.AsSpan(i * fb, fb).ToArray(), Is.EqualTo(ourDecoded[i]), $"ffmpeg frame {i}");
    } finally {
      try { dir.Delete(recursive: true); } catch { /* ignore */ }
    }
  }
}
