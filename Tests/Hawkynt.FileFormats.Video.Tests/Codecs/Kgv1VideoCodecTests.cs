using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class Kgv1VideoCodecTests {
  private static MediaStreamInfo _Stream(int width = 8, int height = 8) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("kgv1"),
    Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
  };

  [Test]
  public void LiteralAndAllThreeLocalCopyFormsExpandRgb555() {
    var decoder = Kgv1VideoDecoder.Create(_Stream());
    // Red literal, 2 + 3 + 58 pixels copied at distance one.
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0, 0, 0, 0x7c, 0, 0x80, 0, 0xa0, 0, 0xc0, 54 }), out var image), Is.True);
    Assert.That(image.Format, Is.EqualTo(PixelFormat.Rgb24));
    Assert.That(image.PixelData, Is.EqualTo(Enumerable.Range(0, 64).SelectMany(_ => new byte[] { 255, 0, 0 }).ToArray()));
  }

  [Test]
  public void PreviousOffsetIsDefinedOnceAndWrapsAtTheFrameBoundary() {
    var decoder = Kgv1VideoDecoder.Create(_Stream());
    var key = new byte[130];
    for (var i = 0; i < 64; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(key.AsSpan(2 + 2 * i), (ushort)i);
    Assert.That(decoder.TryDecode(new(0, key), out var first), Is.True);
    // Slot 7, offset 3; 3 + 58 + 3 pixels, final source wraps to zero.
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0, 0, 0, 0xfc, 3, 0, 0, 55, 0xfc, 0, 0xfc }), out var second), Is.True);
    Assert.That(second.PixelData, Is.EqualTo(first.PixelData.Skip(9).Concat(first.PixelData.Take(9)).ToArray()));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out var repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(second.PixelData));
  }

  [TestCase(new byte[] { 0 })]
  [TestCase(new byte[] { 0, 0, 0, 0x80 })]
  [TestCase(new byte[] { 0, 0, 0, 0xe0, 0, 0, 0 })]
  [TestCase(new byte[] { 0, 0, 0, 0, 0, 0xc0 })]
  [TestCase(new byte[] { 0, 0, 0, 0, 0, 0xc0, 255 })]
  public void InvalidPacketsAreRefused(byte[] data) {
    var decoder = Kgv1VideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, data), out _));
  }

  [TestCase(8, 8)]
  [TestCase(24, 16)]
  [TestCase(1920, 1080)]
  public void NativeSamplesRoundTripAndKeyFramesCanBeDecodedIndependently(int width, int height) {
    var encoder = VideoFormatRegistry.CreateEncoder(_Stream(width, height));
    var decoder = VideoFormatRegistry.CreateDecoder(encoder.DescribeStream());
    var data = new byte[width * height * 3];
    for (var i = 0; i < data.Length; ++i) {
      var value = i / 3 % 32;
      data[i] = (byte)((value << 3) | (value >> 2));
    }
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = data };
    Assert.That(encoder.TryEncode(image, 0, out var first), Is.True);
    Assert.That(first.IsKeyFrame, Is.True);
    Assert.That(encoder.TryEncode(image, 1, out var second), Is.True);
    Assert.That(second.IsKeyFrame, Is.False);
    Assert.That(second.Data.Length, Is.LessThan(first.Data.Length));
    Assert.That(decoder.TryDecode(first, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(data));
    Assert.That(decoder.TryDecode(second, out decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(data));
    var fresh = VideoFormatRegistry.CreateDecoder(encoder.DescribeStream());
    Assert.That(fresh.TryDecode(first, out decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(data));
  }

  [TestCase(7, 8)]
  [TestCase(8, 9)]
  [TestCase(2056, 8)]
  public void UnrepresentableGeometryIsRefused(int width, int height)
    => Assert.Throws<NotSupportedException>(() => Kgv1VideoEncoder.Create(_Stream(width, height)));

  [Test]
  public void HeaderOverridesContainerGeometryAndEmptyFirstPacketHasNoPicture() {
    var decoder = Kgv1VideoDecoder.Create(_Stream(24, 24));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0, 0, 31, 0, 0, 0xc0, 59 }), out var frame), Is.True);
    Assert.That(frame.Width, Is.EqualTo(8));
    Assert.That(frame.Height, Is.EqualTo(8));
  }
}
