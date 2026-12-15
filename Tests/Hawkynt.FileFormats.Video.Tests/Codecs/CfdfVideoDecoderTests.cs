using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class CfdfVideoDecoderTests {

  [Test]
  [Category("Unit")]
  public void D5LiteralAndPredictedRowsRetainReferencePixelsAndUseFramePalette() {
    var stream = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("CFD5"), Width = 4, Height = 2 };
    var decoder = CfdfVideoDecoder.Create(stream);
    // Literal row, then a predicted row: two from above, two filled with colour 7.
    Assert.That(decoder.TryDecode(new(0, _Frame([4, 1, 2, 3, 4, 20, 19, 22, 7]), IsKeyFrame: true), out var first), Is.True);
    Assert.That(first.PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4, 1, 2, 7, 7 }));
    Assert.That(first.Palette![3], Is.EqualTo(0x33));
    Assert.That(first.Palette![4], Is.EqualTo(0x22));
    Assert.That(first.Palette![5], Is.EqualTo(0x11));
    Assert.That(decoder.TryDecode(new(0, _Frame([40, 56])), out var second), Is.True);
    Assert.That(second.PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4, 1, 2, 3, 4 }));
    Assert.That(first.PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4, 1, 2, 7, 7 }));
  }

  [Test]
  [Category("Unit")]
  public void D5DeltaRunAndMalformedRowAreHandled() {
    var stream = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("CFD5"), Width = 4, Height = 2 };
    var decoder = CfdfVideoDecoder.Create(stream);
    // Four-pixel row delta: unchanged, +1, -1, unchanged => 1 011 010 1.
    Assert.That(decoder.TryDecode(new(0, _Frame([4, 10, 20, 30, 40, 20, 33, 0xb5]), IsKeyFrame: true), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 10, 20, 30, 40, 10, 21, 29, 40 }));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Frame([4, 1])), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Frame([20, 46, 1])), out _));
  }

  [Test]
  [Category("Unit")]
  public void V4BlitsOnlyDirtyRectangleAndRetainsPalette() {
    var palette = new byte[2048];
    palette[8 + 3] = 123;
    var stream = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("CFDF"), Width = 4, Height = 1, CodecPrivateData = palette };
    var decoder = CfdfVideoDecoder.Create(stream);
    var rectangle = new byte[16];
    BinaryPrimitives.WriteUInt16LittleEndian(rectangle.AsSpan(2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(rectangle.AsSpan(4), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(rectangle.AsSpan(6), 3);
    BinaryPrimitives.WriteUInt16LittleEndian(rectangle.AsSpan(8), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(rectangle.AsSpan(10), 1);
    Assert.That(decoder.TryDecode(new(0, new byte[] { 1, 0, 4, 0, 4, 1, 1, 1, 1 },
      IsKeyFrame: true, ContainerPrivateData: rectangle), out var image), Is.True);
    Assert.That(image.PixelData, Is.EqualTo(new byte[] { 0, 1, 1, 0 }));
    Assert.That(image.Palette![3], Is.EqualTo(123));
  }

  [Test]
  [Category("Unit")]
  public void V4WindowResizePreservesScreenOutsidePlacedDirtyRectangle() {
    var stream = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("CFDF"), Width = 6, Height = 1, CodecPrivateData = new byte[2048] };
    var decoder = CfdfVideoDecoder.Create(stream);
    byte[] firstRect = [0, 0, 0, 0, 1, 0, 4, 0, 4, 0, 1, 0, 2, 0, 0, 0];
    byte[] secondRect = [0, 0, 0, 0, 1, 0, 2, 0, 2, 0, 1, 0, 0, 0, 0, 0];
    Assert.That(decoder.TryDecode(new(0, new byte[] { 1, 0, 4, 0, 4, 1, 2, 3, 4 },
      IsKeyFrame: true, ContainerPrivateData: firstRect), out var first), Is.True);
    Assert.That(first.PixelData, Is.EqualTo(new byte[] { 0, 0, 1, 2, 3, 4 }));
    Assert.That(decoder.TryDecode(new(0, new byte[] { 1, 0, 2, 0, 4, 5, 6 },
      ContainerPrivateData: secondRect), out var second), Is.True);
    Assert.That(second.PixelData, Is.EqualTo(new byte[] { 5, 6, 1, 2, 3, 4 }));
  }

  private static byte[] _Frame(byte[] pixels) {
    var data = new byte[0x428 + pixels.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(data, 0x50000);
    "PETS"u8.CopyTo(data.AsSpan(4));
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x20), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x22), 4);
    data[0x2c] = 0x11;
    data[0x2d] = 0x22;
    data[0x2e] = 0x33;
    pixels.CopyTo(data, 0x428);
    return data;
  }
}
