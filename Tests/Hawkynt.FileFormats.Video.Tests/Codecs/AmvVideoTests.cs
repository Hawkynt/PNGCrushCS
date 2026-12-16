using System;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class AmvVideoTests {

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AMV "),
    Width = width, Height = height, FrameRate = new Rational(16, 1),
  };

  [TestCase(16, 16)]
  [TestCase(17, 25)]
  [TestCase(160, 120)]
  [Category("Unit")]
  public void GivenAsymmetricPicture_WhenEncoded_ThenIndependentDecoderRestoresOrientation(int width, int height) {
    var stream = _Stream(width, height);
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      pixels.AsSpan(y * width * 3, width * 3).Fill(y < height / 2 ? (byte)40 : (byte)200);
    var encoder = AmvVideoEncoder.Create(stream);
    Assert.That(encoder.TryEncode(new RawImage {
      Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels,
    }, 7, out var packet), Is.True);
    Assert.Multiple(() => {
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(7));
      Assert.That(packet.Data.Span[..2].ToArray(), Is.EqualTo(new byte[] { 255, 216 }));
      Assert.That(packet.Data.Span[^2..].ToArray(), Is.EqualTo(new byte[] { 255, 217 }));
    });
    for (var i = 2; i < packet.Data.Length - 2; ++i)
      if (packet.Data.Span[i] == 255)
        Assert.That(packet.Data.Span[i + 1], Is.Zero, "Only stuffed FF bytes may occur in the scan.");
    var decoder = AmvVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    var luma = frame.PixelData;
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(width));
      Assert.That(frame.Height, Is.EqualTo(height));
      Assert.That(luma[0], Is.InRange(35, 45));
      Assert.That(luma[width * height - 1], Is.InRange(195, 205));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenInvalidOrEmptyPacket_WhenDecoded_ThenNoFabricatedPicture() {
    var decoder = AmvVideoDecoder.Create(_Stream(16, 16));
    Assert.That(decoder.TryDecode(new CodedPacket(StreamIndex: 0, Data: Array.Empty<byte>()), out _), Is.False);
    foreach (var bytes in new byte[][] { [255], [255, 216, 255, 217], [255, 216, 255, 218, 255, 217], [255, 216, 0] })
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(StreamIndex: 0, Data: bytes), out _));
  }

  [Test]
  [Category("Unit")]
  public void GivenMissingDimensions_WhenCreated_ThenRefused() {
    Assert.Throws<NotSupportedException>(() => AmvVideoDecoder.Create(_Stream(0, 16)));
    Assert.Throws<NotSupportedException>(() => AmvVideoEncoder.Create(_Stream(16, 65536)));
  }
}
