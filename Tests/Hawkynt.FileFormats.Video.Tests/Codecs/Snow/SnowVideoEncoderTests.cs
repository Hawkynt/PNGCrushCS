using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Snow.Tests;

/// <summary>What the Snow encoder writes and how its own decoder reads it back.</summary>
[TestFixture]
public sealed class SnowVideoEncoderTests {

  private static MediaStreamInfo _Stream(int width = 75, int height = 53, int bitsPerPixel = 12) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = SnowVideoEncoder.Codec,
    Width = width,
    Height = height,
    BitsPerPixel = bitsPerPixel,
    FrameRate = new(25, 1),
    TimeBase = new(1, 25),
  };

  private static List<(RawImage Source, CodedPacket Packet, RawImage Decoded)> _RoundTrip(
    PixelFormat format, SnowEncoderOptions options, int frames = 6, int width = 75, int height = 53) {
    var encoder = SnowVideoEncoder.Create(_Stream(width, height), format, options);
    var decoder = SnowVideoDecoder.Create(encoder.DescribeStream());
    var result = new List<(RawImage, CodedPacket, RawImage)>();
    for (var i = 0; i < frames; ++i) {
      var picture = SnowTestPictures.Moving(width, height, format, i);
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      result.Add((picture, packet, decoded));
    }

    return result;
  }

  [TestCase(PixelFormat.Yuv420P8)]
  [TestCase(PixelFormat.Yuv444P8)]
  [TestCase(PixelFormat.Yuv410P8)]
  [TestCase(PixelFormat.Gray8)]
  [Category("Unit")]
  public void LosslessSnowRoundTripsEverySample(PixelFormat format) {
    foreach (var (source, _, decoded) in _RoundTrip(format, new() { KeyFrameInterval = 4 })) {
      Assert.That(decoded.Format, Is.EqualTo(format));
      Assert.That(decoded.PixelData, Is.EqualTo(source.PixelData));
    }
  }

  /// <summary>Quantised coding stays close to the source: PSNR above 30 dB at the default scale.</summary>
  [TestCase(PixelFormat.Yuv420P8, true)]
  [TestCase(PixelFormat.Yuv420P8, false)]
  [TestCase(PixelFormat.Yuv444P8, true)]
  [TestCase(PixelFormat.Gray8, false)]
  [Category("Unit")]
  public void LossySnowStaysCloseToTheSource(PixelFormat format, bool wavelet97) {
    var frames = _RoundTrip(format, new() { Lossless = false, Wavelet97 = wavelet97, Quality = 2 });
    foreach (var (source, _, decoded) in frames) {
      double error = 0;
      for (var i = 0; i < source.PixelData.Length; ++i) {
        var d = source.PixelData[i] - decoded.PixelData[i];
        error += d * d;
      }

      var psnr = 10 * Math.Log10(255.0 * 255.0 / Math.Max(error / source.PixelData.Length, 1e-9));
      Assert.That(psnr, Is.GreaterThan(30), "PSNR in dB");
    }
  }

  [Test]
  [Category("Unit")]
  public void CoarserQuantisersWriteFewerBytes() {
    int Size(int quality) => _RoundTrip(PixelFormat.Yuv420P8, new() { Lossless = false, Quality = quality })
      .Sum(static f => f.Packet.Data.Length);

    Assert.That(Size(16), Is.LessThan(Size(2)));
    Assert.That(Size(2), Is.LessThan(_RoundTrip(PixelFormat.Yuv420P8, new()).Sum(static f => f.Packet.Data.Length)));
  }

  [Test]
  [Category("Unit")]
  public void KeyframesRecurAtTheChosenInterval() {
    var frames = _RoundTrip(PixelFormat.Yuv420P8, new() { KeyFrameInterval = 3 }, frames: 7);
    Assert.That(frames.Select(static f => f.Packet.IsKeyFrame), Is.EqualTo(new[] { true, false, false, true, false, false, true }));
  }

  /// <summary>
  /// The header values FFmpeg's encoder never varies — another motion filter, the plain diagonal,
  /// a reset of every context each frame, fewer decompositions — still round-trip losslessly.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void TheRareHeaderChoicesRoundTrip() {
    SnowEncoderOptions[] choices = [
      new() { MotionFilter = [-6] },
      new() { MotionFilter = [3, -14], DiagonalMotion = false },
      new() { MotionFilter = [] },
      new() { AlwaysReset = true },
      new() { MaxDecompositions = 2 },
      new() { MotionSearch = false, IntraBlocks = false },
    ];
    foreach (var options in choices)
      foreach (var (source, _, decoded) in _RoundTrip(PixelFormat.Yuv420P8, options))
        Assert.That(decoded.PixelData, Is.EqualTo(source.PixelData), options.ToString());
  }

  [Test]
  [Category("Unit")]
  public void RgbInputIsConvertedToTheCodedLayout() {
    var encoder = SnowVideoEncoder.Create(_Stream(32, 32));
    var rgb = new RawImage { Width = 32, Height = 32, Format = PixelFormat.Rgb24, PixelData = new byte[32 * 32 * 3] };
    Array.Fill(rgb.PixelData, (byte)200);
    Assert.That(encoder.TryEncode(rgb, 0, out var packet), Is.True);
    Assert.That(SnowVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Yuv420P8));
  }

  [TestCase(8, PixelFormat.Gray8)]
  [TestCase(9, PixelFormat.Yuv410P8)]
  [TestCase(12, PixelFormat.Yuv420P8)]
  [TestCase(24, PixelFormat.Yuv444P8)]
  [Category("Unit")]
  public void TheStatedDepthChoosesTheLayout(int bitsPerPixel, PixelFormat format) {
    var encoder = SnowVideoEncoder.Create(_Stream(32, 32, bitsPerPixel));
    var picture = SnowTestPictures.Moving(32, 32, format, 0);
    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(SnowVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.Format, Is.EqualTo(format));
    Assert.That(decoded.PixelData, Is.EqualTo(picture.PixelData));
    Assert.That(encoder.DescribeStream().BitsPerPixel, Is.EqualTo(bitsPerPixel));
  }

  [Test]
  [Category("Unit")]
  public void TheStreamIsDescribedAsSnow() {
    var stream = SnowVideoEncoder.Create(_Stream()).DescribeStream();
    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("SNOW")));
    Assert.That(stream.Handler, Is.EqualTo(CodecTag.FromCharacters("SNOW")));
    Assert.That((stream.Width, stream.Height), Is.EqualTo((75, 53)));
    Assert.That(SnowVideoDecoder.Accepts(stream), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void TheRegistryHandsSnowToThisEncoder()
    => Assert.That(VideoFormatRegistry.CreateEncoder(_Stream()), Is.InstanceOf<SnowVideoEncoder>());

  [Test]
  [Category("Unit")]
  public void UnsupportedRequestsAreRefusedByName() {
    Assert.Throws<NotSupportedException>(() => SnowVideoEncoder.Create(_Stream(), PixelFormat.Yuv422P8, new()));
    Assert.Throws<NotSupportedException>(() => SnowVideoEncoder.Create(new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Audio, Codec = SnowVideoEncoder.Codec, Width = 64, Height = 48 }, PixelFormat.Yuv420P8, new()));
    Assert.Throws<NotSupportedException>(() => SnowVideoEncoder.Create(_Stream(65533, 16)));
    Assert.Throws<NotSupportedException>(() => SnowVideoEncoder.Create(_Stream(100_000, 100_000)));
    Assert.Throws<NotSupportedException>(() => SnowVideoEncoder.Create(_Stream(3, 3)), "too small for one decomposition");
    Assert.Throws<InvalidDataException>(() => SnowVideoEncoder.Create(_Stream(0, 16)));
    Assert.Throws<ArgumentOutOfRangeException>(() => SnowVideoEncoder.Create(_Stream(), PixelFormat.Yuv420P8, new() { Quality = 0 }));
    Assert.Throws<ArgumentOutOfRangeException>(() => SnowVideoEncoder.Create(_Stream(), PixelFormat.Yuv420P8, new() { KeyFrameInterval = 0 }));
    Assert.Throws<ArgumentException>(() => SnowVideoEncoder.Create(_Stream(), PixelFormat.Yuv420P8, new() { MotionFilter = [5] }));
  }

  [Test]
  [Category("Unit")]
  public void APictureOfAnotherSizeIsRefused() {
    var encoder = SnowVideoEncoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => encoder.TryEncode(SnowTestPictures.Moving(64, 48, PixelFormat.Yuv420P8, 0), 0, out _));
  }

  /// <summary>Snow in AVI and Matroska is read back through the registry with the same packets.</summary>
  [Test]
  [Category("Unit")]
  public void SnowSurvivesAviAndMatroska() {
    var encoder = SnowVideoEncoder.Create(_Stream());
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 4; ++i) {
      Assert.That(encoder.TryEncode(SnowTestPictures.Moving(75, 53, PixelFormat.Yuv420P8, i), i, out var packet), Is.True);
      packets.Add(packet);
    }

    foreach (var file in new[] {
      VideoIO.Mux<FileFormat.Avi.AviWriter>([encoder.DescribeStream()], packets),
      VideoIO.Mux<FileFormat.Matroska.MatroskaWriter>([encoder.DescribeStream()], packets),
    }) {
      var stream = VideoFormatRegistry.ReadStreams(file).Single(static s => s.Kind == MediaStreamKind.Video);
      Assert.That(SnowVideoDecoder.Accepts(stream), Is.True, stream.Codec.ToString());
      var read = VideoFormatRegistry.ReadPackets(file).Where(p => p.StreamIndex == stream.Index).Select(static p => p.Data.ToArray()).ToList();
      Assert.That(read, Is.EqualTo(packets.Select(static p => p.Data.ToArray()).ToList()));
    }
  }
}
