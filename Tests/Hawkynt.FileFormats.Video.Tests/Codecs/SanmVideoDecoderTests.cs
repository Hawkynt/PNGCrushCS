using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class SanmVideoDecoderTests {

  internal static MediaStreamInfo Stream(int width = 8, int height = 8, byte[]? extra = null) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("sanm"),
    Width = width,
    Height = height,
    BitsPerPixel = extra == null ? 16 : 8,
    CodecPrivateData = extra ?? [],
    TimeBase = new Rational(1, 15),
  };

  internal static byte[] Bl16(int width, int height, byte mode, byte[] payload, ushort sequence = 0, byte rotation = 0) {
    var data = new byte[560 + payload.Length];
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), width);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), height);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(16), sequence);
    data[18] = mode;
    data[19] = rotation;
    payload.CopyTo(data, 560);
    return data;
  }

  [TestCase(8, 8)]
  [TestCase(9, 11)]
  [TestCase(800, 600)]
  [Category("Unit")]
  public void RawBl16PreservesNativeWords(int width, int height) {
    var pixels = new byte[width * height * 2];
    new Random(1312).NextBytes(pixels);
    var decoder = SanmVideoDecoder.Create(Stream(width, height));
    Assert.That(decoder.TryDecode(new(0, Bl16(width, height, 0, pixels)), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgb565));
    Assert.That(frame.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void ReferenceRotationAndEmptyRepeatPreservePicture() {
    var pixels = new byte[128];
    Array.Fill(pixels, (byte)0xA5);
    var decoder = SanmVideoDecoder.Create(Stream());
    Assert.That(decoder.TryDecode(new(0, Bl16(8, 8, 0, pixels, rotation: 1)), out _), Is.True);
    Assert.That(decoder.TryDecode(new(0, Bl16(8, 8, 3, [], sequence: 1)), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(pixels));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void ByteRleAndCodebookDecodeNativeWords() {
    var decoder = SanmVideoDecoder.Create(Stream());
    var rle = Bl16(8, 8, 5, [255, 0xA5]);
    BinaryPrimitives.WriteInt32LittleEndian(rle.AsSpan(36), 128);
    Assert.That(decoder.TryDecode(new(0, rle), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo((byte)0xA5));

    var indexed = Bl16(8, 8, 8, [127, 7]);
    BinaryPrimitives.WriteUInt16LittleEndian(indexed.AsSpan(40 + 7 * 2), 0x1234);
    Assert.That(decoder.TryDecode(new(0, indexed), out frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 0x34, 0x12, 0x34, 0x12 }));
  }

  [Test]
  [Category("Unit")]
  public void FobjScanlineAndPalettePreserveIndices() {
    var extra = new byte[1026];
    extra[0] = 2;
    extra[2 + 5 * 4 + 2] = 0xAB;
    var decoder = SanmVideoDecoder.Create(Stream(2, 2, extra));
    // FOBJ 3, origin (0,0), size 2x2, literal row [5,0], repeated row [7,7].
    byte[] packet = [
      70, 79, 66, 74, 0, 0, 0, 23,
      3, 0, 0, 0, 0, 0, 2, 0, 2, 0, 0, 0, 0, 0,
      3, 0, 2, 5, 0, 2, 0, 3, 7,
    ];
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Indexed8));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 5, 0, 7, 7 }));
    Assert.That(frame.Palette![15], Is.EqualTo(0xAB));
  }

  [Test]
  [Category("Unit")]
  public void Bl16RecursiveBlocksAndMotionUseReferenceBuffers() {
    var decoder = SanmVideoDecoder.Create(Stream());
    byte[] code = [0xFF, 0xFE, 0x34, 0x12, 0xF9, 0xFA, 0xFB];
    var data = Bl16(8, 8, 2, code, rotation: 1);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(24), 0x1111);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26), 0x2222);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28), 0x3333);
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(0)), Is.EqualTo(0x1234));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(8)), Is.EqualTo(0x1111));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(64)), Is.EqualTo(0x2222));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(72)), Is.EqualTo(0x3333));
    Assert.That(decoder.TryDecode(new(0, Bl16(8, 8, 2, [0], sequence: 1)), out var next), Is.True);
    Assert.That(next.PixelData, Is.EqualTo(frame.PixelData));
  }

  [TestCase(1)]
  [TestCase(7)]
  [Category("Unit")]
  public void QuarterResolutionBl16InterpolatesHorizontalAndVerticalColors(int mode) {
    var payload = new byte[mode == 1 ? 32 : 16];
    for (var i = 0; i < 16; ++i) {
      if (mode == 1)
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(i * 2), 0xF800);
      else
        payload[i] = 4;
    }
    var data = Bl16(9, 8, (byte)mode, payload);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(48), 0xF800);
    var decoder = SanmVideoDecoder.Create(Stream(9, 8));
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(18)), Is.EqualTo(0xF800));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(36)), Is.EqualTo(0xF800));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedDataAndOversizedRunsAreRejected() {
    var decoder = SanmVideoDecoder.Create(Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[559]), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Bl16(8, 8, 0, new byte[127])), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Bl16(8, 8, 8, [255, 0])), out _));
  }
}
