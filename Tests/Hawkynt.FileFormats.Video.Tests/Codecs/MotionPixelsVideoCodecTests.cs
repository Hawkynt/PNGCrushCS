using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class MotionPixelsVideoCodecTests {

  private static MediaStreamInfo _Stream(int width, int height, string tag = "MVI1") => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
    Width = width, Height = height, BitsPerPixel = 16, CodecPrivateData = new byte[] { 5, 0 },
  };

  private static byte[] _Packet(params (int Value, int Bits)[] fields) {
    var bits = new List<int>();
    foreach (var (value, count) in fields)
      for (var i = count - 1; i >= 0; --i)
        bits.Add((value >> i) & 1);
    var result = new byte[(bits.Count + 31) / 32 * 4];
    for (var i = 0; i < bits.Count; ++i)
      result[(i / 32) * 4 + 3 - (i % 32) / 8] |= (byte)(bits[i] << (7 - i % 8));
    return result;
  }

  [TestCase("MVI1")]
  [TestCase("MVI2")]
  [Category("Unit")]
  public void GivenFillWhenDecodedThenRgb555IsExpanded(string tag) {
    var stream = _Stream(2, 1, tag);
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
    var decoder = MotionPixelsVideoDecoder.Create(stream);
    // One small rectangle, offset zero, width two, height one, pure red, no deltas.
    var packet = _Packet((0, 12), (1, 12), (0, 2), (1, 4), (0, 4), (0x7C00, 15), (0, 4));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 255, 0, 0, 255, 0, 0 }));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out var repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(frame.PixelData));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0 }), out _));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(frame.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void GivenNewTreeWhenDecodedThenPreviousTreeIsNotUsed() {
    var decoder = MotionPixelsVideoDecoder.Create(_Stream(2, 1));
    var single = _Packet((0, 12), (0, 12), (1, 4), (0, 15), (8, 4), (1, 18));
    var two = _Packet((0, 12), (0, 12), (2, 4), (0, 15), (1, 4),
      (9, 4), (7, 4), (4, 3), (1, 18), (1, 1));
    Assert.That(decoder.TryDecode(new(0, single), out var first), Is.True);
    Assert.That(first.PixelData, Is.EqualTo(new byte[] { 0, 0, 0, 8, 8, 8 }));
    Assert.That(decoder.TryDecode(new(0, two), out var second), Is.True);
    Assert.That(second.PixelData, Is.EqualTo(new byte[] { 0, 0, 0, 16, 16, 16 }));
  }

  [TestCase(1, 1)]
  [TestCase(3, 5)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void GivenRgbWhenEncodedThenFrameIsIndependentlyDecodable(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = MotionPixelsVideoEncoder.Create(stream);
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < pixels.Length; i += 3) {
      pixels[i] = 255;
      pixels[i + 1] = 66;
      pixels[i + 2] = 0;
    }
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    var decoder = MotionPixelsVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void GivenDensePictureWhenEncodedThenRectangleCountDoesNotOverflow() {
    const int width = 129, height = 129;
    var encoder = MotionPixelsVideoEncoder.Create(_Stream(width, height));
    var pixels = new byte[width * height * 3];
    new Random(1467).NextBytes(pixels);
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(MotionPixelsVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData.Length, Is.EqualTo(pixels.Length));
  }
}
