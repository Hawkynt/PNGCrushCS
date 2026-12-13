using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class UltiMotionVideoCodecTests {

  private static MediaStreamInfo _Stream(int width = 8, int height = 8) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ULTI"),
    Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
  };

  [Test]
  public void GivenFourSolidQuadrants_WhenDecoded_ThenTheyFollowTheClockwiseOrder() {
    var decoder = UltiMotionVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0x55, 0x15, 0, 1, 2, 3 }), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv410P8));
    Assert.That(frame.PixelData.Take(8), Is.EqualTo(new byte[] { 16, 16, 16, 16, 26, 26, 26, 26 }));
    Assert.That(frame.PixelData.Skip(32).Take(8), Is.EqualTo(new byte[] { 19, 19, 19, 19, 23, 23, 23, 23 }));
    Assert.That(frame.PixelData.Skip(64), Is.EqualTo(new byte[] { 103, 103, 103, 103, 128, 128, 128, 128 }));
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0x74, 1 }), out var repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(frame.PixelData));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(frame.PixelData));
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0x55, 0x55, 63, 63, 63, 63 }), out _), Is.True);
    Assert.That(frame.PixelData[0], Is.EqualTo(16));
  }

  [Test]
  public void GivenCodebookIndexZero_WhenDecoded_ThenFirstGradientUsesItsFourEntries() {
    var decoder = UltiMotionVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0x80, 0x55, 0, 0 }), out var frame), Is.True);
    Assert.That(frame.PixelData.Take(4), Is.EqualTo(new byte[] { 16, 19, 19, 23 }));
  }

  [Test]
  public void GivenBinaryMask_WhenDecoded_ThenBitsSelectLumaInRasterOrder() {
    var decoder = UltiMotionVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0xc0, 0x55, 0x40, 0, 0, 63 }), out var frame), Is.True);
    Assert.That(frame.PixelData.Take(4), Is.EqualTo(new byte[] { 16, 235, 16, 16 }));
  }

  [TestCase(8, 8)]
  [TestCase(160, 120)]
  [TestCase(320, 240)]
  [TestCase(1920, 1080)]
  public void GivenNativePlanes_WhenEncoded_ThenQuantizationIsBoundedAndPacketIsIndependent(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = UltiMotionVideoEncoder.Create(stream);
    var luma = width * height;
    var data = new byte[luma + luma / 8];
    for (var i = 0; i < luma; ++i)
      data[i] = (byte)(16 + i % 220);
    for (var i = luma; i < data.Length; ++i)
      data[i] = (byte)(96 + i % 97);
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv410P8, PixelData = data };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    var decoder = UltiMotionVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    var output = decoded.PixelData;
    Assert.That(output.Length, Is.EqualTo(data.Length));
    Assert.That(Enumerable.Range(0, data.Length).All(i => Math.Abs(output[i] - data[i]) <= (i < luma ? 2 : 3)), Is.True);
    Assert.That(VideoFormatRegistry.CanDecode(encoder.DescribeStream()), Is.True);
  }

  [Test]
  public void GivenTruncatedPacket_WhenDecoded_ThenPreviousPictureIsNotChanged() {
    var decoder = UltiMotionVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, new byte[] { 0x55, 0x55, 1, 2, 3, 4 }), out var first);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0x55, 0x55, 63 }), out _));
    decoder.TryDecode(new(0, new byte[] { 0x73 }), out var repeat);
    Assert.That(repeat.PixelData, Is.EqualTo(first.PixelData));
  }

  [TestCase(7, 8)]
  [TestCase(8, 9)]
  [TestCase(0, 8)]
  public void GivenPartialSuperblocks_WhenCreating_ThenRefuse(int width, int height) {
    Assert.Throws<NotSupportedException>(() => UltiMotionVideoDecoder.Create(_Stream(width, height)));
    Assert.Throws<NotSupportedException>(() => UltiMotionVideoEncoder.Create(_Stream(width, height)));
  }
}
