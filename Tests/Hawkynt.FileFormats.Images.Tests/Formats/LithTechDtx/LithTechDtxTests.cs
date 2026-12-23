using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.LithTechDtx.Tests;

[TestFixture]
public sealed class LithTechDtxTests {

  // Laid out by hand from the engine's DtxHeader (runtime/shared/src/dtxmgr.h).
  private static byte[] _Header(int version, int width, int height, int mips, byte bpp, uint flags = 8, int sections = 0) {
    var header = new byte[version == -2 ? 36 : 164];
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), version);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (ushort)height);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), (ushort)mips);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), (ushort)sections);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), flags);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), 0x1234);
    header[24] = 2; // texture group
    header[26] = bpp;
    BinaryPrimitives.WriteSingleLittleEndian(header.AsSpan(30), 0.5f);
    BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(34), -45);
    return header;
  }

  private static byte[] _Bgra32(int width, int height, int mips, byte bpp = 3) {
    var pixels = Enumerable.Range(0, mips).Sum(l => (width >> l) * (height >> l) * 4);
    var payload = new byte[pixels];
    for (var i = 0; i < payload.Length; ++i)
      payload[i] = (byte)(i * 7 + 3);
    return [.. _Header(-5, width, height, mips, bpp), .. payload];
  }

  [Test]
  [Category("Unit")]
  public void Header_IsParsed() {
    var file = LithTechDtxReader.FromSpan(_Bgra32(4, 2, 2));
    Assert.Multiple(() => {
      Assert.That(file.Version, Is.EqualTo(-5));
      Assert.That((file.Width, file.Height, file.MipMapCount), Is.EqualTo((4, 2, 2)));
      Assert.That(file.Flags, Is.EqualTo(8u));
      Assert.That(file.UserFlags, Is.EqualTo(0x1234u));
      Assert.That(file.TextureGroup, Is.EqualTo(2));
      Assert.That(file.DetailTextureScale, Is.EqualTo(1.5f), "stored less one");
      Assert.That(file.DetailTextureAngle, Is.EqualTo(-45));
      Assert.That(file.PixelFormat, Is.EqualTo(LithTechDtxPixelFormat.Bgra32));
    });
  }

  [TestCase((byte)3)]
  [TestCase((byte)0)]
  [Category("Unit")]
  public void Bgra32_IsStoredBlueFirst(byte bpp) {
    var bytes = _Bgra32(4, 2, 2, bpp);
    var raw = LithTechDtxFile.ToRawImage(LithTechDtxReader.FromSpan(bytes));
    Assert.That(raw.Format, Is.EqualTo(PixelFormat.Bgra32));
    Assert.That(raw.PixelData, Is.EqualTo(bytes[164..(164 + 32)]));
  }

  [Test]
  [Category("Unit")]
  public void Dxt1_IsDecoded() {
    // One 4x4 block: colour 0 pure red (RGB565 F800), colour 1 pure blue, first row index 1, rest 0.
    byte[] block = [0x00, 0xF8, 0x1F, 0x00, 0x55, 0x00, 0x00, 0x00];
    var raw = LithTechDtxFile.ToRawImage(LithTechDtxReader.FromSpan([.. _Header(-5, 4, 4, 1, 4), .. block]));
    var rgba = raw.ToRgba32();
    Assert.That(rgba[..4], Is.EqualTo(new byte[] { 0, 0, 255, 255 }));
    Assert.That(rgba[(4 * 4 * 1)..(4 * 4 * 1 + 4)], Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void Version2_IsPalettizedWhateverTheFormatByte() {
    // LithTech 1.0: 36-byte header, 8-byte palette header, 256 entries of (unused, R, G, B), indices.
    var palette = new byte[8 + 1024];
    palette[8 + 5 * 4] = 0xFF;
    palette[8 + 5 * 4 + 1] = 10;
    palette[8 + 5 * 4 + 2] = 20;
    palette[8 + 5 * 4 + 3] = 30;
    byte[] indices = [5, 0, 5, 0, /* mip 1 */ 5];
    var file = LithTechDtxReader.FromSpan([.. _Header(-2, 2, 2, 2, 0x88), .. palette, .. indices]);
    var raw = LithTechDtxFile.ToRawImage(file);
    Assert.That(file.PixelFormat, Is.EqualTo(LithTechDtxPixelFormat.Palettized8));
    Assert.That(file.CommandString, Is.Empty);
    Assert.That(raw.PixelData, Is.EqualTo(new byte[] { 5, 0, 5, 0 }));
    Assert.That(raw.Palette![15..18], Is.EqualTo(new byte[] { 10, 20, 30 }));
  }

  [Test]
  [Category("Unit")]
  public void Palettized32_ReadsPaletteFromItsSection() {
    byte[] indices = [1, 2, 3, 1, /* mip */ 2];
    var palette = new byte[1024];
    BinaryPrimitives.WriteUInt32LittleEndian(palette.AsSpan(4), 0x80112233);
    var file = LithTechDtxReader.FromSpan([.. _Header(-5, 2, 2, 2, 7, sections: 1), .. indices, .. new byte[32], .. palette]);
    var raw = LithTechDtxFile.ToRawImage(file);
    Assert.That(raw.Palette![3..6], Is.EqualTo(new byte[] { 0x11, 0x22, 0x33 }));
    Assert.That(raw.AlphaTable![1], Is.EqualTo(0x80));
  }

  [Test]
  [Category("Unit")]
  public void CubeMap_HasSixFacesAfterASectionHeader() {
    const int face = 2 * 2 * 4 + 1 * 1 * 4;
    var payload = new byte[6 * face + 32];
    for (var f = 0; f < 6; ++f)
      payload.AsSpan(f * face + (f > 0 ? 32 : 0), face).Fill((byte)(f + 1));
    var file = LithTechDtxReader.FromSpan([.. _Header(-5, 2, 2, 2, 3, flags: 8 | (1 << 10)), .. payload]);
    Assert.That(LithTechDtxFile.ImageCount(file), Is.EqualTo(6));
    for (var f = 0; f < 6; ++f)
      Assert.That(LithTechDtxFile.ToRawImage(file, f).PixelData, Is.All.EqualTo(f + 1), $"face {f}");
  }

  [Test]
  [Category("Unit")]
  public void Writer_ReproducesTheFile() {
    var bytes = _Bgra32(8, 4, 3);
    Assert.That(LithTechDtxWriter.ToBytes(LithTechDtxReader.FromSpan(bytes)), Is.EqualTo(bytes));
  }

  [Test]
  [Category("Integration")]
  public void RawImage_RoundTripsWithMipChain() {
    var pixels = new byte[8 * 4 * 4];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)(i * 5);
    var image = new RawImage { Width = 8, Height = 4, Format = PixelFormat.Bgra32, PixelData = pixels };
    var back = LithTechDtxReader.FromSpan(FormatIO.Encode<LithTechDtxFile>(image));
    Assert.That(back.MipMapCount, Is.EqualTo(3));
    Assert.That(LithTechDtxFile.ToRawImage(back).PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void ImageInfo_IsRead() {
    var info = LithTechDtxFile.ReadImageInfo(_Bgra32(4, 2, 2));
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.BitsPerPixel), Is.EqualTo((4, 2, 32)));
  }

  [Test]
  [Category("Unit")]
  public void Signature_NeedsResourceTypeAndVersion() {
    Assert.That(FormatIO.MatchesSignature<LithTechDtxFile>(_Bgra32(4, 2, 1)), Is.True);
    var other = _Bgra32(4, 2, 1);
    other[4] = 0xFC;
    Assert.That(FormatIO.MatchesSignature<LithTechDtxFile>(other), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var bytes = _Bgra32(4, 2, 2);
    foreach (var length in (int[])[0, 20, 100, 164, 190, bytes.Length - 1])
      Assert.Throws<InvalidDataException>(() => LithTechDtxReader.FromSpan(bytes.AsSpan(0, length)), $"length {length}");
  }

  [TestCase(0)]
  [TestCase(9)]
  [Category("Unit")]
  public void MipCountOutsideEngineRange_IsRefused(int mips) {
    var bytes = _Bgra32(4, 2, 1);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), (ushort)mips);
    Assert.Throws<InvalidDataException>(() => LithTechDtxReader.FromSpan(bytes));
  }

  [Test]
  [Category("Unit")]
  public void UnknownVersion_IsRefused() {
    var bytes = _Bgra32(4, 2, 1);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), -4);
    Assert.Throws<InvalidDataException>(() => LithTechDtxReader.FromSpan(bytes));
  }

  [TestCase((byte)1)]
  [TestCase((byte)2)]
  [TestCase((byte)8)]
  [TestCase((byte)9)]
  [Category("Unit")]
  public void UndescribedPixelFormat_IsRefusedByName(byte bpp) {
    var bytes = _Bgra32(4, 2, 1, bpp);
    Assert.Throws<NotSupportedException>(() => LithTechDtxReader.FromSpan(bytes));
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var bytes = _Bgra32(4, 2, 1);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), 0xFFFF);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(10), 0xFFFF);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), 8);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => LithTechDtxReader.FromSpan(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }
}
