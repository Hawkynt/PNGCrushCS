using System;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class Aura2VideoTests {
  private static MediaStreamInfo _Stream(int width = 4, int height = 2) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AUR2"),
    Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
  };

  [Test]
  [Category("Unit")]
  public void PacketTableWrapsAndPredictorsResetEachRow() {
    var decoder = Aura2VideoDecoder.Create(_Stream());
    var data = new byte[56];
    data[17] = 20;
    data[18] = unchecked((byte)-32);
    data[19] = 5;
    new byte[] { 0xFF, 0x81, 0x12, 0x23, 0x21, 0x32, 0x31, 0x13 }.CopyTo(data, 48);
    Assert.That(decoder.TryDecode(new(0, data), out var image), Is.True);
    Assert.That(image.Format, Is.EqualTo(PixelFormat.Yuv422P8));
    Assert.That(image.PixelData, Is.EqualTo(new byte[] {
      240, 4, 228, 233, 16, 240, 4, 9, 240, 4, 32, 37, 128, 96, 48, 68,
    }));
    data[17] = 0;
    Assert.That(decoder.TryDecode(new(0, data), out var next), Is.True);
    Assert.That(next.PixelData[1], Is.EqualTo(240));
    Assert.That(image.PixelData[1], Is.EqualTo(4));
  }

  [Test]
  [Category("Unit")]
  public void AllDeltaNibblesAreReadFromTheMiddleTable() {
    var decoder = Aura2VideoDecoder.Create(_Stream(20, 1));
    var packet = new byte[68];
    packet.AsSpan(0, 16).Fill(0xFF);
    packet.AsSpan(32, 16).Fill(0xFF);
    for (var i = 0; i < 16; ++i)
      packet[16 + i] = unchecked((byte)(i - 8));
    for (var i = 1; i < 20; ++i)
      packet[48 + i] = (byte)((i - 1) & 15);

    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData[..20], Is.EqualTo(new byte[] {
      0, 248, 241, 235, 230, 226, 223, 221, 220, 220,
      221, 223, 226, 230, 235, 241, 248, 240, 233, 227,
    }));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    Assert.That(decoder.TryDecode(new(0, packet), out var afterDrop), Is.True);
    Assert.That(afterDrop.PixelData, Is.EqualTo(frame.PixelData));
  }

  [TestCase(0, 1)]
  [TestCase(4, 0)]
  [TestCase(4, -1)]
  [TestCase(1073741820, 1)]
  [Category("Unit")]
  public void ImpossibleManagedFrameSizesAreRefused(int width, int height) {
    Assert.Throws<NotSupportedException>(() => Aura2VideoDecoder.Create(_Stream(width, height)));
    Assert.Throws<NotSupportedException>(() => Aura2VideoEncoder.Create(_Stream(width, height)));
  }

  [TestCase(1)]
  [TestCase(2)]
  [TestCase(5)]
  [Category("Unit")]
  public void InvalidWidthIsRefused(int width) {
    Assert.Throws<NotSupportedException>(() => Aura2VideoDecoder.Create(_Stream(width)));
    Assert.Throws<NotSupportedException>(() => Aura2VideoEncoder.Create(_Stream(width)));
  }

  [TestCase(1)]
  [TestCase(47)]
  [TestCase(55)]
  [TestCase(57)]
  [Category("Unit")]
  public void IncorrectPacketLengthIsRefused(int length) {
    var decoder = Aura2VideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[length]), out _));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
  }

  [TestCase(4, 1)]
  [TestCase(12, 5)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void NativeSamplesRoundTripWithinFifteen(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var pixels = new byte[width * height * 2];
    new Random(1426).NextBytes(pixels);
    Assert.That(encoder.TryEncode(new RawImage {
      Width = width, Height = height, Format = PixelFormat.Yuv422P8, PixelData = pixels,
    }, 3, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(3));
    var decoder = VideoFormatRegistry.CreateDecoder(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var image), Is.True);
    var actual = image.PixelData;
    Assert.That(actual.Length, Is.EqualTo(pixels.Length));
    for (var i = 0; i < pixels.Length; ++i)
      if (Math.Abs(pixels[i] - actual[i]) > 15)
        Assert.Fail($"Sample {i}: {pixels[i]} became {actual[i]}.");
  }

  [TestCase("Salma Hayek in Ugly Betty.avi")]
  [TestCase("family guy raiders of the lost ark parody.avi")]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void PublishedCorpusMatchesFFmpeg(string name) {
    var root = Environment.GetEnvironmentVariable("AUR2_SAMPLES");
    if (string.IsNullOrWhiteSpace(root))
      Assert.Inconclusive("Set AUR2_SAMPLES to the directory containing the two AVI files from samples.ffmpeg.org/V-codecs/AUR2/.");
    var path = Path.Combine(root!, name);
    if (!File.Exists(path))
      Assert.Inconclusive($"Missing corpus file: {path}");
    Hawkynt.FileFormats.Video.Tests.FFmpegOracle.RequireAvailable();
    var file = new FileInfo(path);
    var frames = VideoFormatRegistry.DecodeFrames(file).Select(f => f.Image).ToArray();
    Assert.That(frames, Is.Not.Empty);
    var width = frames[0].Width;
    var height = frames[0].Height;
    var bytes = checked(width * height * 2);
    var (decoded, detail, expected) = Hawkynt.FileFormats.Video.Tests.FFmpegOracle.TryDecodePicturesAs(
      path, width, height, frames.Length, "yuv422p", bytes);
    Assert.That(decoded, Is.True, detail);
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(frames[i].Format, Is.EqualTo(PixelFormat.Yuv422P8));
      Assert.That(frames[i].PixelData.AsSpan().SequenceEqual(expected.AsSpan(i * bytes, bytes)), Is.True,
        $"{name}: frame {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void GridSamplesSurviveAviAndSeek() {
    var encoder = Aura2VideoEncoder.Create(_Stream());
    byte[] pixels = [0, 240, 16, 128, 32, 48, 64, 80, 16, 32, 48, 64, 128, 112, 96, 80];
    var packets = Enumerable.Range(0, 2).Select(i => {
      var data = pixels.Select(p => unchecked((byte)(p + i * 16))).ToArray();
      Assert.That(encoder.TryEncode(new RawImage {
        Width = 4, Height = 2, Format = PixelFormat.Yuv422P8, PixelData = data,
      }, i, out var packet), Is.True);
      return packet;
    }).ToArray();
    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
    var frames = VideoFormatRegistry.DecodeFrames(avi).Select(f => f.Image).ToArray();
    Assert.That(frames.Length, Is.EqualTo(2));
    Assert.That(frames[0].PixelData, Is.EqualTo(pixels));
    var fresh = Aura2VideoDecoder.Create(encoder.DescribeStream());
    Assert.That(fresh.TryDecode(packets[1], out var sought), Is.True);
    Assert.That(sought.PixelData, Is.EqualTo(frames[1].PixelData));
  }
}
