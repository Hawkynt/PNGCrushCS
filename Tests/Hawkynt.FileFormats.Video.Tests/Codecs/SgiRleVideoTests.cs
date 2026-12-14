using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class SgiRleVideoTests {
  [Test]
  [Category("Unit")]
  public void RunsWrapRowsAndPreserveChannelOrder() {
    var decoder = SgiRleVideoDecoder.Create(_Stream(3, 3));
    Assert.That(decoder.TryDecode(new(0, new byte[] { 4, 0xE0, 0xC5, 0x18, 7, 0, 0xFF, 0x20 }), out var image), Is.True);
    Assert.Multiple(() => {
      Assert.That(image.Format, Is.EqualTo(PixelFormat.Indexed8));
      Assert.That(image.PixelData, Is.EqualTo(new byte[] { 7, 7, 7, 7, 192, 56, 0, 255, 1 }));
      Assert.That(image.ToRgb24()[..3], Is.EqualTo(new byte[] { 255, 0, 0 }));
      Assert.That(image.PaletteCount, Is.EqualTo(256));
    });
  }

  [Test]
  [Category("Unit")]
  public void EveryPackedPixelSurvivesEncodingAndSeeking() {
    var stream = _Stream(256, 1);
    var decoder = SgiRleVideoDecoder.Create(stream);
    var bytes = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
    var payload = new byte[512];
    for (var i = 0; i < bytes.Length; ++i) {
      payload[2 * i] = 1;
      payload[2 * i + 1] = bytes[i];
    }
    Assert.That(decoder.TryDecode(new(0, payload), out var image), Is.True);
    for (var i = 0; i < 256; ++i)
      Assert.That(image.PixelData[i], Is.EqualTo((byte)(((i & 24) << 3) | ((i & 7) << 3) | (i >> 5))));
    var encoder = SgiRleVideoEncoder.Create(stream);
    Assert.That(encoder.TryEncode(image, 42, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(42));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    Assert.That(SgiRleVideoDecoder.Create(stream).TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(image.PixelData));
    Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<SgiRleVideoDecoder>());
    Assert.That(VideoFormatRegistry.CreateEncoder(stream), Is.InstanceOf<SgiRleVideoEncoder>());
  }

  [TestCase(1, 1)]
  [TestCase(191, 3)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void FlatPicturesRoundTripAsRepeatRuns(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = SgiRleVideoEncoder.Create(stream);
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = new byte[width * height * 3] };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(packet.Data.Length, Is.EqualTo(2 * ((width * height + 190) / 191)));
    Assert.That(SgiRleVideoDecoder.Create(stream).TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(new byte[width * height]));
  }

  [TestCase(new byte[] { 0, 1 })]
  [TestCase(new byte[] { 192, 1 })]
  [TestCase(new byte[] { 4 })]
  [TestCase(new byte[] { 195, 1, 2 })]
  [TestCase(new byte[] { 1, 2 })]
  [Category("Unit")]
  public void MalformedPacketsRefuse(byte[] data) {
    var decoder = SgiRleVideoDecoder.Create(_Stream(2, 2));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, data), out _));
  }

  [Test]
  [Category("Unit")]
  public void FinalRunMayOverhangAndTrailingBytesAreIgnored() {
    var decoder = SgiRleVideoDecoder.Create(_Stream(1, 1));
    Assert.That(decoder.TryDecode(new(0, new byte[] { 191, 0xE0, 0 }), out var image), Is.True);
    Assert.That(image.PixelData, Is.EqualTo(new byte[] { 7 }));
  }

  [Test]
  [Category("Unit")]
  public void CodecIdAliasResolvesBothDirections() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, CodecId = "sgirle",
      Width = 1, Height = 1, BitsPerPixel = 8,
    };
    Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<SgiRleVideoDecoder>());
    Assert.That(VideoFormatRegistry.CreateEncoder(stream), Is.InstanceOf<SgiRleVideoEncoder>());
  }

  [TestCase(0, 1, 8)]
  [TestCase(1, 0, 8)]
  [TestCase(65535, 65535, 8)]
  [TestCase(1, 1, 16)]
  [Category("Unit")]
  public void InvalidGeometryAndDepthAreRefused(int width, int height, int depth) {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("rle1"),
      Width = width, Height = height, BitsPerPixel = depth,
    };
    Assert.Throws<NotSupportedException>(() => SgiRleVideoDecoder.Create(stream));
    Assert.Throws<NotSupportedException>(() => SgiRleVideoEncoder.Create(stream));
  }

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("rle1"),
    Width = width, Height = height, BitsPerPixel = 8,
    TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };
}
