using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class SgaVideoTests {
  private static MediaStreamInfo _Stream(int width = 8, int height = 8) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = SgaVideoEncoder.Codec, Width = width, Height = height, BitsPerPixel = 8,
    TimeBase = new Rational(1, 15),
  };

  [TestCase(0xC1)]
  [TestCase(0xC6)]
  [TestCase(0xC7)]
  [TestCase(0xC8)]
  [TestCase(0xC9)]
  [TestCase(0xCB)]
  [TestCase(0xCD)]
  [TestCase(0xE7)]
  [Category("Unit")]
  public void GivenFrameType_WhenDecoded_ThenTileAndPaletteMatch(int type) {
    var payload = new byte[50];
    Array.Fill(payload, (byte)0x12, 0, 32);
    payload[32 + 1] = 0x02; // red low plane, entry 1
    var prefix = type == 0xC1 ? 0 : type == 0xE7 ? 6 : 4;
    var packet = new byte[12 + prefix + payload.Length];
    packet[0] = (byte)type;
    packet[8] = 4;
    packet[9] = packet[10] = packet[11] = 1;
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), (ushort)(packet.Length - 4));
    if (type == 0xE7) {
      BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(12), 0x8032);
      BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(14), 0x8000);
      BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(16), 0x8000);
    } else if (prefix != 0)
      packet[12] = 0x80;
    payload.CopyTo(packet, 12 + prefix);
    var decoder = SgaVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Indexed8));
    Assert.That(frame.PixelData[0], Is.EqualTo(1));
    Assert.That(frame.PixelData[1], Is.EqualTo(2));
    Assert.That(frame.PixelData[8], Is.EqualTo(type is 0xC8 or 0xC9 or 0xCB or 0xCD or 0xE7 ? 2 : 1));
    Assert.That(frame.Palette![3], Is.EqualTo(36));
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out var repeated), Is.True);
    Assert.That(repeated.PixelData, Is.EqualTo(frame.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void GivenExactIndexedPicture_WhenEncoded_ThenIndicesAndPaletteSurvive() {
    var palette = new byte[96];
    palette[3] = 252;
    palette[16 * 3 + 1] = 72;
    var pixels = new byte[128];
    for (var y = 0; y < 8; ++y) {
      pixels.AsSpan(y * 16, 8).Fill(1);
      pixels.AsSpan(y * 16 + 8, 8).Fill(16);
    }
    var image = new RawImage { Width = 16, Height = 8, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = 32 };
    var encoder = SgaVideoEncoder.Create(_Stream(16, 8));
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    var decoder = SgaVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(pixels));
    Assert.That(decoded.Palette!.AsSpan(0, palette.Length).ToArray(), Is.EqualTo(palette));
  }

  [TestCase(0xC6, 13, 0)]
  [TestCase(0xC7, 13, 1)]
  [TestCase(0xC8, 13, 0)]
  [TestCase(0xC9, 13, 1)]
  [TestCase(0xCB, 12, 1)]
  [TestCase(0xCD, 12, 1)]
  [Category("Unit")]
  public void GivenOverlappingReference_WhenDecoded_ThenCopiesBytes(int type, int shift, int bias) {
    var packet = new byte[12 + 8 + 44];
    packet[0] = (byte)type;
    packet[8] = 4;
    packet[9] = packet[10] = packet[11] = 1;
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), (ushort)(packet.Length - 4));
    packet[12] = 0x60; // literal, backreference, zero terminator
    packet[14] = packet[15] = 0x33;
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(16), (ushort)(((2 - bias) << shift) | 1));
    Array.Fill(packet, (byte)0x33, 20, 26);
    var decoder = VideoFormatRegistry.CreateDecoder(_Stream());
    Assert.That(decoder, Is.InstanceOf<SgaVideoDecoder>());
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo(3));
    packet[16] = 0xFF;
    packet[17] = 0xFF;
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, packet), out _));
  }

  [Test]
  [Category("Unit")]
  public void GivenTileAttributes_WhenDecoded_ThenFlipAndSelectBank() {
    var data = new byte[14 + 32 + 36 + 4];
    data[0] = 0xC1;
    data[8] = 0x84;
    data[9] = 2;
    data[10] = 2;
    data[11] = 1;
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), (ushort)(data.Length - 4));
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12), 1);
    data[14] = 0x12;
    data[14 + 31] = 0x34;
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(82), 1);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(84), 0x3801);
    var decoder = SgaVideoDecoder.Create(_Stream(16, 8));
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.That(frame.PixelData[0], Is.EqualTo(1));
    Assert.That(frame.PixelData[8], Is.EqualTo(20));
    Assert.That(frame.PixelData[9], Is.EqualTo(19));
    Assert.That(frame.PixelData[7 * 16 + 15], Is.EqualTo(17));
  }

  [Test]
  [Category("Unit")]
  public void GivenMixedWidthMap_WhenDecoded_ThenShortEntriesUseSequentialTiles() {
    var data = new byte[14 + 64 + 36 + 4];
    data[0] = 0xC1;
    data[8] = 0xA4;
    data[9] = 2;
    data[10] = 3;
    data[11] = 1;
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), (ushort)(data.Length - 4));
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12), 2);
    data.AsSpan(14, 32).Fill(0x11);
    data.AsSpan(46, 32).Fill(0x22);
    data[114] = 0x80;
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(115), 2);
    data[117] = 0xA0;
    var decoder = SgaVideoDecoder.Create(_Stream(24, 8));
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.That(frame.PixelData[0], Is.EqualTo(1));
    Assert.That(frame.PixelData[8], Is.EqualTo(2));
    Assert.That(frame.PixelData[16], Is.EqualTo(18));
    data[117] |= 1;
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, data), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, data.AsMemory(0, 117)), out _));
  }

  [Test]
  [Category("Unit")]
  public void GivenLargeRepeatedTilePicture_WhenEncoded_ThenRawMapFitsTheChunk() {
    const int width = 1920, height = 1080;
    var pixels = new byte[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        pixels[y * width + x] = (byte)(((x + y) & 7) + ((x / 8 & 1) * 16));
    var image = new RawImage {
      Width = width, Height = height, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = new byte[96], PaletteCount = 32,
    };
    var encoder = SgaVideoEncoder.Create(_Stream(width, height));
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(packet.Data.Span[0], Is.EqualTo(0xC1));
    Assert.That(packet.Data.Length, Is.LessThanOrEqualTo(65539));
    Assert.That(BinaryPrimitives.ReadUInt16BigEndian(packet.Data.Span[12..]), Is.EqualTo(1));
    var decoder = SgaVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void GivenMixedBanksOrNonrepresentableColor_WhenEncoded_ThenReject() {
    var pixels = new byte[64];
    var palette = new byte[96];
    var image = new RawImage {
      Width = 8, Height = 8, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = palette, PaletteCount = 32,
    };
    var encoder = SgaVideoEncoder.Create(_Stream());
    pixels[0] = 16;
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(image, 0, out _));
    pixels[0] = 0;
    palette[0] = 255;
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(image, 0, out _));
  }

  [Test]
  [Category("Unit")]
  public void GivenBlackPadding_WhenEncoded_ThenOnlyRepresentableBanksAreWritten() {
    var palette = new byte[256 * 3];
    palette[3] = 36;
    var pixels = new byte[64];
    Array.Fill(pixels, (byte)1);
    var image = new RawImage {
      Width = 8, Height = 8, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = palette, PaletteCount = 256,
    };
    var encoder = SgaVideoEncoder.Create(_Stream());
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(SgaVideoDecoder.Create(_Stream()).TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(pixels));
    Assert.That(decoded.Palette, Is.EqualTo(palette.AsSpan(0, 192).ToArray()));
    palette[192] = 36;
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(image, 0, out _));
    palette[192] = 0;
    pixels[0] = 64;
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(image, 0, out _));
  }

  [Test]
  [Category("Unit")]
  public void GivenPaletteShrinks_WhenSeeking_ThenEntirePaletteMatchesSequentialDecode() {
    var encoder = SgaVideoEncoder.Create(_Stream());
    var firstPalette = new byte[192];
    firstPalette[63 * 3] = 252;
    var pixels = new byte[64];
    var first = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = firstPalette, PaletteCount = 64 };
    var second = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = new byte[48], PaletteCount = 16 };
    Assert.That(encoder.TryEncode(first, 0, out var a), Is.True);
    Assert.That(encoder.TryEncode(second, 1, out var b), Is.True);
    var sequential = SgaVideoDecoder.Create(_Stream());
    Assert.That(sequential.TryDecode(a, out var firstPicture), Is.True);
    Assert.That(firstPicture.Palette![63 * 3], Is.EqualTo(252));
    Assert.That(sequential.TryDecode(b, out var sequentialPicture), Is.True);
    Assert.That(SgaVideoDecoder.Create(_Stream()).TryDecode(b, out var seekPicture), Is.True);
    Assert.That(b.IsKeyFrame, Is.True);
    Assert.That(sequentialPicture.Palette, Is.EqualTo(seekPicture.Palette));
    Assert.That(seekPicture.Palette, Is.EqualTo(new byte[192]));
  }

  [Test]
  [Category("Unit")]
  public void GivenRepeatingTiles_WhenEncoded_ThenLzssIsSmallerThanRaw() {
    const int width = 64, height = 64;
    var encoder = SgaVideoEncoder.Create(_Stream(width, height));
    var pixels = new byte[width * height];
    Array.Fill(pixels, (byte)3);
    var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = new byte[48], PaletteCount = 16 };
    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(packet.Data.Span[0], Is.EqualTo(0xC6));
    Assert.That(packet.Data.Length, Is.LessThan(12 + 2048 + 72 + 16));
    Assert.That(SgaVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(pixels));
    Assert.That(decoded.Palette, Is.EqualTo(new byte[192]));
  }

  [Test]
  [Category("Unit")]
  public void GivenE7MixedRawAndCompressedSegments_WhenDecoded_ThenConcatenateAndSwap() {
    // Compressed first tile: literal 12 12, followed by a 30-byte overlapping
    // reference with distance one would flatten the pattern, so use distance two.
    var packet = new byte[12 + 6 + 8 + 18];
    packet[0] = 0xE7;
    packet[8] = 4;
    packet[9] = packet[10] = packet[11] = 1;
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), (ushort)(packet.Length - 4));
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(12), 8);
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(14), 0x8000);
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(16), 0x8000);
    packet[18] = 0x60; // literal, backreference, zero-reference terminator
    packet[20] = packet[21] = 0x12;
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(22), 0xE002);
    packet[27] = 0x02; // raw tail: entry 1 red low bit
    var decoder = SgaVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData[0], Is.EqualTo(1));
    Assert.That(frame.PixelData[1], Is.EqualTo(2));
    Assert.That(frame.PixelData[8], Is.EqualTo(2));
    Assert.That(frame.PixelData[9], Is.EqualTo(1));
    Assert.That(frame.Palette![3], Is.EqualTo(36));
  }

  [Test]
  [Category("Unit")]
  public void GivenInvalidData_WhenDecoded_ThenReject() {
    var decoder = SgaVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[12]), out _));
    Assert.Throws<NotSupportedException>(() => SgaVideoEncoder.Create(_Stream(9, 8)));
  }
}
