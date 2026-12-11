using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class BitpackedVideoCodecTests {

  private static RawImage _MakeYuv422P10(int width, int height) {
    var cw = width / 2;
    var yBytes = width * height * 2;
    var cBytes = cw * height * 2;
    var buf = new byte[yBytes + 2 * cBytes];
    for (var i = 0; i < width * height; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(i * 2), (ushort)((i * 17 + 64) & 0x3FF));
    for (var i = 0; i < cw * height; ++i) {
      BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(yBytes + i * 2), (ushort)((i * 23 + 128) & 0x3FF));
      BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(yBytes + cBytes + i * 2), (ushort)((i * 31 + 256) & 0x3FF));
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Yuv422P10, PixelData = buf };
  }

  [Test]
  [Category("Unit")]
  public void Bitpacked10BitAnd8Bit_RoundTripSampleExact() {
    var src10 = _MakeYuv422P10(16, 8);
    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("BPCK"),
      Width = 16,
      Height = 8,
      BitsPerPixel = 20,
    };

    var encoder = BitpackedVideoEncoder.Create(stream);
    Assert.That(encoder.TryEncode(src10, 0, out var pkt), Is.True);
    Assert.That(pkt.Data.Length, Is.EqualTo(16 * 8 * 20 / 8));

    var decoder = VideoFormatRegistry.CreateDecoder(encoder.DescribeStream());
    Assert.That(decoder, Is.InstanceOf<BitpackedVideoDecoder>());
    Assert.That(decoder.TryDecode(pkt, out var decoded), Is.True);
    Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Yuv422P10));
    Assert.That(decoded.PixelData, Is.EqualTo(src10.PixelData));

    // Also verify UYVY with 20 bpp routes to BitpackedVideoDecoder rather than 8-bit UyvyVideoDecoder.
    var uyvy20 = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("UYVY"),
      Width = 16,
      Height = 8,
      BitsPerPixel = 20,
    };
    Assert.That(VideoFormatRegistry.CreateDecoder(uyvy20), Is.InstanceOf<BitpackedVideoDecoder>());
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegBitpackedEncoder_MatchesOurEncoderAndDecoderByteForByte() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("bitpacked-oracle");
    try {
      var yuvPath = Path.Combine(dir.FullName, "ref.yuv");
      var bpPath = Path.Combine(dir.FullName, "ff.bp");

      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "lavfi", "-i", "testsrc=size=16x8:rate=25:duration=0.04",
        "-pix_fmt", "yuv422p10le", "-f", "rawvideo", yuvPath);
      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "rawvideo", "-pix_fmt", "yuv422p10le", "-s", "16x8", "-i", yuvPath,
        "-c:v", "bitpacked", "-f", "rawvideo", bpPath);

      var refYuv = File.ReadAllBytes(yuvPath);
      var ffPacked = File.ReadAllBytes(bpPath);

      var rawImage = new RawImage { Width = 16, Height = 8, Format = PixelFormat.Yuv422P10, PixelData = refYuv };
      var encoder = BitpackedVideoEncoder.Create(new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("BPCK"),
        Width = 16,
        Height = 8,
      });

      Assert.That(encoder.TryEncode(rawImage, 0, out var pkt), Is.True);
      Assert.That(pkt.Data.ToArray(), Is.EqualTo(ffPacked));

      var decoder = BitpackedVideoDecoder.Create(encoder.DescribeStream());
      Assert.That(decoder.TryDecode(new(0, ffPacked), out var decoded), Is.True);
      Assert.That(decoded.PixelData, Is.EqualTo(refYuv));
    } finally {
      try { dir.Delete(recursive: true); } catch { /* ignore */ }
    }
  }

  private static void _Run(string exe, params string[] args) {
    var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var a in args) psi.ArgumentList.Add(a);
    using var p = Process.Start(psi)!;
    var stderr = p.StandardError.ReadToEnd();
    p.WaitForExit(30_000);
    Assert.That(p.ExitCode, Is.EqualTo(0), $"{exe} failed: {stderr}");
  }
}
