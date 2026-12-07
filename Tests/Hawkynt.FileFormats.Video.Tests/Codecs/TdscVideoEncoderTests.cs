using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class TdscVideoEncoderTests {

  private static RawImage _MakeScreenFrame(int width, int height, int frameIndex) {
    var rgb = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var o = (y * width + x) * 3;
        rgb[o] = (byte)((x * 3) & 0xFF);
        rgb[o + 1] = (byte)((y * 5) & 0xFF);
        rgb[o + 2] = 96;
      }

    // Mutate only a moving rectangle on subsequent frames to exercise dirty-tile deltas.
    if (frameIndex > 0) {
      var rx = (frameIndex * 16) % (width - 16);
      for (var y = 8; y < 24; ++y)
        for (var x = rx; x < rx + 16; ++x) {
          var o = (y * width + x) * 3;
          rgb[o] = 250;
          rgb[o + 1] = (byte)(frameIndex * 70);
          rgb[o + 2] = 40;
        }
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  [Test]
  [Category("Unit")]
  public void DirtyTileScreenClip_EncodesAndDecodesBitExactThroughAvi() {
    var frames = new[] {
      _MakeScreenFrame(128, 96, 0),
      _MakeScreenFrame(128, 96, 0), // identical frame emits 0 tiles
      _MakeScreenFrame(128, 96, 1),
      _MakeScreenFrame(128, 96, 2),
    };

    var encoder = TdscVideoEncoder.Create(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("TDSC"),
      Width = 128,
      Height = 96,
      FrameRate = new Rational(15, 1),
    });

    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
      packets.Add(pkt);
    }

    Assert.That(packets[1].Data.Length, Is.LessThan(packets[0].Data.Length));

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
    var decoded = VideoFormatRegistry.DecodeFrames(avi).ToList();
    Assert.That(decoded, Has.Count.EqualTo(frames.Length));

    for (var i = 0; i < frames.Length; ++i)
      Assert.That(decoded[i].Image.ToRgb24(), Is.EqualTo(frames[i].ToRgb24()), $"frame {i}");
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegDecodesTdscAviBitExactAgainstSourceFrames() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("tdsc-enc-oracle");
    try {
      var frames = new[] {
        _MakeScreenFrame(64, 48, 0),
        _MakeScreenFrame(64, 48, 0), // identical frame exercises 0-delta handling in FFmpeg
        _MakeScreenFrame(64, 48, 1),
        _MakeScreenFrame(64, 48, 2),
      };

      var encoder = TdscVideoEncoder.Create(new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("TDSC"),
        Width = 64,
        Height = 48,
        FrameRate = new Rational(15, 1),
      });

      var packets = new List<CodedPacket>();
      for (var i = 0; i < frames.Length; ++i) {
        Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
        packets.Add(pkt);
      }

      var aviBytes = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
      var path = Path.Combine(dir.FullName, "clip.avi");
      File.WriteAllBytes(path, aviBytes);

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
