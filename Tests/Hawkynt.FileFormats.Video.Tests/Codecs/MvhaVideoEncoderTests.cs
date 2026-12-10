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
public sealed class MvhaVideoEncoderTests {

  [Test]
  [Category("Unit")]
  public void EncoderIsRegisteredUnderMidiVidArchiveCodec() {
    var entry = VideoFormatRegistry.AllEncoders.FirstOrDefault(e => e.CodecName == "MidiVid Archive Codec");
    Assert.That(entry, Is.Not.Null);
    Assert.That(entry!.Codec, Is.EqualTo(CodecTag.FromCharacters("MVHA")));
    Assert.That(entry.VerifiedBy, Does.Contain(ConformanceOracle.FFmpeg));
  }

  [Test]
  [Category("Unit")]
  public void OddWidthIsRefusedByName() {
    Assert.Throws<NotSupportedException>(() => MvhaVideoEncoder.Create(_Stream(33, 17)));
    Assert.Throws<NotSupportedException>(() => MvhaVideoEncoder.Create(_Stream(1, 1)));
  }

  [Test]
  [Category("Unit")]
  [TestCase(MvhaCompressionMode.Zlib)]
  [TestCase(MvhaCompressionMode.Huffman)]
  [TestCase(MvhaCompressionMode.Auto)]
  public void AllCompressionModesRoundTripThroughOwnDecoder(MvhaCompressionMode mode) {
    var frames = new[] {
      _ConstantYuv422P8(16, 8, 0),   // single-symbol residual plane
      _ConstantYuv422P8(16, 8, 128), // two-symbol residual plane
      _PatternYuv422P8(16, 8, 19),   // multi-symbol residuals
    };

    var encoder = MvhaVideoEncoder.Create(_Stream(16, 8), mode);
    var decoder = MvhaVideoDecoder.Create(encoder.DescribeStream());

    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.PixelData, Is.EqualTo(_ExpectedRgb(frames[i])), $"mode={mode}, frame={i}");
    }
  }

  [Test]
  [Category("Conformance")]
  [TestCase(320, 240, MvhaCompressionMode.Zlib)]
  [TestCase(320, 240, MvhaCompressionMode.Huffman)]
  [TestCase(64, 48, MvhaCompressionMode.Auto)]
  [TestCase(16, 17, MvhaCompressionMode.Zlib)]
  [TestCase(16, 17, MvhaCompressionMode.Huffman)]
  [TestCase(2, 2, MvhaCompressionMode.Huffman)]
  public void EncodedStreamDecodesBitExactInFFmpeg(int width, int height, MvhaCompressionMode mode) {
    FFmpegOracle.RequireAvailable();

    var frames = new[] {
      _ConstantYuv422P8(width, height, 0),
      _PatternYuv422P8(width, height, 3),
      _PatternYuv422P8(width, height, 17),
    };

    var encoder = MvhaVideoEncoder.Create(_Stream(width, height), mode);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
    var path = Path.Combine(Path.GetTempPath(), $"mvha-{width}x{height}-{mode}-{Guid.NewGuid():N}.avi");
    try {
      File.WriteAllBytes(path, avi);
      var frameBytes = width * height * 2;
      var (decoded, output, raw) = FFmpegOracle.TryDecodePicturesAs(path, width, height, frames.Length, "yuv422p", frameBytes);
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
    var source = _PatternYuv422P8(320, 240, 5);
    var encoder = MvhaVideoEncoder.Create(_Stream(320, 240), MvhaCompressionMode.Auto);
    var sw = Stopwatch.StartNew();
    long totalBytes = 0;
    for (var i = 0; i < 20; ++i) {
      encoder.TryEncode(source, i, out var packet);
      totalBytes += packet.Data.Length;
    }
    sw.Stop();
    TestContext.Out.WriteLine($"MVHA Auto 320x240 x20: {totalBytes} bytes in {sw.ElapsedMilliseconds} ms");
    Assert.That(totalBytes, Is.GreaterThan(0));
  }

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("MVHA"),
    Handler = CodecTag.FromCharacters("MVHA"),
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  private static RawImage _ConstantYuv422P8(int width, int height, byte value) {
    var data = new byte[width * height * 2];
    Array.Fill(data, value);
    return new() { Width = width, Height = height, Format = PixelFormat.Yuv422P8, PixelData = data };
  }

  private static RawImage _PatternYuv422P8(int width, int height, int seed) {
    var cw = width / 2;
    var yLen = width * height;
    var cLen = cw * height;
    var data = new byte[yLen + 2 * cLen];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      data[y * width + x] = (byte)((x * 7 + y * 11 + seed * 29) & 0xFF);
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < cw; ++x) {
      data[yLen + y * cw + x] = (byte)((x * 13 + y * 5 + seed * 17) & 0xFF);
      data[yLen + cLen + y * cw + x] = (byte)((x * 19 + y * 3 + seed * 23) & 0xFF);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Yuv422P8, PixelData = data };
  }

  private static byte[] _ExpectedRgb(RawImage yuv) {
    var w = yuv.Width;
    var h = yuv.Height;
    var cw = w / 2;
    var yLen = w * h;
    var cLen = cw * h;
    var rgb = new byte[w * h * 3];
    var at = 0;
    for (var row = 0; row < h; ++row)
    for (var col = 0; col < w; ++col) {
      var y = yuv.PixelData[row * w + col] - 16;
      var u = yuv.PixelData[yLen + row * cw + (col >> 1)] - 128;
      var v = yuv.PixelData[yLen + cLen + row * cw + (col >> 1)] - 128;
      rgb[at++] = _Clamp((298 * y + 409 * v + 128) >> 8);
      rgb[at++] = _Clamp((298 * y - 100 * u - 208 * v + 128) >> 8);
      rgb[at++] = _Clamp((298 * y + 516 * u + 128) >> 8);
    }

    return rgb;
  }

  private static byte _Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
}
