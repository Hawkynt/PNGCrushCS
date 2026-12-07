using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Idcin;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class IdcinVideoEncoderTests {

  private static RawImage _MakeFrame(int width, int height, int seed) {
    var rgb = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var band = ((x / 8) + (y / 8) + seed) & 7;
        var o = (y * width + x) * 3;
        rgb[o] = (byte)(band * 32 + 16);
        rgb[o + 1] = (byte)(((band * 3) & 7) * 32 + 20);
        rgb[o + 2] = (byte)((255 - band * 30));
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  [Test]
  [Category("Unit")]
  public void PalettedClip_EncodesAndDecodesBitExactThroughIdcinContainer() {
    var frames = new[] {
      _MakeFrame(64, 48, 0),
      _MakeFrame(64, 48, 0), // identical palette exercises command 0 (palette reuse)
      _MakeFrame(64, 48, 2),
    };

    var encoder = IdcinVideoEncoder.Create(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("IDCV"),
      Width = 64,
      Height = 48,
    });

    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
      packets.Add(pkt);
    }

    Assert.That(packets[0].IsKeyFrame, Is.True);
    Assert.That(packets[1].IsKeyFrame, Is.False); // palette unchanged

    var file = VideoIO.Mux<IdcinWriter>([encoder.DescribeStream()], packets);
    var decoded = VideoFormatRegistry.DecodeFrames(file).ToList();
    Assert.That(decoded, Has.Count.EqualTo(frames.Length));

    for (var i = 0; i < frames.Length; ++i)
      Assert.That(decoded[i].Image.ToRgb24(), Is.EqualTo(frames[i].ToRgb24()), $"frame {i}");
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegDecodesIdcinFileBitExactAgainstOurDecoder() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("idcin-enc-oracle");
    try {
      var frames = new[] {
        _MakeFrame(64, 48, 0),
        _MakeFrame(64, 48, 1),
        _MakeFrame(64, 48, 2),
      };

      var encoder = IdcinVideoEncoder.Create(new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("IDCV"),
        Width = 64,
        Height = 48,
      });

      var packets = new List<CodedPacket>();
      for (var i = 0; i < frames.Length; ++i) {
        Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
        packets.Add(pkt);
      }

      var cinBytes = VideoIO.Mux<IdcinWriter>([encoder.DescribeStream()], packets);
      var path = Path.Combine(dir.FullName, "clip.cin");
      File.WriteAllBytes(path, cinBytes);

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
