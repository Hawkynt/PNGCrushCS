using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Vp5.Tests;

[TestFixture]
public sealed class Vp5VideoEncoderTests {
  [Test]
  [Category("Unit")]
  public void RegisteredEncoderWritesKeyAndInterPictures() {
    var stream = _Stream(32, 32);
    Assert.That(VideoFormatRegistry.CanEncode(stream), Is.True);
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var decoder = new Vp5Decoder();
    for (var i = 0; i < 13; ++i) {
      var source = _Picture(i % 3);
      Assert.That(encoder.TryEncode(source, i, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.EqualTo(i % 12 == 0));
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(i));
      var actual = decoder.Decode(packet.Data);
      var expected = source.GetPlaneData(0).ToArray();
      var mse = expected.Zip(actual.TopDown(0), static (a,b) => (double)(a-b)*(a-b)).Average();
      Assert.That(mse, Is.LessThanOrEqualTo(255.0 * 255 / Math.Pow(10, 3.5)), $"frame {i}");
    }
  }

  [TestCase(15, 16)]
  [TestCase(16, 17)]
  [TestCase(4096, 16)]
  [Category("Unit")]
  public void UnrepresentableGeometryIsRejected(int width, int height) =>
    Assert.Throws<NotSupportedException>(() => Vp5VideoEncoder.Create(_Stream(width, height)));

