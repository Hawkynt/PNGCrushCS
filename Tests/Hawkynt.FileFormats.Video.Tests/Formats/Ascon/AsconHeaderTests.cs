using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Ascon;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ascon;

[TestFixture]
public sealed class AsconHeaderTests {

  [Test]
  [Category("Unit")]
  public void GivenDocumentedAn15Prefix_WhenProbed_ThenBothMagicAndSizeMustMatch() {
    var header = _FileHeader();
    Assert.That(AsconHeader.MatchesSignature(header), Is.True);
    header[0] ^= 1;
    Assert.That(AsconHeader.MatchesSignature(header), Is.Not.True);
    header[0] ^= 1;
    header[4] ^= 1;
    Assert.That(AsconHeader.MatchesSignature(header), Is.Not.True);
    Assert.That(AsconHeader.MatchesSignature(header.AsSpan(0, 7)), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenVersion09_WhenParsed_ThenCountsIndexPointersAndExactRateAreExposed() {
    var header = _FileHeader();
    _U32(header, 20, uint.MaxValue);
    _U32(header, 24, 5);
    _U32(header, 32, 500);
    _U32(header, 36, 600);
    var result = AsconHeader.Parse(header);
    Assert.Multiple(() => {
      Assert.That(result.VideoFrameCount, Is.EqualTo(uint.MaxValue));
      Assert.That(result.AudioChunkCount, Is.EqualTo(5));
      Assert.That(result.VideoIndexOffset, Is.EqualTo(500));
      Assert.That(result.AudioIndexOffset, Is.EqualTo(600));
      Assert.That(result.FrameRate, Is.EqualTo(new Rational(1250, 100)));
      Assert.That(result.TimeBase, Is.EqualTo(new Rational(100, 1250)));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenShortVersionOrZeroRate_WhenParsed_ThenRefuseExplicitly() {
    var header = _FileHeader();
    Assert.Throws<InvalidDataException>(() => AsconHeader.Parse(header.AsSpan(0, 67)));
    header[18] = (byte)'1';
    Assert.Throws<NotSupportedException>(() => AsconHeader.Parse(header));
    header[18] = (byte)'.';
    _U32(header, 60, 0);
    Assert.Throws<InvalidDataException>(() => AsconHeader.Parse(header));
  }

  [TestCase(2, 34, 0, 5)]
  [TestCase(3, 46, 0, 5)]
  [TestCase(4, 46, 5, 5)]
  [TestCase(16, 46, 6, 6)]
  [Category("Unit")]
  public void GivenBild_WhenParsed_ThenModeGeometryAndPlaneSizesAreRetained(int mode, int length, int precision, int expectedPrecision) {
    var bytes = _PictureHeader(mode, length, precision);
    var picture = AsconPictureHeader.Parse(bytes);
    Assert.Multiple(() => {
      Assert.That(picture.Width, Is.EqualTo(320));
      Assert.That(picture.Height, Is.EqualTo(200));
      Assert.That(picture.CompressionMode, Is.EqualTo(mode));
      Assert.That(picture.HeaderLength, Is.EqualTo(length));
      Assert.That(picture.LumaSize, Is.EqualTo(300));
      Assert.That(picture.FirstChromaSize, Is.EqualTo(40));
      Assert.That(picture.SecondChromaSize, Is.EqualTo(50));
      Assert.That(picture.LumaPrecision, Is.EqualTo(expectedPrecision));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenDamagedBild_WhenParsed_ThenRejectBeforeReadingOutsideHeader() {
    var bytes = _PictureHeader(2, 46, 5);
    Assert.Throws<InvalidDataException>(() => AsconPictureHeader.Parse(bytes.AsSpan(0, 53)));
    bytes[53] = 7;
    Assert.Throws<NotSupportedException>(() => AsconPictureHeader.Parse(bytes));
    bytes[53] = 5;
    _U16(bytes, 16, 0);
    Assert.Throws<InvalidDataException>(() => AsconPictureHeader.Parse(bytes));
    _U16(bytes, 16, 320);
    _U32(bytes, 12, uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => AsconPictureHeader.Parse(bytes));
  }

  [Test]
  [Category("Unit")]
  public void GivenSamp_WhenParsed_ThenReadAllThreeRateBytesAndGeometry() {
    var bytes = new byte[23];
    "SAMP"u8.CopyTo(bytes);
    _U32(bytes, 12, 15);
    bytes[16] = 0x56;
    bytes[17] = 0x34;
    bytes[18] = 0x12;
    bytes[19] = 2;
    bytes[20] = 16;
    var audio = AsconAudioHeader.Parse(bytes);
    Assert.Multiple(() => {
      Assert.That(audio.HeaderLength, Is.EqualTo(15));
      Assert.That(audio.SampleRate, Is.EqualTo(0x123456));
      Assert.That(audio.Channels, Is.EqualTo(2));
      Assert.That(audio.BitsPerSample, Is.EqualTo(16));
    });
    Assert.Throws<InvalidDataException>(() => AsconAudioHeader.Parse(bytes.AsSpan(0, 22)));
    bytes[19] = 0;
    Assert.Throws<InvalidDataException>(() => AsconAudioHeader.Parse(bytes));
  }

  [Test]
  [Category("Unit")]
  public void GivenIndex_WhenRead_ThenAbsolutePointersAreBoundedAndTargetTheRightChunk() {
    var bytes = new byte[160];
    "BILD"u8.CopyTo(bytes.AsSpan(68));
    "BILD"u8.CopyTo(bytes.AsSpan(100));
    "BPTR"u8.CopyTo(bytes.AsSpan(132));
    _U32(bytes, 136, 4);
    _U32(bytes, 140, 12);
    _U32(bytes, 144, 2);
    _U32(bytes, 148, 68);
    _U32(bytes, 152, 100);
    Assert.That(AsconIndex.Read(bytes, 132, audio: false), Is.EqualTo(new uint[] { 68, 100 }));
    _U32(bytes, 152, uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => AsconIndex.Read(bytes, 132, audio: false));
    _U32(bytes, 152, 132);
    Assert.Throws<InvalidDataException>(() => AsconIndex.Read(bytes, 132, audio: false));
    _U32(bytes, 144, uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => AsconIndex.Read(bytes, 132, audio: false));
    Assert.Throws<InvalidDataException>(() => AsconIndex.Read(bytes, uint.MaxValue, audio: false));
  }

  [Test]
  [Category("Unit")]
  public void GivenAudioIndex_WhenRead_ThenOnlySampTargetsAreAccepted() {
    var bytes = new byte[120];
    "SAMP"u8.CopyTo(bytes.AsSpan(68));
    "SPTR"u8.CopyTo(bytes.AsSpan(100));
    _U32(bytes, 104, 4);
    _U32(bytes, 108, 12);
    _U32(bytes, 112, 1);
    _U32(bytes, 116, 68);
    Assert.That(AsconIndex.Read(bytes, 100, audio: true), Is.EqualTo(new uint[] { 68 }));
    "BILD"u8.CopyTo(bytes.AsSpan(68));
    Assert.Throws<InvalidDataException>(() => AsconIndex.Read(bytes, 100, audio: true));
  }

  [Test]
  [Category("Unit")]
  public void GivenBoundedPalt_WhenParsed_ThenPaletteAndLookupBytesArePreservedWithoutCopying() {
    var bytes = new byte[784 + 32768];
    "PALT"u8.CopyTo(bytes);
    bytes[16] = 63;
    bytes[783] = 42;
    bytes[784] = 123;
    bytes[^1] = 255;
    var palette = AsconPalette.Parse(bytes);
    Assert.Multiple(() => {
      Assert.That(palette.Palette.Length, Is.EqualTo(768));
      Assert.That(palette.Palette.Span[0], Is.EqualTo(63));
      Assert.That(palette.Palette.Span[^1], Is.EqualTo(42));
      Assert.That(palette.LookupTable.Length, Is.EqualTo(32768));
      Assert.That(palette.LookupTable.Span[0], Is.EqualTo(123));
      Assert.That(palette.LookupTable.Span[^1], Is.EqualTo(255));
    });
    bytes[16] = 17;
    bytes[784] = 19;
    Assert.That(palette.Palette.Span[0], Is.EqualTo(17));
    Assert.That(palette.LookupTable.Span[0], Is.EqualTo(19));
  }

  [Test]
  [Category("Unit")]
  public void GivenShortOrWrongPalt_WhenParsed_ThenRefuseWithoutReadingBeyondChunk() {
    var bytes = new byte[784];
    "PALT"u8.CopyTo(bytes);
    Assert.Throws<InvalidDataException>(() => AsconPalette.Parse(bytes.AsMemory(0, 783)));
    Assert.That(AsconPalette.Parse(bytes).LookupTable.IsEmpty, Is.True);
    bytes[0] ^= 1;
    Assert.Throws<InvalidDataException>(() => AsconPalette.Parse(bytes));
  }

  private static byte[] _FileHeader() {
    var bytes = new byte[68];
    "AN15"u8.CopyTo(bytes);
    _U32(bytes, 4, 64);
    _U32(bytes, 12, 64);
    "V0.9"u8.CopyTo(bytes.AsSpan(16));
    _U32(bytes, 60, 1250);
    return bytes;
  }

  private static byte[] _PictureHeader(int mode, int length, int precision) {
    var bytes = new byte[8 + length];
    "BILD"u8.CopyTo(bytes);
    _U32(bytes, 12, (uint)length);
    _U16(bytes, 16, 320);
    _U16(bytes, 18, 200);
    _U16(bytes, 20, (ushort)mode);
    _U32(bytes, 22, 300);
    _U32(bytes, 26, 40);
    _U32(bytes, 30, 50);
    if (length >= 46)
      bytes[53] = (byte)precision;
    return bytes;
  }

  private static void _U32(byte[] data, int offset, uint value)
    => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);

  private static void _U16(byte[] data, int offset, ushort value)
    => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);
}
