using System;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using FileFormat.Matroska;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
[Category("Unit")]
public sealed class Mvc2VideoDecoderTests {

  internal static MediaStreamInfo Stream(int width, int height, byte[]? extra = null) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("mvc2"),
    Width = width, Height = height, BitsPerPixel = 32,
    FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    CodecPrivateData = extra ?? [],
  };

  [Test]
  public void AllFourBlockFormsAndRowBoundary() {
    byte[] data = [
      0, 8, 0, 8, 0, 4,
      255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255,
      0xD5, 0x80, 10, 20,
      0, 0x81, 0x01, 0x80,
      0, 1, 2, 3, 0, 1, 2, 3, 0xFF, 0xFF,
    ];
    var decoder = VideoFormatRegistry.CreateDecoder(Stream(8, 8));
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Bgra32));
    void Pixel(int x, int y, byte b, byte g, byte r) =>
      Assert.That(frame.PixelData.AsSpan((y * 8 + x) * 4, 4).ToArray(), Is.EqualTo(new byte[] { b, g, r, 255 }));
    Pixel(0, 0, 85, 85, 85);
    Pixel(4, 0, 0, 10, 20);
    Pixel(0, 4, 0, 255, 0);
    Pixel(1, 4, 0, 0, 255);
    Pixel(3, 7, 0, 255, 0);
    Pixel(4, 4, 0, 255, 0);
    Pixel(6, 4, 255, 255, 255);
    Pixel(4, 7, 0, 255, 0);
  }

  [TestCase(true, TestName = "PaletteSolidBlocksCrossRowsAndBottomUpFlipsPixels(FFmpeg marker)")]
  [TestCase(false, TestName = "PaletteSolidBlocksCrossRowsAndBottomUpFlipsPixels(SGI Movie container marker)")]
  public void PaletteSolidBlocksCrossRowsAndBottomUpFlipsPixels(bool terminated) {
    byte[] data = [0, 8, 0, 8, 0, 1, 1, 2, 3, 0, 0x80, 0, 0x80, 0, 0x80, 0xFF];
    var marker = terminated ? "BottomUp\0"u8.ToArray() : "BottomUp"u8.ToArray();
    var decoder = Mvc2VideoDecoder.Create(Stream(8, 8, marker));
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 3, 2, 1, 255 }));
    Assert.That(frame.PixelData.AsSpan(16, 4).ToArray(), Is.EqualTo(new byte[] { 255, 255, 255, 255 }));
    Assert.That(frame.PixelData.AsSpan(7 * 32 + 16, 4).ToArray(), Is.EqualTo(new byte[] { 3, 2, 1, 255 }));
  }

  [Test]
  public void OddDimensionsAreRoundedDownAndEmptyPacketDoesNotProduceFrame() {
    var decoder = Mvc2VideoDecoder.Create(Stream(7, 5));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0, 7, 0, 5, 0, 0, 0xFF }), out var frame), Is.True);
    Assert.That((frame.Width, frame.Height), Is.EqualTo((4, 4)));
    Assert.That(frame.PixelData, Is.All.EqualTo(255));
  }

  [Test]
  public void PaletteCountBeyondAddressableEntriesIsConsumedAndMissingEntriesAreZero() {
    var decoder = Mvc2VideoDecoder.Create(Stream(4, 4));
    var packet = new byte[6 + 129 * 3 + 2];
    packet[1] = packet[3] = 4;
    packet[5] = 129;
    packet[6 + 127 * 3] = 12;
    packet[^2] = 127;
    packet[^1] = 255;
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 0, 0, 12, 255 }));
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0, 4, 0, 4, 0, 0, 1, 0x81 }), out frame), Is.True);
    Assert.That(frame.PixelData, Is.All.Zero);
  }

  [Test]
  public void MalformedDataIsRefused() {
    var decoder = Mvc2VideoDecoder.Create(Stream(4, 4));
    foreach (var tail in new byte[][] { [], [0x80], [0], [0, 0x81, 0], [0, 1, 2, 3] })
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0, 4, 0, 4, 0, 0 }.Concat(tail).ToArray()), out _));
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, new byte[] { 0, 4, 0, 4, 1, 0 }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0, 8, 0, 4, 0, 0, 0xFF }), out _));
  }
}

[TestFixture]
[Category("Unit")]
public sealed class Mvc2VideoEncoderTests {

  [TestCase(4, 4)]
  [TestCase(8, 8)]
  [TestCase(1920, 1080)]
  public void TwoColoursRoundTripAndEveryPacketIsIndependent(int width, int height) {
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < pixels.Length; i += 3) {
      pixels[i] = (byte)((i / 3 % 2) * 255);
      pixels[i + 2] = 17;
    }
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels };
    var encoder = Mvc2VideoEncoder.Create(Mvc2VideoDecoderTests.Stream(width, height));
    Assert.That(encoder.TryEncode(image, 0, out _), Is.True);
    Assert.That(encoder.TryEncode(image, 42, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(42));
    Assert.That(packet.DecodeTimestamp, Is.EqualTo(42));
    var decoder = Mvc2VideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(FastRawImageConverter.Convert(decoded, PixelFormat.Bgr24).PixelData, Is.EqualTo(pixels));
  }

  [TestCase(false)]
  [TestCase(true)]
  public void TheRegistryReadsThePacketFromContainer(bool matroska) {
    var encoder = Mvc2VideoEncoder.Create(Mvc2VideoDecoderTests.Stream(4, 4));
    var image = new RawImage { Width = 4, Height = 4, Format = PixelFormat.Bgr24, PixelData = new byte[48] };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    var file = matroska
      ? VideoIO.Mux<MatroskaWriter>([encoder.DescribeStream()], [packet])
      : VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [packet]);
    var decoded = VideoFormatRegistry.DecodeFrames(file).Single().Image;
    Assert.That(FastRawImageConverter.Convert(decoded, PixelFormat.Bgr24).PixelData, Is.EqualTo(image.PixelData));
  }

  [TestCase(3, 4)]
  [TestCase(7, 8)]
  public void UnalignedInputIsRefused(int width, int height) =>
    Assert.Throws<NotSupportedException>(() => Mvc2VideoEncoder.Create(Mvc2VideoDecoderTests.Stream(width, height)));

  [Test]
  public void HighColourInputIsDeterministic() {
    var pixels = new byte[32 * 32 * 3];
    new Random(1488).NextBytes(pixels);
    var image = new RawImage { Width = 32, Height = 32, Format = PixelFormat.Bgr24, PixelData = pixels };
    var encoder = Mvc2VideoEncoder.Create(Mvc2VideoDecoderTests.Stream(32, 32));
    Assert.That(encoder.TryEncode(image, 0, out var a), Is.True);
    Assert.That(encoder.TryEncode(image, 1, out var b), Is.True);
    Assert.That(b.Data.ToArray(), Is.EqualTo(a.Data.ToArray()));
    Assert.That(a.Data.Length, Is.LessThanOrEqualTo(6 + 128 * 3 + 64 * 10));
    Assert.That(Mvc2VideoDecoder.Create(encoder.DescribeStream()).TryDecode(a, out var frame), Is.True);
    Assert.That(frame.PixelData.Length, Is.EqualTo(32 * 32 * 4));
  }
}
