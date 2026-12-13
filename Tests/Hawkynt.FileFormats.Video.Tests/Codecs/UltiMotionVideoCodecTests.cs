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
  public void GivenFourSolidQuadrants_WhenDecoded_ThenTheyFollowTheSpecifiedOrder() {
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

  [TestCase(0, "0123012301230123")]
  [TestCase(1, "1233012301230012")]
  [TestCase(2, "1233122301120012")]
  [TestCase(3, "2333122301120001")]
  [TestCase(4, "3333222211110000")]
  [TestCase(5, "3332322121101000")]
  [TestCase(6, "3322321122101100")]
  [TestCase(7, "3321321032102100")]
  [TestCase(8, "3210321032103210")]
  [TestCase(9, "2100321032103321")]
  [TestCase(10, "2100211032213321")]
  [TestCase(11, "1000211032213332")]
  [TestCase(12, "0000111122223333")]
  [TestCase(13, "0001011212232333")]
  [TestCase(14, "0011012211232233")]
  [TestCase(15, "0012012301231233")]
  public void GivenCodebookAngle_WhenDecoded_ThenAllSixteenSamplesMatch(int angle, string pattern) {
    var decoder = UltiMotionVideoDecoder.Create(_Stream());
    // Codebook entry 1 carries 0,1,2,3.
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0x80, 0x55, (byte)(angle << 4), 1 }), out var frame), Is.True);
    byte[] levels = [16, 19, 23, 26];
    var expected = pattern.Select(c => levels[c - '0']);
    var actual = Enumerable.Range(0, 16).Select(i => frame.PixelData[i / 4 * 8 + i % 4]);
    Assert.That(actual, Is.EqualTo(expected));
  }

  [Test]
  public void GivenExplicitFourSamples_WhenDecoded_ThenTheyOccupyTwoByTwoCells() {
    var decoder = UltiMotionVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0x70, 1, 0x80, 0x55, 0, 0x10, 0x83 }), out var frame), Is.True);
    Assert.That(frame.PixelData.Take(4), Is.EqualTo(new byte[] { 16, 16, 19, 19 }));
    Assert.That(frame.PixelData.Skip(16).Take(4), Is.EqualTo(new byte[] { 23, 23, 26, 26 }));
  }

  [Test]
  public void GivenExplicitGradient_WhenDecoded_ThenItsAngleAndFourValuesAreUsed() {
    var decoder = UltiMotionVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0xc0, 0x55, 0xc0, 1, 2, 3 }), out var frame), Is.True);
    Assert.That(frame.PixelData.Take(4), Is.EqualTo(new byte[] { 26, 26, 26, 26 }));
    Assert.That(frame.PixelData.Skip(24).Take(4), Is.EqualTo(new byte[] { 16, 16, 16, 16 }));
  }

  [TestCase(0, "0000000000000000")]
  [TestCase(1, "0111011100010001")]
  [TestCase(2, "1111110011000000")]
  [TestCase(3, "0000000011111111")]
  public void GivenShortGradient_WhenDecoded_ThenItUsesTheSelectedAngle(int selector, string pattern) {
    var decoder = UltiMotionVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0x40, 0x55, (byte)(selector << 6) }), out var frame), Is.True);
    var actual = Enumerable.Range(0, 16).Select(i => frame.PixelData[i / 4 * 8 + i % 4]);
    Assert.That(actual, Is.EqualTo(pattern.Select(c => c == '0' ? (byte)16 : (byte)19)));
  }

  [Test]
  public void GivenOneShotChroma_WhenNextSuperblockIsRead_ThenItReturnsToSharedChroma() {
    var decoder = UltiMotionVideoDecoder.Create(_Stream(16, 8));
    byte[] packet = [0x71, 0x55, 0x05, 0, 0x15, 0, 0x25, 0, 0x35, 0, 0x55, 0x45, 0, 0, 0, 0];
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData.Skip(128).Take(8), Is.EqualTo(new byte[] { 96, 115, 122, 122, 103, 109, 122, 122 }));
  }

  [Test]
  public void GivenSkippedSuperblockAndQuadrants_WhenDecoded_ThenOnlyTheSelectedQuadrantChanges() {
    var decoder = UltiMotionVideoDecoder.Create(_Stream(16, 8));
    byte[] initial = [0x55, 0x55, 0, 0, 0, 0, 0x55, 0x55, 1, 1, 1, 1];
    decoder.TryDecode(new(0, initial), out var first);
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0x74, 1, 0x40, 0x55, 63 }), out var second), Is.True);
    Assert.That(second.PixelData.Take(16), Is.EqualTo(new byte[] { 16, 16, 16, 16, 16, 16, 16, 16, 235, 235, 235, 235, 19, 19, 19, 19 }));
    Assert.That(second.PixelData.Skip(64), Is.EqualTo(first.PixelData.Skip(64)));
  }

  [TestCase(0x75, 0)]
  [TestCase(0x70, 2)]
  [TestCase(0x74, 2)]
  public void GivenInvalidControl_WhenDecoded_ThenItIsRefused(int command, int operand) {
    var decoder = UltiMotionVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { (byte)command, (byte)operand }), out _));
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
