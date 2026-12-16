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

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void LzOverlappingBackReferencesRepeatTheLiteral(bool marker) {
    var decoder = _Decoder(4, 1);
    byte[] data = marker
      ? [0x82, 4, 0, 0, 0, 0x34, 0x12, 0x78, 0x56, 1, 7, 0x11, 0x10]
      : [0x82, 4, 0, 0, 0, 1, 7, 0xEE, 0xF0];
    Assert.That(_Decode(decoder, data, 4, 1).PixelData, Is.EqualTo(new byte[] { 7, 7, 7, 7 }));
  }

  [Test]
  [Category("Unit")]
  public void PartialPaletteAndPaletteOnlyFrameChangeColorsWithoutLosingPixels() {
    var decoder = _Decoder(2, 1);
    var payload = new byte[52];
    payload[0] = 0x12;
    payload[1] = 1;
    payload[2] = 63;
    payload[50] = 1;
    payload[51] = 1;
    var first = _Decode(decoder, payload, 2, 1);
    Assert.That(first.PixelData, Is.EqualTo(new byte[] { 1, 1 }));
    Assert.That(first.Palette![3], Is.EqualTo(252));

    var metadata = new byte[784];
    metadata[16 + 4] = 63;
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty, ContainerPrivateData: metadata), out var second), Is.True);
    Assert.That(second.PixelData, Is.EqualTo(first.PixelData));
    Assert.That(second.Palette![3], Is.Zero);
    Assert.That(second.Palette[4], Is.EqualTo(252));
    Assert.That(first.Palette[3], Is.EqualTo(252), "Earlier returned frames own their palette.");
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