  [TestCase(false)]
  [TestCase(true)]
  [Category("Conformance")]
  public void FFmpegDecodesTheSameNativePlanesFromAvi(bool interlaced) {
    FFmpegOracle.RequireAvailable();
    var encoder = Vp5VideoEncoder.Create(_Stream(32, 32), 20, interlaced: interlaced);
    var decoder = new Vp5Decoder();
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    foreach (var i in Enumerable.Range(0, 14)) {
      encoder.TryEncode(interlaced ? _Fields(i % 3) : i < 3 ? _Picture(i % 3) : _Moving(i < 8 ? i - 3 : 4), i, out var packet);
      packets.Add(packet);
      var frame = decoder.Decode(packet.Data);
      for (var plane = 0; plane < 3; ++plane)
        expected.AddRange(frame.TopDown(plane));
    }
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".avi");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (ok, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "yuv420p");
      if (interlaced && FFmpegOracle.SaysItHasNotImplementedThis(detail))
        Assert.Inconclusive(detail);
      Assert.That(ok, Is.True, detail);
      Assert.That(samples, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  /// <summary>
  /// Natural-looking content (FFmpeg's <c>testsrc2</c>, 176x144, 36 pictures, so three key pictures
  /// and moving inter pictures): FFmpeg must decode the encoder's AVI to exactly the planes this
  /// package's decoder produces, and the luma PSNR against the source must stay above the floor the
  /// encoding notes state for the default quantiser.
  /// </summary>
  [Test]
  [Category("Conformance")]
  public void NaturalContentDecodesIdenticallyInFFmpegAtTheStatedQuality() {
    FFmpegOracle.RequireAvailable();
    const int width = 176, height = 144, count = 36, frameBytes = width * height * 3 / 2;
    var directory = Directory.CreateTempSubdirectory("vp5-");
    try {
      var source = Path.Combine(directory.FullName, "source.yuv");
      var start = new System.Diagnostics.ProcessStartInfo(FFmpegOracle.ExecutablePath!) { UseShellExecute = false, RedirectStandardError = true };
      foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", $"testsrc2=s={width}x{height}:r=25",
        "-frames:v", count.ToString(System.Globalization.CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p", "-f", "rawvideo", source })
        start.ArgumentList.Add(argument);
      using (var process = System.Diagnostics.Process.Start(start)!) {
        var diagnostics = process.StandardError.ReadToEnd();
        Assert.That(process.WaitForExit(60_000) && process.ExitCode == 0, Is.True, diagnostics);
      }
      var pictures = File.ReadAllBytes(source);
      Assert.That(pictures, Has.Length.EqualTo(frameBytes * count));

      var encoder = Vp5VideoEncoder.Create(_Stream(width, height));
      var decoder = new Vp5Decoder();
      var packets = new List<CodedPacket>();
      var decoded = new List<byte>();
      double squared = 0;
      for (var i = 0; i < count; ++i) {
        var picture = pictures.AsSpan(i * frameBytes, frameBytes).ToArray();
        Assert.That(encoder.TryEncode(new() { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = picture }, i, out var packet), Is.True);
        packets.Add(packet);
        var frame = decoder.Decode(packet.Data);
        var luma = frame.TopDown(0);
        for (var p = 0; p < width * height; ++p)
          squared += (double)(picture[p] - luma[p]) * (picture[p] - luma[p]);
        for (var plane = 0; plane < 3; ++plane)
          decoded.AddRange(frame.TopDown(plane));
      }
      var psnr = 10 * Math.Log10(255.0 * 255 / (squared / ((double)width * height * count)));
      TestContext.Out.WriteLine($"VP5 q=20 testsrc2 {width}x{height}: luma PSNR {psnr:F2} dB, {packets.Sum(p => p.Data.Length)} bytes");

      var avi = Path.Combine(directory.FullName, "vp5.avi");
      File.WriteAllBytes(avi, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (ok, detail, samples) = FFmpegOracle.TryDecodeUnscaled(avi, "yuv420p");
      Assert.That(ok, Is.True, detail);
      Assert.That(samples, Is.EqualTo(decoded.ToArray()));
      Assert.That(psnr, Is.GreaterThanOrEqualTo(_DEFAULT_QUANTIZER_PSNR_FLOOR));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  // Measured 33.27 dB on testsrc2 176x144 at q=20 (46350 bytes for 36 pictures); the floor leaves about 1 dB of headroom.
  private const double _DEFAULT_QUANTIZER_PSNR_FLOOR = 32;

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VP50"),
    Handler = CodecTag.FromCharacters("VP50"), Width = width, Height = height,
    TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };

  [Test]
  [Category("Unit")]
  public void MovingAndRepeatedPicturesRemainDecodable() {
    var encoder = Vp5VideoEncoder.Create(_Stream(32, 32));
    var decoder = new Vp5Decoder();
    var sizes = new List<int>();
    for (var i = 0; i < 10; ++i) {
      var source = _Moving(Math.Min(i, 5));
      encoder.TryEncode(source, i, out var packet);
      var decoded = decoder.Decode(packet.Data);
      sizes.Add(packet.Data.Length);
      Assert.That(decoded.TopDown(0).Length, Is.EqualTo(1024));
    }
    Assert.That(sizes[^1], Is.LessThan(sizes[0]));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void KeyframeOnlySequenceSupportsFieldCoding(bool interlaced) {
    var encoder = Vp5VideoEncoder.Create(_Stream(32, 32), 63, keyFrameInterval: 1, interlaced: interlaced);
    var decoder = new Vp5Decoder();
    for (var i = 0; i < 3; ++i) {
      var source = interlaced ? _Fields(i) : _Picture(i);
      encoder.TryEncode(source, i, out var packet);
      Assert.That(packet.IsKeyFrame, Is.True);
      var entropy = new Vp5RangeDecoder(packet.Data);
      Assert.That(entropy.ReadFlag(), Is.Zero);
      _ = entropy.ReadFlag();
      Assert.That(entropy.ReadLiteral(6), Is.EqualTo(63));
      _ = entropy.ReadLiteral(8);
      Assert.That(entropy.ReadLiteral(5), Is.EqualTo(5));
      _ = entropy.ReadLiteral(2);
      Assert.That(entropy.ReadFlag(), Is.EqualTo(interlaced ? 1 : 0));
      var frame = decoder.Decode(packet.Data);
      Assert.That(frame.TopDown(0).Zip(source.GetPlaneData(0).ToArray(),
        static (a,b) => Math.Abs(a-b)).Max(), Is.LessThanOrEqualTo(4));
    }
  }

  [Test]
  [Category("Unit")]
  public void AReturnToTheKeyPictureUsesTheGoldenReference() {
    var encoder = Vp5VideoEncoder.Create(_Stream(32, 32));
    var decoder = new Vp5Decoder();
    foreach (var level in new[] { 48, 208, 48 }) {
      var frame = _Flat(32, 32, (byte)level);
      encoder.TryEncode(frame, null, out var packet);
      decoder.Decode(packet.Data);
    }
    Assert.That(decoder.Macroblocks.ToArray().All(m => m.Type == Vp5MacroblockType.InterNoVectorGolden), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void ATranslatedPatternUsesMotionVectors() {
    var encoder = Vp5VideoEncoder.Create(_Stream(32, 32));
    var decoder = new Vp5Decoder();
    for (var step = 0; step < 2; ++step) {
      encoder.TryEncode(_Moving(step), step, out var packet);
      decoder.Decode(packet.Data);
    }
    Assert.That(decoder.Macroblocks.ToArray().Any(m => m.MotionVector != Vp5MotionVector.Zero), Is.True);
  }

  [TestCase(16, 16)]
  [TestCase(4080, 4080, Category = "Slow")]
  [Category("Unit")]
  public void LegalExtremesEncode(int width, int height) {
    var encoder = Vp5VideoEncoder.Create(_Stream(width, height));
    Assert.That(encoder.TryEncode(_Flat(width, height, 128), 0, out var packet), Is.True);
    var entropy = new Vp5RangeDecoder(packet.Data);
    Assert.That(entropy.ReadFlag(), Is.Zero);
    _ = entropy.ReadLiteral(1 + 6 + 8 + 5 + 2 + 1);
    Assert.That(entropy.ReadLiteral(8), Is.EqualTo(height / 16));
    Assert.That(entropy.ReadLiteral(8), Is.EqualTo(width / 16));
  }

  private static RawImage _Flat(int width, int height, byte level) {
    var data = new byte[width * height * 3 / 2];
    data.AsSpan(0, width * height).Fill(level);
    data.AsSpan(width * height).Fill(128);
    return new() { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = data };
  }

  [TestCase(-1)]
  [TestCase(64)]
  [Category("Unit")]
  public void InvalidQuantizerIsRejected(int quantizer) =>
    Assert.Throws<ArgumentOutOfRangeException>(() => Vp5VideoEncoder.Create(_Stream(16, 16), quantizer));

  [TestCase(16, 16)]
  [TestCase(4080, 4080)]
  [Category("Unit")]
  public void LegalGeometryIsAccepted(int width, int height) =>
    Assert.That(Vp5VideoEncoder.Create(_Stream(width, height)).DescribeStream().Width, Is.EqualTo(width));

  [Test]
  [Category("Performance")]
  public void ReportPacketSizeAndThroughput() {
    var encoder = Vp5VideoEncoder.Create(_Stream(32, 32));
    var watch = System.Diagnostics.Stopwatch.StartNew();
    long bytes = 0;
    const int count = 100;
    for (var i = 0; i < count; ++i) {
      encoder.TryEncode(_Moving(i % 8), i, out var packet);
      bytes += packet.Data.Length;
    }
    watch.Stop();
    TestContext.Out.WriteLine($"VP5 q=20: {bytes} bytes, {count / watch.Elapsed.TotalSeconds:F2} frames/s");
  }

  private static RawImage _Fields(int step) {
    var data = new byte[32 * 32 * 3 / 2];
    for (var y = 0; y < 32; ++y)
    for (var x = 0; x < 32; ++x)
      data[y * 32 + x] = (byte)((y % 2 == 0 ? 48 : 176) + x / 8 * 8 + step * 4);
    data.AsSpan(1024).Fill(128);
    return new() { Width = 32, Height = 32, Format = PixelFormat.Yuv420P8, PixelData = data };
  }

  private static RawImage _Moving(int step) {
    var data = new byte[32 * 32 * 3 / 2];
    for (var y = 0; y < 32; ++y)
    for (var x = 0; x < 32; ++x) {
      var shifted = (x - 2 * step + 32) % 32;
      data[y * 32 + x] = (byte)(48 + ((shifted / 4 + y / 4) % 2) * 144);
    }
    data.AsSpan(1024).Fill(128);
    return new() { Width = 32, Height = 32, Format = PixelFormat.Yuv420P8, PixelData = data };
  }

  private static RawImage _Picture(int step) {
    var data = new byte[32 * 32 * 3 / 2];
    for (var y = 0; y < 32; ++y)
    for (var x = 0; x < 32; ++x)
      data[y * 32 + x] = (byte)(64 + (x / 8 + y / 8) * 8 + step * 16);
    data.AsSpan(1024).Fill(128);
    return new() { Width = 32, Height = 32, Format = PixelFormat.Yuv420P8, PixelData = data };
  }
}
