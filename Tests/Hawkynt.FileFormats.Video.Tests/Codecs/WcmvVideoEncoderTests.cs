using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class WcmvVideoEncoderTests {

  [Test]
  [Category("Unit")]
  public void EncoderIsRegisteredUnderWinCamMotionVideo() {
    var entry = VideoFormatRegistry.AllEncoders.FirstOrDefault(e => e.CodecName == "WinCAM Motion Video");
    Assert.That(entry, Is.Not.Null);
    Assert.That(entry!.Codec, Is.EqualTo(CodecTag.FromCharacters("WCMV")));
    Assert.That(entry.VerifiedBy, Does.Contain(ConformanceOracle.FFmpeg));
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedDepthsAreRefused() {
    Assert.Throws<NotSupportedException>(() => WcmvVideoEncoder.Create(_Stream(16, 16, 8)));
    Assert.Throws<NotSupportedException>(() => WcmvVideoEncoder.Create(_Stream(16, 16, 12)));
    Assert.Throws<InvalidDataException>(() => WcmvVideoEncoder.Create(_Stream(0, 16, 24)));
  }

  [Test]
  [Category("Unit")]
  public void StaticFrameEmitsZeroBlockTwoBytePacketAndMoreThanFiveChangedBandsCompressDescriptors() {
    var baseFrame = _PatternBgr24(64, 48, 0);
    var manyBands = new RawImage {
      Width = 64,
      Height = 48,
      Format = PixelFormat.Bgr24,
      PixelData = (byte[])baseFrame.PixelData.Clone(),
    };
    // Modify 8 separate non-adjacent rows to trigger >5 rectangles (compressed descriptor table).
    for (var i = 0; i < 8; ++i) {
      var y = i * 5;
      var at = (y * 64 + i * 3) * 3;
      manyBands.PixelData[at] ^= 0xFF;
      manyBands.PixelData[at + 1] ^= 0xAA;
      manyBands.PixelData[at + 2] ^= 0x55;
    }

    var encoder = WcmvVideoEncoder.Create(_Stream(64, 48, 24));
    Assert.That(encoder.TryEncode(baseFrame, 0, out var p0), Is.True);
    Assert.That(encoder.TryEncode(baseFrame, 1, out var p1), Is.True);
    Assert.That(encoder.TryEncode(manyBands, 2, out var p2), Is.True);

    Assert.That(p0.IsKeyFrame, Is.True);
    Assert.That(p1.Data.Length, Is.EqualTo(2));
    Assert.That(p2.Data.Length, Is.LessThan(p0.Data.Length));

    var decoder = WcmvVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(p0, out var d0), Is.True);
    Assert.That(decoder.TryDecode(p1, out var d1), Is.True);
    Assert.That(decoder.TryDecode(p2, out var d2), Is.True);

    Assert.That(d0.PixelData, Is.EqualTo(baseFrame.PixelData));
    Assert.That(d1.PixelData, Is.EqualTo(baseFrame.PixelData));
    Assert.That(d2.PixelData, Is.EqualTo(manyBands.PixelData));
  }

  [Test]
  [Category("Conformance")]
  [TestCase(320, 240, 24)]
  [TestCase(33, 17, 24)]
  [TestCase(1, 1, 24)]
  [TestCase(64, 48, 32)]
  [TestCase(64, 48, 16)]
  public void EncodedSequenceDecodesBitExactInFFmpeg(int width, int height, int bpp) {
    FFmpegOracle.RequireAvailable();

    var f0 = _PatternBgr24(width, height, 0);
    var f1 = _PatternBgr24(width, height, 0);
    var f2 = _WithScatteredEdits(f0, Math.Min(8, height));
    var f3 = _PatternBgr24(width, height, 7);
    var frames = new[] { f0, f1, f2, f3 };

    var encoder = WcmvVideoEncoder.Create(_Stream(width, height, bpp));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    Assert.That(packets[1].Data.Length, Is.EqualTo(2));

    var decoder = WcmvVideoDecoder.Create(encoder.DescribeStream());
    var ownNative = new List<byte[]>();
    var ownRgb = new List<byte[]>();
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var img), Is.True);
      ownNative.Add(img.PixelData);
      ownRgb.Add(img.ToRgb24());
    }

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
    var path = Path.Combine(Path.GetTempPath(), $"wcmv-{width}x{height}-{bpp}-{Guid.NewGuid():N}.avi");
    try {
      File.WriteAllBytes(path, avi);
      if (bpp == 16) {
        var (decoded, output, raw) = FFmpegOracle.TryDecodePicturesAs(path, width, height, frames.Length, "rgb565le", width * height * 2);
        Assert.That(decoded, Is.True, output);
        Assert.That(raw, Is.EqualTo(ownNative.SelectMany(static b => b).ToArray()));
      } else {
        var (decoded, output, raw) = FFmpegOracle.TryDecodePictures(path, width, height, frames.Length);
        Assert.That(decoded, Is.True, output);
        var expected = frames.SelectMany(static f => f.ToRgb24()).ToArray();
        Assert.That(raw, Is.EqualTo(expected));
        Assert.That(ownRgb.SelectMany(static b => b).ToArray(), Is.EqualTo(expected));
      }
    } finally {
      try { File.Delete(path); } catch { /* best effort */ }
    }
  }

  [Test]
  [Category("Performance")]
  public void MeasureEncodeThroughputAndSize() {
    var f0 = _PatternBgr24(320, 240, 0);
    var f1 = _WithScatteredEdits(f0, 8);
    var encoder = WcmvVideoEncoder.Create(_Stream(320, 240, 24));
    var sw = Stopwatch.StartNew();
    long totalBytes = 0;
    for (var i = 0; i < 20; ++i) {
      encoder.TryEncode(i % 2 == 0 ? f0 : f1, i, out var packet);
      totalBytes += packet.Data.Length;
    }
    sw.Stop();
    TestContext.Out.WriteLine($"WCMV 320x240 x20: {totalBytes} bytes in {sw.ElapsedMilliseconds} ms");
    Assert.That(totalBytes, Is.GreaterThan(0));
  }

  private static MediaStreamInfo _Stream(int width, int height, int bpp) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("WCMV"),
    Handler = CodecTag.FromCharacters("WCMV"),
    Width = width,
    Height = height,
    BitsPerPixel = bpp,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  private static RawImage _PatternBgr24(int width, int height, int shift) {
    var data = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 3;
      data[at] = (byte)((x * 5 + y * 3 + shift * 23) & 0xFF);
      data[at + 1] = (byte)((x * 7 + y * 2 + shift * 11) & 0xFF);
      data[at + 2] = (byte)(((x / 8 + y / 8 + shift) % 2 == 0 ? 210 : 45));
    }
    return new() { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = data };
  }

  private static RawImage _WithScatteredEdits(RawImage source, int count) {
    var copy = (byte[])source.PixelData.Clone();
    for (var i = 0; i < count; ++i) {
      var y = Math.Min(source.Height - 1, i * 2);
      var x = Math.Min(source.Width - 1, i * 3);
      var at = (y * source.Width + x) * 3;
      copy[at] ^= 0x7F;
      copy[at + 1] ^= 0x3C;
      copy[at + 2] ^= 0xA5;
    }
    return new() { Width = source.Width, Height = source.Height, Format = PixelFormat.Bgr24, PixelData = copy };
  }
}
