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
public sealed class RsccVideoEncoderTests {

  [Test]
  [Category("Unit")]
  public void EncoderIsRegisteredUnderRscc() {
    var entry = VideoFormatRegistry.AllEncoders.FirstOrDefault(e => e.CodecName == "innoHeim/Rsupport Screen Capture Codec");
    Assert.That(entry, Is.Not.Null);
    Assert.That(entry!.Codec, Is.EqualTo(CodecTag.FromCharacters("RSCC")));
    Assert.That(entry.VerifiedBy, Does.Contain(ConformanceOracle.FFmpeg));
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedDepthsAreRefused() {
    Assert.Throws<NotSupportedException>(() => RsccVideoEncoder.Create(_Stream(16, 16, 12)));
    Assert.Throws<InvalidDataException>(() => RsccVideoEncoder.Create(_Stream(0, 16, 24)));
  }

  [Test]
  [Category("Conformance")]
  [TestCase(320, 240, 24)]
  [TestCase(33, 17, 24)]
  [TestCase(1, 1, 24)]
  [TestCase(64, 48, 32)]
  [TestCase(64, 48, 16)]
  [TestCase(64, 48, 8)]
  public void EncodedRsccSequenceDecodesBitExactInFFmpeg(int width, int height, int bpp) {
    FFmpegOracle.RequireAvailable();

    var frames = bpp == 8
      ? new[] { _Indexed(width, height, 0), _Indexed(width, height, 0), _WithScatteredIndexedEdits(_Indexed(width, height, 0), Math.Min(8, height)), _Indexed(width, height, 5) }
      : new[] { _PatternBgr24(width, height, 0), _PatternBgr24(width, height, 0), _WithScatteredEdits(_PatternBgr24(width, height, 0), Math.Min(8, height)), _PatternBgr24(width, height, 5) };

    var encoder = RsccVideoEncoder.Create(_Stream(width, height, bpp));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    if (width * height >= 64)
      Assert.That(packets[1].Data.Length, Is.LessThan(packets[0].Data.Length));

    var decoder = RsccVideoDecoder.Create(encoder.DescribeStream());
    var ownDecoded = new List<byte[]>();
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var img), Is.True);
      ownDecoded.Add(img.ToRgb24());
    }

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
    var path = Path.Combine(Path.GetTempPath(), $"rscc-{width}x{height}-{bpp}-{Guid.NewGuid():N}.avi");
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
  [Category("Conformance")]
  [TestCase(24)]
  [TestCase(32)]
  public void EncodedIsccVariantDecodesBitExactInFFmpeg(int bpp) {
    FFmpegOracle.RequireAvailable();

    var frames = new[] { _PatternBgr24(64, 48, 0), _PatternBgr24(64, 48, 3) };
    var encoder = RsccVideoEncoder.Create(_Stream(64, 48, bpp, "ISCC"));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    var decoder = RsccVideoDecoder.Create(encoder.DescribeStream());
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var img), Is.True);
      Assert.That(img.ToRgb24(), Is.EqualTo(frames[i].ToRgb24()));
    }

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
    var path = Path.Combine(Path.GetTempPath(), $"iscc-{bpp}-{Guid.NewGuid():N}.avi");
    try {
      File.WriteAllBytes(path, avi);
      var (decoded, output, raw) = FFmpegOracle.TryDecodePictures(path, 64, 48, frames.Length);
      Assert.That(decoded, Is.True, output);
      Assert.That(raw, Is.EqualTo(frames.SelectMany(static f => f.ToRgb24()).ToArray()));
    } finally {
      try { File.Delete(path); } catch { /* best effort */ }
    }
  }

  [Test]
  [Category("Performance")]
  public void MeasureEncodeThroughputAndSize() {
    var f0 = _PatternBgr24(320, 240, 0);
    var f1 = _WithScatteredEdits(f0, 8);
    var encoder = RsccVideoEncoder.Create(_Stream(320, 240, 24));
    var sw = Stopwatch.StartNew();
    long totalBytes = 0;
    for (var i = 0; i < 20; ++i) {
      encoder.TryEncode(i % 2 == 0 ? f0 : f1, i, out var packet);
      totalBytes += packet.Data.Length;
    }
    sw.Stop();
    TestContext.Out.WriteLine($"RSCC 320x240 x20: {totalBytes} bytes in {sw.ElapsedMilliseconds} ms");
    Assert.That(totalBytes, Is.GreaterThan(0));
  }

  private static MediaStreamInfo _Stream(int width, int height, int bpp, string fourcc = "RSCC") => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters(fourcc),
    Handler = CodecTag.FromCharacters(fourcc),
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
      data[at] = (byte)((x * 3 + y * 5 + shift * 19) & 0xFF);
      data[at + 1] = (byte)((x * 11 + y * 2 + shift * 7) & 0xFF);
      data[at + 2] = (byte)(((x / 6 + y / 6 + shift) % 2 == 0 ? 190 : 35));
    }
    return new() { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = data };
  }

  private static RawImage _WithScatteredEdits(RawImage source, int count) {
    var copy = (byte[])source.PixelData.Clone();
    for (var i = 0; i < count; ++i) {
      var y = Math.Min(source.Height - 1, i * 2);
      var x = Math.Min(source.Width - 1, i * 3);
      var at = (y * source.Width + x) * 3;
      copy[at] ^= 0xFF;
      copy[at + 1] ^= 0x55;
      copy[at + 2] ^= 0xAA;
    }
    return new() { Width = source.Width, Height = source.Height, Format = PixelFormat.Bgr24, PixelData = copy };
  }

  private static RawImage _Indexed(int width, int height, int shift) {
    var palette = new byte[256 * 3];
    for (var i = 0; i < 256; ++i) {
      palette[i * 3] = (byte)i;
      palette[i * 3 + 1] = (byte)(255 - i);
      palette[i * 3 + 2] = (byte)((i * 3) & 0xFF);
    }
    var pixels = new byte[width * height];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      pixels[y * width + x] = (byte)((x * 3 + y * 5 + shift * 11) & 0xFF);

    return new() { Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = 256 };
  }

  private static RawImage _WithScatteredIndexedEdits(RawImage source, int count) {
    var copy = (byte[])source.PixelData.Clone();
    for (var i = 0; i < count; ++i) {
      var y = Math.Min(source.Height - 1, i * 2);
      var x = Math.Min(source.Width - 1, i * 3);
      copy[y * source.Width + x] ^= 0x7F;
    }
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
