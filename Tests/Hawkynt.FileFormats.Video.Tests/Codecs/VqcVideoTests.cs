using System;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class VqcVideoTests {
  [TestCase("VQC1", 0)]
  [TestCase("VQC2", 1)]
  [Category("Unit")]
  public void NeutralVectorsDecodeToNeutralPlanes(string tag, int variant) {
    var decoder = VqcVideoDecoder.Create(_Stream(tag));
    // Six groups, each two zero literal bytes followed by the two-bit terminator.
    var data = new byte[] { 10, 0, (byte)variant, 0, 0, 0, 0,
      0, 0, 128, 0, 32, 0, 8, 0, 2, 0, 0, 128, 0, 32 };
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
      Assert.That(frame.PixelData, Has.Length.EqualTo(192));
      Assert.That(frame.PixelData, Is.All.EqualTo((byte)128));
    });
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, data[..^2]), out _));
    data[0] = 8;
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, data), out _));
  }

  [TestCase("VQC1")]
  [TestCase("VQC2")]
  [Category("Unit")]
  public void NeutralAndFlatPicturesRoundTripAsIndependentKeyFrames(string tag) {
    var encoder = VqcVideoEncoder.Create(_Stream(tag));
    var stream = encoder.DescribeStream();
    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters(tag)));
    foreach (var value in new byte[] { 128, 100, 160 }) {
      var picture = new RawImage { Width = 32, Height = 4, Format = PixelFormat.Yuv420P8,
        PixelData = Enumerable.Repeat(value, 192).ToArray() };
      Assert.That(encoder.TryEncode(picture, 42, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(42));
      var decoder = VqcVideoDecoder.Create(stream);
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      Assert.That(frame.PixelData, Is.All.EqualTo(value));
    }
  }

  [TestCase(16, 4)]
  [TestCase(32, 3)]
  [TestCase(33, 4)]
  [Category("Unit")]
  public void UnsupportedGeometryIsRefused(int width, int height) {
    var stream = _Stream("VQC1", width, height);
    Assert.Throws<NotSupportedException>(() => VqcVideoDecoder.Create(stream));
    Assert.Throws<NotSupportedException>(() => VqcVideoEncoder.Create(stream));
  }

  [Test]
  [Category("Unit")]
  public void SeedScaleAndLowPassCoefficientsAreAppliedToBothRows() {
    // All four low-pass indices in the first group are 1, 1, 0, 0.
    // Seed exponent 1 doubles the unit scale; the first pixel is 128 + 4.
    var data = new byte[] { 10, 0, 0, 0, 0, 0, 8,
      1, 1, 128, 0, 32, 0, 8, 0, 2, 0, 0, 128, 0, 32 };
    var decoder = VqcVideoDecoder.Create(_Stream("VQC1"));
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.PixelData[0], Is.EqualTo(132));
      Assert.That(frame.PixelData[32], Is.EqualTo(132));
      Assert.That(frame.PixelData[64], Is.EqualTo(128));
    });
  }

  [Test]
  [Category("Unit")]
  public void LargeNeutralFrameRoundTripsAndTruncatedSourceRefuses() {
    const int width = 1920, height = 1080;
    var stream = _Stream("VQC2", width, height);
    var encoder = VqcVideoEncoder.Create(stream);
    var pixels = new byte[width * height * 3 / 2];
    Array.Fill(pixels, (byte)128);
    var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels };
    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(VqcVideoDecoder.Create(stream).TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.PixelData.AsSpan().SequenceEqual(pixels), Is.True);
    var incomplete = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = [128] };
    Assert.Throws<InvalidDataException>(() => encoder.TryEncode(incomplete, 0, out _));
  }

  [Test]
  [Category("Unit")]
  public void NonzeroGammaAndContrastRefuseByName() {
    var decoder = VqcVideoDecoder.Create(_Stream("VQC1"));
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, new byte[] { 26, 0, 0, 0, 0, 0, 0 }), out _));
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, new byte[] { 10, 0, 2, 0, 0, 0, 0 }), out _));
  }

  private static MediaStreamInfo _Stream(string tag, int width = 32, int height = 4) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag), Width = width, Height = height,
    TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };
}
