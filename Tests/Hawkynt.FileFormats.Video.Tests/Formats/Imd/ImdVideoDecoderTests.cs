using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace FileFormat.Imd.Tests;

[TestFixture]
public sealed class ImdVideoDecoderTests {
  [Test]
  [Category("Unit")]
  public void RawThenSparseThenRepeatPreserveTheCanvas() {
    var decoder = _Decoder(4, 1);
    Assert.That(_Decode(decoder, [2, 1, 2, 3, 4], 4, 1).PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
    Assert.That(_Decode(decoder, [1, 0, 0x81, 8, 9, 0], 4, 1).PixelData, Is.EqualTo(new byte[] { 1, 8, 9, 4 }));
    Assert.That(_Decode(decoder, [], 4, 1).PixelData, Is.EqualTo(new byte[] { 1, 8, 9, 4 }));
  }

  [Test]
  [Category("Unit")]
  public void ScaledPicturesReplicateSourcePixels() {
    var horizontal = _Decoder(8, 1);
    Assert.That(_Decode(horizontal, [0x42, 3, 5], 8, 1).PixelData, Is.EqualTo(new byte[] { 3, 3, 3, 3, 5, 5, 5, 5 }));
    var vertical = _Decoder(2, 3);
    Assert.That(_Decode(vertical, [0x22, 1, 2, 3, 4], 2, 3).PixelData, Is.EqualTo(new byte[] { 1, 2, 1, 2, 3, 4 }));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void BothLzInitializationsDecodeLiteralFrames(bool marker) {
    var decoder = _Decoder(2, 1);
    byte[] data = marker ? [0x82, 2, 0, 0, 0, 0x34, 0x12, 0x78, 0x56, 3, 7, 9] : [0x82, 2, 0, 0, 0, 3, 7, 9];
    Assert.That(_Decode(decoder, data, 2, 1).PixelData, Is.EqualTo(new byte[] { 7, 9 }));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedLiteralRunFails() {
    var decoder = _Decoder(4, 1);
    Assert.Throws<InvalidDataException>(() => _Decode(decoder, [1, 0x83, 1], 4, 1));
  }

  private static ImdVideoDecoder _Decoder(int width, int height) {
    var header = new byte[786];
    return ImdVideoDecoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("IMD "),
      Width = width, Height = height, CodecPrivateData = header,
    });
  }

  private static RawImage _Decode(ImdVideoDecoder decoder, byte[] payload, int width, int height) {
    var rectangle = new byte[16];
    BinaryPrimitives.WriteInt32LittleEndian(rectangle.AsSpan(8), width);
    BinaryPrimitives.WriteInt32LittleEndian(rectangle.AsSpan(12), height);
    Assert.That(decoder.TryDecode(new(0, payload, ContainerPrivateData: rectangle), out var frame), Is.True);
    return frame;
  }
}
