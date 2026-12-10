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
public sealed class TsccVideoEncoderTests {

  [Test]
  [Category("Unit")]
  public void EncoderIsRegisteredUnderTechSmithScreenCapture() {
    var entry = VideoFormatRegistry.AllEncoders.FirstOrDefault(e => e.CodecName == "TechSmith Screen Capture");
    Assert.That(entry, Is.Not.Null);
    Assert.That(entry!.Codec, Is.EqualTo(CodecTag.FromCharacters("tscc")));
    Assert.That(entry.VerifiedBy, Does.Contain(ConformanceOracle.FFmpeg));
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedDepthsAreRefused() {
    Assert.Throws<NotSupportedException>(() => TsccVideoEncoder.Create(_Stream(16, 16, 12)));
    Assert.Throws<InvalidDataException>(() => TsccVideoEncoder.Create(_Stream(0, 16, 24)));
  }

  [Test]
  [Category("Conformance")]
  [TestCase(320, 240, 24)]
  [TestCase(33, 17, 24)]
  [TestCase(1, 1, 24)]
  [TestCase(64, 48, 8)]
  [TestCase(33, 17, 8)]
  [TestCase(64, 48, 16)]
  [TestCase(64, 48, 32)]
  public void EncodedSequenceDecodesBitExactInFFmpeg(int width, int height, int bpp) {
    FFmpegOracle.RequireAvailable();

    var frames = bpp == 8
      ? new[] { _Indexed(width, height, 0), _Indexed(width, height, 0), _SmallIndexedDelta(_Indexed(width, height, 0)), _Indexed(width, height, 7) }
      : new[] { _PatternBgr24(width, height, 0), _PatternBgr24(width, height, 0), _SmallBgrDelta(_PatternBgr24(width, height, 0)), _PatternBgr24(width, height, 7) };

    var encoder = TsccVideoEncoder.Create(_Stream(width, height, bpp));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    Assert.That(packets[0].IsKeyFrame, Is.True);
    Assert.That(packets[1].IsKeyFrame, Is.False);
    if (width * height >= 64)
      Assert.That(packets[1].Data.Length, Is.LessThan(packets[0].Data.Length));

    var decoder = TsccVideoDecoder.Create(encoder.DescribeStream());
    var ownDecoded = new List<byte[]>();
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var img), Is.True);
      ownDecoded.Add(img.ToRgb24());
    }

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
    var path = Path.Combine(Path.GetTempPath(), $"tscc-{width}x{height}-{bpp}-{Guid.NewGuid():N}.avi");
    try {
      File.WriteAllBytes(path, avi);
      var (decoded, output, raw) = FFmpegOracle.TryDecodePictures(path, width, height, frames.Length);
      Assert.That(decoded, Is.True, output);

      var expected = bpp == 16
        ? ownDecoded.SelectMany(static b => b).ToArray()
        : frames.SelectMany(static f => f.ToRgb24()).ToArray();
      Assert.That(raw, Is.EqualTo(expected));
      if (bpp != 16)
        Assert.That(ownDecoded.SelectMany(static b => b).ToArray(), Is.EqualTo(expected));
    } finally {
      try { File.Delete(path); } catch { /* best effort */ }
    }
  }

  [Test]
  [Category("Performance")]
  public void MeasureEncodeThroughputAndSize() {
    var f0 = _PatternBgr24(320, 240, 0);
    var f1 = _SmallBgrDelta(f0);
    var encoder = TsccVideoEncoder.Create(_Stream(320, 240, 24));
    var sw = Stopwatch.StartNew();
    long totalBytes = 0;
    for (var i = 0; i < 20; ++i) {
      encoder.TryEncode(i % 2 == 0 ? f0 : f1, i, out var packet);
      totalBytes += packet.Data.Length;
    }
    sw.Stop();
    TestContext.Out.WriteLine($"TSCC 320x240 x20: {totalBytes} bytes in {sw.ElapsedMilliseconds} ms");
    Assert.That(totalBytes, Is.GreaterThan(0));
  }

  private static MediaStreamInfo _Stream(int width, int height, int bpp) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("tscc"),
    Handler = CodecTag.FromCharacters("tscc"),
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
      // Mix of flat runs and varying pixels to exercise repeat, absolute, and single runs.
      data[at] = (byte)(x < width / 2 ? (y * 7 + shift * 11) & 0xFF : (x * 13 + y * 5 + shift) & 0xFF);
      data[at + 1] = (byte)(x < width / 2 ? 120 : (x * 3 + y * 17 + shift * 7) & 0xFF);
      data[at + 2] = (byte)(((x / 8 + y / 8 + shift) % 2 == 0 ? 220 : 40));
    }
    return new() { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = data };
  }

  private static RawImage _SmallBgrDelta(RawImage source) {
    var copy = (byte[])source.PixelData.Clone();
    var at = ((source.Height / 2) * source.Width + (source.Width / 2)) * 3;
    copy[at] ^= 0xFF;
    copy[at + 1] ^= 0x55;
    copy[at + 2] ^= 0xAA;
    return new() { Width = source.Width, Height = source.Height, Format = PixelFormat.Bgr24, PixelData = copy };
  }

  private static RawImage _Indexed(int width, int height, int shift) {
    var palette = new byte[256 * 3];
    for (var i = 0; i < 256; ++i) {
      palette[i * 3] = (byte)i;
      palette[i * 3 + 1] = (byte)((i * 5) & 0xFF);
      palette[i * 3 + 2] = (byte)(255 - i);
    }
    var pixels = new byte[width * height];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      pixels[y * width + x] = (byte)(x < width / 2 ? (y + shift) & 0xFF : (x * 7 + y * 3 + shift) & 0xFF);

    return new() { Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = 256 };
  }

  private static RawImage _SmallIndexedDelta(RawImage source) {
    var copy = (byte[])source.PixelData.Clone();
    copy[(source.Height / 2) * source.Width + (source.Width / 2)] ^= 0x7F;
    return new() {
      Width = source.Width,
      Height = source.Height,
      Format = PixelFormat.Indexed8,
      PixelData = copy,
      Palette = source.Palette,
      PaletteCount = source.PaletteCount,
    };
  }
}
