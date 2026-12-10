using System;
using System.Buffers.Binary;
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
public sealed class M101VideoEncoderTests {

  [Test]
  [Category("Unit")]
  public void EncoderIsRegisteredUnderMatroxUncompressedSd() {
    var entry = VideoFormatRegistry.AllEncoders.FirstOrDefault(e => e.CodecName == "Matrox Uncompressed SD");
    Assert.That(entry, Is.Not.Null);
    Assert.That(entry!.Codec, Is.EqualTo(CodecTag.FromCharacters("M101")));
    Assert.That(entry.VerifiedBy, Does.Contain(ConformanceOracle.FFmpeg));
  }

  [Test]
  [Category("Unit")]
  public void OddWidthAndInvalidDepthAreRefused() {
    Assert.Throws<NotSupportedException>(() => M101VideoEncoder.Create(_Stream(33, 17)));
    Assert.Throws<NotSupportedException>(() => M101VideoEncoder.Create(_Stream(16, 16), 12));
    Assert.Throws<NotSupportedException>(() => M101VideoEncoder.Create(_Stream(16, 17), 8, fieldFlags: 1));
    Assert.Throws<InvalidDataException>(() => M101VideoEncoder.Create(_Stream(0, 16)));
  }

  [Test]
  [Category("Unit")]
  public void EightBitProgressiveRoundTripsExactlyThroughOwnDecoder() {
    var source = _Yuv422P8(16, 8, seed: 11);
    var encoder = M101VideoEncoder.Create(_Stream(16, 8), bitsPerSample: 8, fieldFlags: 3);
    Assert.That(encoder.TryEncode(source, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);

    var decoder = M101VideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(_ExpectedRgb8(source)));
  }

