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
public sealed class ScreenpressoVideoEncoderTests {

  [Test]
  [Category("Unit")]
  public void EncoderIsRegisteredUnderScreenpresso() {
    var entry = VideoFormatRegistry.AllEncoders.FirstOrDefault(e => e.CodecName == "Screenpresso");
    Assert.That(entry, Is.Not.Null);
    Assert.That(entry!.Codec, Is.EqualTo(CodecTag.FromCharacters("SPV1")));
    Assert.That(entry.VerifiedBy, Does.Contain(ConformanceOracle.FFmpeg));
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedDepthsAndInvalidDimensionsAreRefused() {
    Assert.Throws<NotSupportedException>(() => ScreenpressoVideoEncoder.Create(_Stream(16, 16, 8)));
    Assert.Throws<InvalidDataException>(() => ScreenpressoVideoEncoder.Create(_Stream(0, 16, 24)));
  }

  [Test]
  [Category("Unit")]
  public void StaticDeltaFrameIsSmallerThanKeyFrameAndRoundTripsThroughOwnDecoder() {
    var f0 = _Bgr24(64, 48, 0);
    var f1 = _Bgr24(64, 48, 0);
    var f2 = _Bgr24(64, 48, 1);

    var encoder = ScreenpressoVideoEncoder.Create(_Stream(64, 48, 24));
    Assert.That(encoder.TryEncode(f0, 0, out var p0), Is.True);
    Assert.That(encoder.TryEncode(f1, 1, out var p1), Is.True);
    Assert.That(encoder.TryEncode(f2, 2, out var p2), Is.True);

    Assert.That(p0.IsKeyFrame, Is.True);
    Assert.That(p1.IsKeyFrame, Is.False);
    Assert.That(p1.Data.Length, Is.LessThan(p0.Data.Length));

    var decoder = ScreenpressoVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(p0, out var d0), Is.True);
    Assert.That(decoder.TryDecode(p1, out var d1), Is.True);
    Assert.That(decoder.TryDecode(p2, out var d2), Is.True);

    Assert.That(d0.ToRgb24(), Is.EqualTo(f0.ToRgb24()));
    Assert.That(d1.ToRgb24(), Is.EqualTo(f1.ToRgb24()));
    Assert.That(d2.ToRgb24(), Is.EqualTo(f2.ToRgb24()));
  }

  [Test]
  [Category("Conformance")]
  [TestCase(320, 240, 24)]
  [TestCase(33, 17, 24)]
  [TestCase(1, 1, 24)]
  [TestCase(64, 48, 32)]
  [TestCase(33, 17, 16)]
  public void EncodedSequenceDecodesBitExactInFFmpeg(int width, int height, int bpp) {
    FFmpegOracle.RequireAvailable();

    var frames = new[] {
      _Bgr24(width, height, 0),
      _Bgr24(width, height, 0),
      _Bgr24(width, height, 5),
      _Bgr24(width, height, 19),
    };

    var encoder = ScreenpressoVideoEncoder.Create(_Stream(width, height, bpp));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    Assert.That(packets[1].Data.Length, Is.LessThanOrEqualTo(packets[0].Data.Length));

    var decoder = ScreenpressoVideoDecoder.Create(encoder.DescribeStream());
    var ownDecoded = new List<byte[]>();
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var img), Is.True);
      ownDecoded.Add(img.ToRgb24());
    }

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
    var path = Path.Combine(Path.GetTempPath(), $"spv1-{width}x{height}-{bpp}-{Guid.NewGuid():N}.avi");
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
    var f0 = _Bgr24(320, 240, 0);
    var f1 = _Bgr24(320, 240, 1);
    var encoder = ScreenpressoVideoEncoder.Create(_Stream(320, 240, 24));
    var sw = Stopwatch.StartNew();
    long totalBytes = 0;
    for (var i = 0; i < 20; ++i) {
      encoder.TryEncode(i % 2 == 0 ? f0 : f1, i, out var packet);
      totalBytes += packet.Data.Length;
    }
    sw.Stop();
    TestContext.Out.WriteLine($"SPV1 320x240 x20: {totalBytes} bytes in {sw.ElapsedMilliseconds} ms");
    Assert.That(totalBytes, Is.GreaterThan(0));
  }

  private static MediaStreamInfo _Stream(int width, int height, int bpp) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("SPV1"),
    Handler = CodecTag.FromCharacters("SPV1"),
    Width = width,
    Height = height,
    BitsPerPixel = bpp,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  private static RawImage _Bgr24(int width, int height, int shift) {
    var data = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 3;
      data[at] = (byte)((x * 5 + y * 3 + shift * 17) & 0xFF);
      data[at + 1] = (byte)((x * 2 + y * 7 + shift * 11) & 0xFF);
      data[at + 2] = (byte)(((x / 4 + y / 4 + shift) % 2 == 0 ? 200 : 40));
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = data };
  }
}
