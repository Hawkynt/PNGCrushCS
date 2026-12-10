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
public sealed class VbleVideoEncoderTests {

  [Test]
  [Category("Unit")]
  public void EncoderIsRegisteredUnderVbleLosslessCodec() {
    var entry = VideoFormatRegistry.AllEncoders.FirstOrDefault(e => e.CodecName == "VBLE Lossless Codec");
    Assert.That(entry, Is.Not.Null);
    Assert.That(entry!.Codec, Is.EqualTo(CodecTag.FromCharacters("VBLE")));
    Assert.That(entry.VerifiedBy, Does.Contain(ConformanceOracle.FFmpeg));
  }

  [Test]
  [Category("Unit")]
  public void OddDimensionsAreRefusedByName() {
    Assert.Throws<NotSupportedException>(() => VbleVideoEncoder.Create(_Stream(33, 17)));
    Assert.Throws<NotSupportedException>(() => VbleVideoEncoder.Create(_Stream(1, 1)));
    Assert.Throws<NotSupportedException>(() => VbleVideoEncoder.Create(_Stream(16, 17)));
  }

  [Test]
  [Category("Unit")]
  public void RoundTripMatchesOwnDecoderIncludingExtremeResiduals() {
    var frames = new[] {
      _Yuv420P8(16, 8, static (x, y) => (byte)((x + y) % 2 == 0 ? 0 : 255)),
      _Yuv420P8(16, 8, static (x, y) => (byte)((x * 13 + y * 29) & 0xFF)),
      _Yuv420P8(16, 8, static (_, _) => 128),
    };

    var encoder = VbleVideoEncoder.Create(_Stream(16, 8));
    var decoder = VbleVideoDecoder.Create(encoder.DescribeStream());

    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.PixelData, Is.EqualTo(_ExpectedRgb(frames[i])), $"frame {i}");
    }
  }

  [Test]
  [Category("Conformance")]
  [TestCase(320, 240)]
  [TestCase(64, 48)]
  [TestCase(18, 14)]
  [TestCase(2, 2)]
  public void EncodedStreamDecodesBitExactInFFmpeg(int width, int height) {
    FFmpegOracle.RequireAvailable();

    var frames = new[] {
      _Yuv420P8(width, height, static (x, y) => (byte)((x * 3 + y * 5) & 0xFF)),
      _Yuv420P8(width, height, static (x, y) => (byte)((x + y) % 2 == 0 ? 16 : 235)),
      _Yuv420P8(width, height, static (x, y) => (byte)((x * 37 ^ y * 73) & 0xFF)),
    };

    var encoder = VbleVideoEncoder.Create(_Stream(width, height));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
    var path = Path.Combine(Path.GetTempPath(), $"vble-{width}x{height}-{Guid.NewGuid():N}.avi");
    try {
      File.WriteAllBytes(path, avi);
      var frameBytes = width * height * 3 / 2;
      var (decoded, output, raw) = FFmpegOracle.TryDecodePicturesAs(path, width, height, frames.Length, "yuv420p", frameBytes);
      Assert.That(decoded, Is.True, output);

      var expected = frames.SelectMany(static f => f.PixelData).ToArray();
      Assert.That(raw, Is.EqualTo(expected));
    } finally {
      try { File.Delete(path); } catch { /* best effort */ }
    }
  }

  [Test]
  [Category("Performance")]
  public void MeasureEncodeThroughputAndSize() {
    var source = _Yuv420P8(320, 240, static (x, y) => (byte)((x * 2 + y * 3) & 0xFF));
    var encoder = VbleVideoEncoder.Create(_Stream(320, 240));
    var sw = Stopwatch.StartNew();
    long totalBytes = 0;
    for (var i = 0; i < 30; ++i) {
      encoder.TryEncode(source, i, out var packet);
      totalBytes += packet.Data.Length;
    }
    sw.Stop();
    TestContext.Out.WriteLine($"VBLE 320x240 x30: {totalBytes} bytes in {sw.ElapsedMilliseconds} ms");
    Assert.That(totalBytes, Is.GreaterThan(0));
  }

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("VBLE"),
    Handler = CodecTag.FromCharacters("VBLE"),
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  private static RawImage _Yuv420P8(int width, int height, Func<int, int, byte> sample) {
    var cw = width / 2;
    var ch = height / 2;
    var yLen = width * height;
    var cLen = cw * ch;
    var data = new byte[yLen + 2 * cLen];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      data[y * width + x] = sample(x, y);
    for (var y = 0; y < ch; ++y)
    for (var x = 0; x < cw; ++x) {
      data[yLen + y * cw + x] = sample(x * 2 + 1, y * 2);
      data[yLen + cLen + y * cw + x] = sample(x * 2, y * 2 + 1);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = data };
  }

  private static byte[] _ExpectedRgb(RawImage yuv) {
    var w = yuv.Width;
    var h = yuv.Height;
    var cw = w / 2;
    var ch = h / 2;
    var yLen = w * h;
    var cLen = cw * ch;
    var rgb = new byte[w * h * 3];
    var at = 0;
    for (var row = 0; row < h; ++row)
    for (var col = 0; col < w; ++col) {
      var y = yuv.PixelData[row * w + col] - 16;
      var u = yuv.PixelData[yLen + (row >> 1) * cw + (col >> 1)] - 128;
      var v = yuv.PixelData[yLen + cLen + (row >> 1) * cw + (col >> 1)] - 128;
      rgb[at++] = _Clamp((298 * y + 409 * v + 128) >> 8);
      rgb[at++] = _Clamp((298 * y - 100 * u - 208 * v + 128) >> 8);
      rgb[at++] = _Clamp((298 * y + 516 * u + 128) >> 8);
    }

    return rgb;
  }

  private static byte _Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
}
