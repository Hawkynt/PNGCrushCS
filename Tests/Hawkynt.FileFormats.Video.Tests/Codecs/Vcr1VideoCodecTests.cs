using System;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class Vcr1VideoCodecTests {

  private static MediaStreamInfo _Stream(int width = 8, int height = 4) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("vcr1"),
    Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };

  [Test]
  [Category("Unit")]
  public void GivenDistinctIndicesAndSeeds_WhenDecoded_ThenNativePlanesFollowWireOrder() {
    var data = new byte[56];
    for (var i = 0; i < 16; ++i) {
      data[2 * i] = (byte)i;
      data[2 * i + 1] = 0xff;
    }

    new byte[] {
      250, 10, 20, 30,
      0x43, 201, 0x21, 101, 0x87, 202, 0x65, 102,
      0x65, 0x87, 0x21, 0x43,
      0x65, 0x87, 0x21, 0x43,
      0x65, 0x87, 0x21, 0x43,
    }.CopyTo(data, 32);
    var decoder = VideoFormatRegistry.CreateDecoder(_Stream());
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv410P8));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] {
      250,252,255,3,8,14,21,29,
      10,12,15,19,24,30,37,45,
      20,22,25,29,34,40,47,55,
      30,32,35,39,44,50,57,65,
      101,102,201,202,
    }));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    Assert.That(decoder.TryDecode(new(0, data), out var again), Is.True);
    Assert.That(again.PixelData, Is.EqualTo(frame.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedPacket_WhenDecoded_ThenRejected() {
    var decoder = Vcr1VideoDecoder.Create(_Stream());
    for (var length = 1; length < 56; ++length)
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[length]), out _));
  }

  [Test]
  [Category("Unit")]
  public void GivenIndependentPackets_WhenSeeking_ThenNoPreviousPictureIsRequired() {
    var stream = _Stream();
    var encoder = Vcr1VideoEncoder.Create(stream);
    var first = new RawImage { Width = 8, Height = 4, Format = PixelFormat.Yuv410P8, PixelData = new byte[36] };
    var second = new RawImage { Width = 8, Height = 4, Format = PixelFormat.Yuv410P8, PixelData = Enumerable.Repeat((byte)255, 36).ToArray() };
    Assert.That(encoder.TryEncode(first, 0, out var a), Is.True);
    Assert.That(encoder.TryEncode(second, 2, out var b), Is.True);
    var decoder = Vcr1VideoDecoder.Create(stream);
    Assert.That(decoder.TryDecode(a, out _), Is.True);
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    Assert.That(decoder.TryDecode(b, out var afterDrop), Is.True);
    Assert.That(Vcr1VideoDecoder.Create(stream).TryDecode(b, out var afterSeek), Is.True);
    Assert.That(afterDrop.PixelData, Is.EqualTo(second.PixelData));
    Assert.That(afterSeek.PixelData, Is.EqualTo(afterDrop.PixelData));
  }

  [TestCase(7, 4)]
  [TestCase(8, 3)]
  [TestCase(0, 4)]
  [TestCase(8, -4)]
  [Category("Unit")]
  public void GivenIllegalGeometry_WhenCreated_ThenRejected(int width, int height) {
    Assert.Throws<NotSupportedException>(() => Vcr1VideoDecoder.Create(_Stream(width, height)));
    Assert.Throws<NotSupportedException>(() => Vcr1VideoEncoder.Create(_Stream(width, height)));
  }

  [TestCase(8, 4)]
  [TestCase(32, 12)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void GivenNativeFrames_WhenEncoded_ThenLumaIsBoundedAndChromaExact(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var pixels = new byte[width * height * 9 / 8];
    new Random(1424).NextBytes(pixels);
    var source = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv410P8, PixelData = pixels };
    Assert.That(encoder.TryEncode(source, 42, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(42));
    Assert.That(packet.Data.Length, Is.EqualTo(32 + height + width * height * 5 / 8));
    var decoder = VideoFormatRegistry.CreateDecoder(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    var actual = decoded.PixelData;
    var luma = width * height;
    var maxError = 0;
    for (var i = 0; i < luma; ++i)
      maxError = Math.Max(maxError, Math.Abs(pixels[i] - actual[i]));
    Assert.That(maxError, Is.LessThanOrEqualTo(15));
    Assert.That(actual[luma..], Is.EqualTo(pixels[luma..]));
    if (width > 32)
      return;

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [packet]);
    var roundTrip = VideoFormatRegistry.DecodeFrames(avi).Single().Image;
    Assert.That(roundTrip.PixelData, Is.EqualTo(actual));
  }
}
