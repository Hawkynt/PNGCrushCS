using System;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
[Category("Unit")]
public sealed class SunplusJpegVideoTests {
  private static MediaStreamInfo _Stream(int width, int height, string tag = "SP54") => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
    Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };

  [TestCase("SP54")]
  [TestCase("sp5x")]
  public void GivenSunplusTag_RegistryCreatesDecoder(string tag) {
    Assert.That(SunplusJpegVideoDecoder.Accepts(_Stream(16, 16, tag)), Is.True);
    Assert.That(SunplusJpegVideoDecoder.Accepts(_Stream(16, 16, "AMV ")), Is.False);
  }

  [Test]
  public void GivenNeutralMcu_DecodesHeaderlessScan() {
    // Four Y blocks: DC category 0 (00), EOB (1010); two chroma blocks: 00, 00.
    // 001010 repeated four times, then eight zero bits.
    var decoder = SunplusJpegVideoDecoder.Create(_Stream(16, 16));
    var packet = new CodedPacket(0, new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x28, 0xA2, 0x8A, 0x00 });
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.Width, Is.EqualTo(16));
    Assert.That(frame.Height, Is.EqualTo(16));
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    Assert.That(frame.PixelData, Has.Length.EqualTo(384));
    Assert.That(frame.PixelData, Is.All.InRange(127, 129));
    Assert.That(frame.ToRgb24(), Is.All.InRange(127, 129));
  }

  [Test]
  public void GivenEntropyFfAndDifferentPrefixes_ReconstructsFixedTablesAndStuffing() {
    var packet = new byte[16];
    packet[14] = 0xFF;
    packet[15] = 0x34;
    var jpeg = SunplusJpegScan.ToJpeg(packet, 16, 16);
    Assert.That(jpeg[7], Is.EqualTo(13), "luma DC quantization at index 5");
    Assert.That(jpeg[72], Is.EqualTo(14), "chroma DC quantization at index 5");
    Assert.That(jpeg[^5..], Is.EqualTo(new byte[] { 0xFF, 0, 0x34, 0xFF, 0xD9 }));
    Assert.That(SunplusJpegScan.FromJpeg(jpeg), Is.EqualTo(packet));
    packet[3] = 9;
    Assert.That(SunplusJpegScan.ToJpeg(packet, 16, 16), Is.EqualTo(jpeg),
      "FFmpeg does not use prefix bytes as a quality index");
  }

  [Test]
  public void GivenEmptyPacketAndSeek_IndependentPicturesDoNotDependOnEarlierFrames() {
    var stream = _Stream(16, 16);
    var encoder = SunplusJpegVideoEncoder.Create(stream);
    var image = new RawImage {
      Width = 16, Height = 16, Format = PixelFormat.Gray8,
      PixelData = Enumerable.Repeat((byte)64, 256).ToArray(),
    };
    Assert.That(encoder.TryEncode(image, 0, out var first), Is.True);
    image = new RawImage {
      Width = 16, Height = 16, Format = PixelFormat.Gray8,
      PixelData = Enumerable.Repeat((byte)192, 256).ToArray(),
    };
    Assert.That(encoder.TryEncode(image, 2, out var third), Is.True);
    var decoder = SunplusJpegVideoDecoder.Create(stream);
    Assert.That(decoder.TryDecode(first, out _), Is.True);
    Assert.That(decoder.TryDecode(new CodedPacket(0, Array.Empty<byte>(), 1), out _), Is.False);
    Assert.That(decoder.TryDecode(third, out var sequential), Is.True);
    Assert.That(SunplusJpegVideoDecoder.Create(stream).TryDecode(third, out var sought), Is.True);
    Assert.That(sought.PixelData, Is.EqualTo(sequential.PixelData));
    Assert.That(sought.ToRgb24(), Is.All.InRange(188, 196));
  }

  [TestCase(1, 1)]
  [TestCase(19, 17)]
  [TestCase(1920, 1080)]
  public void GivenIndependentPictures_EncodeAndDecodeThroughAvi(int width, int height) {
    var encoder = SunplusJpegVideoEncoder.Create(_Stream(width, height));
    var image = new RawImage {
      Width = width, Height = height, Format = PixelFormat.Rgb24,
      PixelData = Enumerable.Repeat((byte)96, width * height * 3).ToArray(),
    };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.Data.Length, Is.GreaterThan(14));
    var stream = encoder.DescribeStream();
    var avi = AviContainer.FromBytes(VideoIO.Mux<AviWriter>([stream], [packet]));
    var decoded = VideoIO.Decode(AviContainer.ReadPackets(avi), AviContainer.Streams(avi)[0], VideoFormatRegistry.CreateDecoder).Single().Image;
    Assert.That(decoded.Width, Is.EqualTo(width));
    Assert.That(decoded.Height, Is.EqualTo(height));
    Assert.That(decoded.ToRgb24(), Is.All.InRange(92, 100));
  }

  [Test]
  public void GivenInvalidGeometryOrPrefixOnlyPacket_Rejects() {
    Assert.Throws<NotSupportedException>(() => SunplusJpegVideoDecoder.Create(_Stream(0, 16)));
    var decoder = SunplusJpegVideoDecoder.Create(_Stream(16, 16));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, new byte[14]), out _));
    Assert.That(decoder.TryDecode(new CodedPacket(0, Array.Empty<byte>()), out _), Is.False);
  }
}