  [Test]
  [Category("Unit")]
  public void TenBitProgressiveRoundTripsExactlyThroughOwnDecoder() {
    var source = _Yuv422P10(34, 8, seed: 29);
    var encoder = M101VideoEncoder.Create(_Stream(34, 8), bitsPerSample: 10, fieldFlags: 3);
    Assert.That(encoder.TryEncode(source, 0, out var packet), Is.True);

    var decoder = M101VideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(_ExpectedRgb10(source)));
  }

  [Test]
  [Category("Unit")]
  public void InterlacedFieldOrdersRoundTripThroughOwnDecoder() {
    foreach (var flags in new byte[] { 0, 1 }) {
      var source = _Yuv422P8(16, 8, seed: 40 + flags);
      var encoder = M101VideoEncoder.Create(_Stream(16, 8), bitsPerSample: 8, fieldFlags: flags);
      Assert.That(encoder.TryEncode(source, 0, out var packet), Is.True);

      var decoder = M101VideoDecoder.Create(encoder.DescribeStream());
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.PixelData, Is.EqualTo(_ExpectedRgb8(source)), $"fieldFlags={flags}");
    }
  }

  [Test]
  [Category("Conformance")]
  [TestCase(720, 486, 8, (byte)3)]
  [TestCase(720, 576, 8, (byte)3)]
  [TestCase(720, 486, 10, (byte)3)]
  [TestCase(720, 576, 10, (byte)3)]
  [TestCase(64, 48, 8, (byte)1)]
  [TestCase(64, 48, 8, (byte)0)]
  [TestCase(64, 48, 10, (byte)1)]
  [TestCase(2, 2, 8, (byte)3)]
  public void EncodedStreamDecodesBitExactInFFmpeg(int width, int height, int bits, byte fieldFlags) {
    FFmpegOracle.RequireAvailable();

    var frames = bits == 8
      ? new[] { _Yuv422P8(width, height, 1), _Yuv422P8(width, height, 2), _Yuv422P8(width, height, 3) }
      : new[] { _Yuv422P10(width, height, 1), _Yuv422P10(width, height, 2), _Yuv422P10(width, height, 3) };

    var encoder = M101VideoEncoder.Create(_Stream(width, height), bits, fieldFlags);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
    var path = Path.Combine(Path.GetTempPath(), $"m101-{width}x{height}-{bits}-{fieldFlags}-{Guid.NewGuid():N}.avi");
    try {
      File.WriteAllBytes(path, avi);
      var pixFmt = bits == 8 ? "yuv422p" : "yuv422p10le";
      var frameBytes = bits == 8 ? width * height * 2 : width * height * 4;
      var (decoded, output, raw) = FFmpegOracle.TryDecodePicturesAs(path, width, height, frames.Length, pixFmt, frameBytes);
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
    var source = _Yuv422P8(720, 486, seed: 7);
    var encoder = M101VideoEncoder.Create(_Stream(720, 486), bitsPerSample: 8);
    var sw = Stopwatch.StartNew();
    long totalBytes = 0;
    for (var i = 0; i < 30; ++i) {
      encoder.TryEncode(source, i, out var packet);
      totalBytes += packet.Data.Length;
    }
    sw.Stop();
    TestContext.Out.WriteLine($"M101 8-bit 720x486 x30: {totalBytes} bytes in {sw.ElapsedMilliseconds} ms");
    Assert.That(totalBytes, Is.EqualTo(30L * 720 * 486 * 2));
  }

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("M101"),
    Handler = CodecTag.FromCharacters("M101"),
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  private static RawImage _Yuv422P8(int width, int height, int seed) {
    var cw = width / 2;
    var yLen = width * height;
    var cLen = cw * height;
    var data = new byte[yLen + 2 * cLen];
    for (var row = 0; row < height; ++row)
    for (var col = 0; col < width; ++col)
      data[row * width + col] = (byte)(16 + (row * 17 + col * 7 + seed * 31) % 220);
    for (var row = 0; row < height; ++row)
    for (var col = 0; col < cw; ++col) {
      data[yLen + row * cw + col] = (byte)(16 + (row * 13 + col * 19 + seed * 23) % 225);
      data[yLen + cLen + row * cw + col] = (byte)(16 + (row * 29 + col * 11 + seed * 17) % 225);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Yuv422P8, PixelData = data };
  }

  private static RawImage _Yuv422P10(int width, int height, int seed) {
    var cw = width / 2;
    var ySamples = width * height;
    var cSamples = cw * height;
    var data = new byte[(ySamples + 2 * cSamples) * 2];
    for (var i = 0; i < ySamples; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), (ushort)(64 + (i * 19 + seed * 101) % 877));
    for (var i = 0; i < cSamples; ++i) {
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan((ySamples + i) * 2), (ushort)(64 + (i * 23 + seed * 73) % 897));
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan((ySamples + cSamples + i) * 2), (ushort)(64 + (i * 37 + seed * 59) % 897));
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Yuv422P10, PixelData = data };
  }

  private static byte[] _ExpectedRgb8(RawImage yuv) {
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

  private static byte[] _ExpectedRgb10(RawImage yuv) {
    var w = yuv.Width;
    var h = yuv.Height;
    var cw = w / 2;
    var ySamples = w * h;
    var cSamples = cw * h;
    var rgb = new byte[w * h * 3];
    var at = 0;
    for (var row = 0; row < h; ++row)
    for (var col = 0; col < w; ++col) {
      var y = BinaryPrimitives.ReadUInt16LittleEndian(yuv.PixelData.AsSpan((row * w + col) * 2)) - 64;
      var u = BinaryPrimitives.ReadUInt16LittleEndian(yuv.PixelData.AsSpan((ySamples + row * cw + (col >> 1)) * 2)) - 512;
      var v = BinaryPrimitives.ReadUInt16LittleEndian(yuv.PixelData.AsSpan((ySamples + cSamples + row * cw + (col >> 1)) * 2)) - 512;
      rgb[at++] = _Clamp((298 * y + 409 * v + 512) >> 10);
      rgb[at++] = _Clamp((298 * y - 100 * u - 208 * v + 512) >> 10);
      rgb[at++] = _Clamp((298 * y + 516 * u + 512) >> 10);
    }

    return rgb;
  }

  private static byte _Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
}
