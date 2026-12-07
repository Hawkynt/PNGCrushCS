using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Codecs.Cscd;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class CscdVideoEncoderTests {

  [Test]
  [Category("Unit")]
  public void EncoderIsRegisteredUnderCamStudioScreenCodec() {
    var entry = VideoFormatRegistry.AllEncoders.FirstOrDefault(e => e.CodecName == "CamStudio Screen Codec");
    Assert.That(entry, Is.Not.Null);
    Assert.That(entry!.Codec, Is.EqualTo(CodecTag.FromCharacters("CSCD")));
    Assert.That(entry.VerifiedBy, Does.Contain(ConformanceOracle.FFmpeg));
  }

  [Test]
  [Category("Unit")]
  public void EightBitAndUnsupportedDepthsAreRefused() {
    Assert.Throws<NotSupportedException>(() => CscdVideoEncoder.Create(_Stream(16, 16, 8)));
    Assert.Throws<NotSupportedException>(() => CscdVideoEncoder.Create(_Stream(16, 16, 12)));
    Assert.Throws<InvalidDataException>(() => CscdVideoEncoder.Create(_Stream(0, 16, 24)));
  }

  [Test]
  [Category("Unit")]
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(3)]
  [TestCase(4)]
  [TestCase(17)]
  [TestCase(4096)]
  [TestCase(65536)]
  public void Lzo1xRoundTripsAcrossSizesAndPatterns(int length) {
    var constant = new byte[length];
    Array.Fill(constant, (byte)0x5A);
    Assert.That(Lzo1x.Decompress(Lzo1x.Compress(constant), length), Is.EqualTo(constant));

    var rng = new Random(length * 31 + 7);
    var random = new byte[length];
    rng.NextBytes(random);
    Assert.That(Lzo1x.Decompress(Lzo1x.Compress(random), length), Is.EqualTo(random));

    var repetitive = new byte[length];
    for (var i = 0; i < length; ++i)
      repetitive[i] = (byte)(i % 13 == 0 ? (i / 13) & 0xFF : i % 7);
    var compressed = Lzo1x.Compress(repetitive);
    Assert.That(Lzo1x.Decompress(compressed, length), Is.EqualTo(repetitive));
  }

  [Test]
  [Category("Conformance")]
  [TestCase(320, 240, 24, CscdCompressionMode.Zlib)]
  [TestCase(320, 240, 24, CscdCompressionMode.Lzo)]
  [TestCase(33, 17, 24, CscdCompressionMode.Zlib)]
  [TestCase(33, 17, 24, CscdCompressionMode.Lzo)]
  [TestCase(1, 1, 24, CscdCompressionMode.Zlib)]
  [TestCase(1, 1, 24, CscdCompressionMode.Lzo)]
  [TestCase(64, 48, 32, CscdCompressionMode.Zlib)]
  [TestCase(64, 48, 32, CscdCompressionMode.Lzo)]
  [TestCase(33, 17, 16, CscdCompressionMode.Zlib)]
  [TestCase(33, 17, 16, CscdCompressionMode.Lzo)]
  public void EncodedSequenceDecodesBitExactInFFmpeg(int width, int height, int bpp, CscdCompressionMode mode) {
    FFmpegOracle.RequireAvailable();

    var frames = new[] {
      _Bgr24(width, height, 0),
      _Bgr24(width, height, 0),
      _Bgr24(width, height, 3),
      _Bgr24(width, height, 11),
    };

    var encoder = CscdVideoEncoder.Create(_Stream(width, height, bpp), mode);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    Assert.That(packets[0].IsKeyFrame, Is.True);
    Assert.That(packets[1].IsKeyFrame, Is.False);
    if (width * height >= 64)
      Assert.That(packets[1].Data.Length, Is.LessThan(packets[0].Data.Length));

    var decoder = CscdVideoDecoder.Create(encoder.DescribeStream());
    var ownDecoded = new List<byte[]>();
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var img), Is.True);
      ownDecoded.Add(img.ToRgb24());
    }

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
    var path = Path.Combine(Path.GetTempPath(), $"cscd-{width}x{height}-{bpp}-{mode}-{Guid.NewGuid():N}.avi");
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
    foreach (var mode in new[] { CscdCompressionMode.Zlib, CscdCompressionMode.Lzo }) {
      var encoder = CscdVideoEncoder.Create(_Stream(320, 240, 24), mode);
      var sw = Stopwatch.StartNew();
      long totalBytes = 0;
      for (var i = 0; i < 20; ++i) {
        encoder.TryEncode(i % 2 == 0 ? f0 : f1, i, out var packet);
        totalBytes += packet.Data.Length;
      }
      sw.Stop();
      TestContext.Out.WriteLine($"CSCD {mode} 320x240 x20: {totalBytes} bytes in {sw.ElapsedMilliseconds} ms");
      Assert.That(totalBytes, Is.GreaterThan(0));
    }
  }

  private static MediaStreamInfo _Stream(int width, int height, int bpp) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("CSCD"),
    Handler = CodecTag.FromCharacters("CSCD"),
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
      data[at] = (byte)((x * 7 + y * 5 + shift * 13) & 0xFF);
      data[at + 1] = (byte)((x * 3 + y * 11 + shift * 19) & 0xFF);
      data[at + 2] = (byte)(((x / 8 + y / 8 + shift) % 2 == 0 ? 220 : 30));
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = data };
  }
}
