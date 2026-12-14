using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.CdxlVideo;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class CdxlVideoEncoderTests {

  private static RawImage _Make12BitColorFrame(int width, int height, int seed) {
    var rgb = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var r4 = ((x / 8) + seed) & 0x0F;
        var g4 = ((y / 8) + seed * 3) & 0x0F;
        var b4 = (((x + y) / 16) + seed * 5) & 0x0F;
        var o = (y * width + x) * 3;
        rgb[o] = (byte)((r4 << 4) | r4);
        rgb[o + 1] = (byte)((g4 << 4) | g4);
        rgb[o + 2] = (byte)((b4 << 4) | b4);
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  [Test]
  [Category("Unit")]
  public void TwelveBitColorClip_EncodesAndDecodesBitExactThroughCdxlContainer() {
    var frames = new[] {
      _Make12BitColorFrame(64, 48, 0),
      _Make12BitColorFrame(64, 48, 1),
      _Make12BitColorFrame(64, 48, 2),
    };

    var encoder = CdxlVideoEncoder.Create(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("CDXL"),
      Width = 64,
      Height = 48,
    });

    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
      packets.Add(pkt);
    }

    var file = VideoIO.Mux<CdxlWriter>([encoder.DescribeStream()], packets);
    var decoded = VideoFormatRegistry.DecodeFrames(file).ToList();
    Assert.That(decoded, Has.Count.EqualTo(frames.Length));

    for (var i = 0; i < frames.Length; ++i)
      Assert.That(decoded[i].Image.ToRgb24(), Is.EqualTo(frames[i].ToRgb24()), $"frame {i}");
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegDecodesCdxlFileBitExactAgainstOurDecoder() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("cdxl-enc-oracle");
    try {
      var frames = new[] {
        _Make12BitColorFrame(64, 48, 0),
        _Make12BitColorFrame(64, 48, 1),
        _Make12BitColorFrame(64, 48, 2),
      };

      var encoder = CdxlVideoEncoder.Create(new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("CDXL"),
        Width = 64,
        Height = 48,
      });

      var packets = new List<CodedPacket>();
      for (var i = 0; i < frames.Length; ++i) {
        Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
        packets.Add(pkt);
      }

      var cdxlBytes = VideoIO.Mux<CdxlWriter>([encoder.DescribeStream()], packets);
      var path = Path.Combine(dir.FullName, "clip.cdxl");
      File.WriteAllBytes(path, cdxlBytes);

      var (ok, detail, ffRgb) = FFmpegOracle.TryDecodePictures(path, 64, 48, frames.Length);
      Assert.That(ok, Is.True, detail);
      var frameBytes = 64 * 48 * 3;
      Assert.That(ffRgb.Length, Is.EqualTo(frameBytes * frames.Length));

      for (var i = 0; i < frames.Length; ++i)
        Assert.That(ffRgb.AsSpan(i * frameBytes, frameBytes).ToArray(), Is.EqualTo(frames[i].ToRgb24()), $"ffmpeg frame {i}");
    } finally {
      try { dir.Delete(recursive: true); } catch { /* ignore */ }
    }
  }
}
