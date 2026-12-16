using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class ArrirawVideoDecoderTests {
  [TestCase("ARRI")]
  [TestCase("AR12")]
  [Category("Unit")]
  public void LegacyContainerStreamDecodesThroughTheRegistry(string tag) {
    var stream = _Stream("ARRIRAW", 12, tag);
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    byte[] data = [0x78, 0x56, 0x34, 0x12, 0xF0, 0xDE, 0xBC, 0x9A, 0x01, 0xF0, 0xFF, 0x00];
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.That(frame.CfaInfo, Is.EqualTo(new RawCfaInfo(RawCfaPattern.Grbg, 12)));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 0x56, 4, 0x23, 1, 0xBC, 0xA, 0x89, 7, 0, 0, 0xEF, 0xD, 1, 0, 0xFF, 0xF }));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Array.Empty<byte>()), out _));
  }

  [Test]
  [Category("Unit")]
  public void UnknownPackingOrDepthIsNotGuessed() {
    Assert.That(ArrirawVideoDecoder.Accepts(_Stream("unknown", 12)), Is.False);
    Assert.That(ArrirawVideoDecoder.Accepts(_Stream("ARRIRAW", 13)), Is.False);
    Assert.That(ArrirawVideoDecoder.Accepts(_Stream("ARRIRAW", 12, "AH12")), Is.False);
    Assert.That(ArrirawVideoDecoder.Accepts(_Stream("ARRIRAW HDE", 12, "AR12")), Is.False);
    Assert.That(ArrirawVideoEncoder.Accepts(_Stream("ARRIRAW HDE", 12, "AH12")), Is.False);
    Assert.Throws<NotSupportedException>(() => ArrirawVideoDecoder.Create(_Stream("ARRIRAW", 13)));
  }

  private static MediaStreamInfo _Stream(string id, int precision, string tag = "ARRI") => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag), CodecId = id,
    Width = 4, Height = 2, BitsPerPixel = precision,
  };
}
