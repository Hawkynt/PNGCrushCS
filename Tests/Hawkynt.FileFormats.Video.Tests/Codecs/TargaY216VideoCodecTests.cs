using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Mp4;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class TargaY216VideoCodecTests {

  private static RawImage _MakeYuv422P16(int width, int height, int seed) {
    var cw = width / 2;
    var yBytes = width * height * 2;
    var cBytes = cw * height * 2;
    var buf = new byte[yBytes + 2 * cBytes];
    for (var i = 0; i < width * height; ++i) {
      // 14-bit expanded value so Y216 round-trips sample-exactly.
      var v14 = (ushort)((i * 97 + seed * 313 + 1024) & 0x3FFF);
      BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(i * 2), (ushort)((v14 << 2) | (v14 >> 14)));
    }
    for (var i = 0; i < cw * height; ++i) {
      var u14 = (ushort)((i * 53 + seed * 191 + 4096) & 0x3FFF);
      var v14 = (ushort)((i * 71 + seed * 257 + 6144) & 0x3FFF);
      BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(yBytes + i * 2), (ushort)((u14 << 2) | (u14 >> 14)));
      BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(yBytes + cBytes + i * 2), (ushort)((v14 << 2) | (v14 >> 14)));
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Yuv422P16, PixelData = buf };
  }

  [Test]
  [Category("Unit")]
  public void TargaY216_Handles4PixelRowAlignmentAndRoundTripsSampleExact() {
    // 14x6 is even (valid 4:2:2) and NOT a multiple of 4 (exercises 4-pixel alignment stride = 16).
    var src = _MakeYuv422P16(14, 6, 0);
    var encoder = TargaY216VideoEncoder.Create(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("Y216"),
      Width = 14,
      Height = 6,
      FrameRate = new Rational(25, 1),
    });

    Assert.That(encoder.TryEncode(src, 0, out var pkt), Is.True);
    Assert.That(pkt.Data.Length, Is.EqualTo(16 * 4 * 6));

    var mov = VideoIO.Mux<Mp4Writer>([encoder.DescribeStream()], [pkt]);
    var decoded = VideoFormatRegistry.DecodeFrames(mov).ToList();
    Assert.That(decoded, Has.Count.EqualTo(1));
    Assert.That(decoded[0].Image.Format, Is.EqualTo(PixelFormat.Yuv422P16));
    Assert.That(decoded[0].Image.PixelData, Is.EqualTo(src.PixelData));
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegDecodesY216MovBitExactAgainstOurDecoder() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("y216-oracle");
    try {
      var frames = new[] { _MakeYuv422P16(18, 8, 0), _MakeYuv422P16(18, 8, 1) };
      var encoder = TargaY216VideoEncoder.Create(new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("Y216"),
        Width = 18,
        Height = 8,
        FrameRate = new Rational(25, 1),
      });

      var packets = new List<CodedPacket>();
      for (var i = 0; i < frames.Length; ++i) {
        Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
        packets.Add(pkt);
      }

      var mov = VideoIO.Mux<Mp4Writer>([encoder.DescribeStream()], packets);
      var path = Path.Combine(dir.FullName, "clip.mov");
      File.WriteAllBytes(path, mov);

      var frameBytes = 18 * 8 * 4; // yuv422p16le = 4 bytes per pixel
      var (ok, detail, ffYuv) = FFmpegOracle.TryDecodePicturesAs(path, 18, 8, frames.Length, "yuv422p16le", frameBytes);
      Assert.That(ok, Is.True, detail);

      for (var i = 0; i < frames.Length; ++i)
        Assert.That(ffYuv.AsSpan(i * frameBytes, frameBytes).ToArray(), Is.EqualTo(frames[i].PixelData), $"ffmpeg yuv422p16le frame {i}");
    } finally {
      try { dir.Delete(recursive: true); } catch { /* ignore */ }
    }
  }
}
