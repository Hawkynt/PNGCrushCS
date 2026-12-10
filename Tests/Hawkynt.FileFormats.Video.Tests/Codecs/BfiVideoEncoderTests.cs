using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Bfi;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class BfiVideoEncoderTests {

  private static RawImage _MakePalettedFrame(int width, int height, byte[] palette, int frameIndex) {
    var indices = new byte[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        indices[y * width + x] = (byte)(((x / 4) + (y / 4) * 3 + (frameIndex == 0 || y < height / 2 ? 0 : frameIndex * 5)) & 0x0F);

    return new() {
      Width = width,
      Height = height,
      Format = PixelFormat.Indexed8,
      PixelData = indices,
      Palette = palette,
      PaletteCount = 256,
    };
  }

  private static byte[] _VgaSafePalette() {
    var pal = new byte[768];
    for (var i = 0; i < 256; ++i) {
      var r6 = (i * 7) & 0x3F;
      var g6 = (i * 13) & 0x3F;
      var b6 = (i * 29) & 0x3F;
      pal[i * 3] = (byte)((r6 << 2) | (r6 >> 4));
      pal[i * 3 + 1] = (byte)((g6 << 2) | (g6 >> 4));
      pal[i * 3 + 2] = (byte)((b6 << 2) | (b6 >> 4));
    }
    return pal;
  }

  [Test]
  [Category("Unit")]
  public void PalettedClip_EncodesAndDecodesBitExactThroughBfiContainer() {
    var palette = _VgaSafePalette();
    var frames = new[] {
      _MakePalettedFrame(64, 48, palette, 0),
      _MakePalettedFrame(64, 48, palette, 1),
      _MakePalettedFrame(64, 48, palette, 2),
    };

    var encoder = BfiVideoEncoder.Create(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("BFIV"),
      Width = 64,
      Height = 48,
      FrameRate = new Rational(15, 1),
    });

    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
      packets.Add(pkt);
    }

    var file = VideoIO.Mux<BfiWriter>([encoder.DescribeStream()], packets);
    var decoded = VideoFormatRegistry.DecodeFrames(file).ToList();
    Assert.That(decoded, Has.Count.EqualTo(frames.Length));

    for (var i = 0; i < frames.Length; ++i)
      Assert.That(decoded[i].Image.ToRgb24(), Is.EqualTo(frames[i].ToRgb24()), $"frame {i}");
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegDecodesBfiFileBitExactAgainstOurDecoder() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("bfi-enc-oracle");
    try {
      var palette = _VgaSafePalette();
      var frames = new[] {
        _MakePalettedFrame(64, 48, palette, 0),
        _MakePalettedFrame(64, 48, palette, 1),
        _MakePalettedFrame(64, 48, palette, 2),
      };

      var encoder = BfiVideoEncoder.Create(new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("BFIV"),
        Width = 64,
        Height = 48,
      });

      var packets = new List<CodedPacket>();
      for (var i = 0; i < frames.Length; ++i) {
        Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
        packets.Add(pkt);
      }

      var bfiBytes = VideoIO.Mux<BfiWriter>([encoder.DescribeStream()], packets);
      var path = Path.Combine(dir.FullName, "clip.bfi");
      File.WriteAllBytes(path, bfiBytes);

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
