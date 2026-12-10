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
public sealed class MwscVideoEncoderTests {

  [Test]
  [Category("Unit")]
  public void EncoderIsRegisteredUnderMatchWareScreenCaptureCodec() {
    var entry = VideoFormatRegistry.AllEncoders.FirstOrDefault(e => e.CodecName == "MatchWare Screen Capture Codec");
    Assert.That(entry, Is.Not.Null);
    Assert.That(entry!.Codec, Is.EqualTo(CodecTag.FromCharacters("MWSC")));
    Assert.That(entry.VerifiedBy, Does.Contain(ConformanceOracle.FFmpeg));
  }

  [Test]
  [Category("Unit")]
  public void ExtendedRunAndCopyFromPreviousRoundTripThroughOwnDecoder() {
    var solid = _SolidBgr24(32, 16, 10, 20, 30); // 512 identical pixels (> 254 -> extended run opcode 0)
    var updated = _SolidBgr24(32, 16, 10, 20, 30);
    updated.PixelData[0] = 99;
    updated.PixelData[1] = 88;
    updated.PixelData[2] = 77;

    var encoder = MwscVideoEncoder.Create(_Stream(32, 16));
    Assert.That(encoder.TryEncode(solid, 0, out var p0), Is.True);
    Assert.That(encoder.TryEncode(solid, 1, out var p1), Is.True);
    Assert.That(encoder.TryEncode(updated, 2, out var p2), Is.True);

    Assert.That(p0.IsKeyFrame, Is.True);
    Assert.That(p1.IsKeyFrame, Is.False);
    Assert.That(p1.Data.Length, Is.LessThan(p0.Data.Length));

    var decoder = MwscVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(p0, out var d0), Is.True);
    Assert.That(decoder.TryDecode(p1, out var d1), Is.True);
    Assert.That(decoder.TryDecode(p2, out var d2), Is.True);

    Assert.That(d0.PixelData, Is.EqualTo(solid.PixelData));
    Assert.That(d1.PixelData, Is.EqualTo(solid.PixelData));
    Assert.That(d2.PixelData, Is.EqualTo(updated.PixelData));
  }

  [Test]
  [Category("Conformance")]
  [TestCase(320, 240)]
  [TestCase(33, 17)]
  [TestCase(1, 1)]
  public void EncodedSequenceDecodesBitExactInFFmpeg(int width, int height) {
    FFmpegOracle.RequireAvailable();

    var frames = new[] {
      _PatternBgr24(width, height, 0),
      _PatternBgr24(width, height, 0),
      _SolidBgr24(width, height, 40, 120, 200),
      _PatternBgr24(width, height, 9),
    };

    var encoder = MwscVideoEncoder.Create(_Stream(width, height));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    if (width * height >= 64)
      Assert.That(packets[1].Data.Length, Is.LessThan(packets[0].Data.Length));

    var decoder = MwscVideoDecoder.Create(encoder.DescribeStream());
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var img), Is.True);
      Assert.That(img.PixelData, Is.EqualTo(frames[i].PixelData));
    }

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
    var path = Path.Combine(Path.GetTempPath(), $"mwsc-{width}x{height}-{Guid.NewGuid():N}.avi");
    try {
      File.WriteAllBytes(path, avi);
      var (decoded, output, raw) = FFmpegOracle.TryDecodePictures(path, width, height, frames.Length);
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
    var f1 = _PatternBgr24(320, 240, 1);
    var encoder = MwscVideoEncoder.Create(_Stream(320, 240));
    var sw = Stopwatch.StartNew();
    long totalBytes = 0;
    for (var i = 0; i < 20; ++i) {
      encoder.TryEncode(i % 2 == 0 ? f0 : f1, i, out var packet);
      totalBytes += packet.Data.Length;
    }
    sw.Stop();
    TestContext.Out.WriteLine($"MWSC 320x240 x20: {totalBytes} bytes in {sw.ElapsedMilliseconds} ms");
    Assert.That(totalBytes, Is.GreaterThan(0));
  }

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("MWSC"),
    Handler = CodecTag.FromCharacters("MWSC"),
    Width = width,
    Height = height,
    BitsPerPixel = 24,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  private static RawImage _SolidBgr24(int width, int height, byte b, byte g, byte r) {
    var data = new byte[width * height * 3];
    for (var i = 0; i < data.Length; i += 3) {
      data[i] = b;
      data[i + 1] = g;
      data[i + 2] = r;
    }
    return new() { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = data };
  }

  private static RawImage _PatternBgr24(int width, int height, int shift) {
    var data = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 3;
      data[at] = (byte)(((x / 4 + shift) * 29) & 0xFF);
      data[at + 1] = (byte)(((y / 4 + shift) * 43) & 0xFF);
      data[at + 2] = (byte)((x == y ? 255 : 64));
    }
    return new() { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = data };
  }
}
