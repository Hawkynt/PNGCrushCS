using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.LispMachineBitmap.Tests;

[TestFixture]
[Category("Unit")]
public sealed class LispMachineBitmapTests {
  [TestCase(0, 1)]
  [TestCase(1, 1)]
  [TestCase(2, 2)]
  [TestCase(3, 4)]
  [TestCase(4, 4)]
  [TestCase(5, 8)]
  [TestCase(8, 8)]
  [TestCase(9, 16)]
  [TestCase(16, 16)]
  [TestCase(17, 32)]
  [TestCase(32, 32)]
  public void AllSlotWidthsPreserveNativeData(int depth, int slot) {
    var bytes = new byte[slot * 4 * 2];
    Array.Fill(bytes, (byte)255);
    Array.Clear(bytes, 0, slot * 4);
    var file = new LispMachineBitmapFile { Width = 3, Height = 2, Depth = (byte)depth, PackedData = bytes, Reserved = [1,2,3,4,5,6,7,8,9] };
    var encoded = LispMachineBitmapFile.ToBytes(file);
    var read = LispMachineBitmapFile.FromSpan(encoded);
    Assert.That(LispMachineBitmapFile.ToBytes(read), Is.EqualTo(encoded));
    var raw = LispMachineBitmapFile.ToRawImage(read);
    Assert.That(raw.ToRgb24(), Is.EqualTo(new byte[] { 255,255,255,255,255,255,255,255,255,0,0,0,0,0,0,0,0,0 }));
    Assert.That(LispMachineBitmapFile.ReadImageInfo(encoded[..37])!.Value.BitsPerPixel, Is.EqualTo(Math.Max(1, depth)));
    Assert.That(FormatRegistry.DetectFromBytes(encoded), Is.EqualTo(ImageFormat.LispMachineBitmap));
    Assert.Throws<InvalidDataException>(() => LispMachineBitmapFile.FromSpan(encoded[..^1]));
  }

  [Test]
  public void IndependentFixtureUsesLowBitsFirstAndInverts() {
    var data = new byte[41];
    "This is a BitMap file"u8.CopyTo(data);
    data[21] = 3; data[23] = 1; data[25] = 32; data[27] = 1;
    data[37] = 0xFA;
    Assert.That(LispMachineBitmapFile.ToRawImage(LispMachineBitmapFile.FromSpan(data)).PixelData,
      Is.EqualTo(new byte[] { 255,0,255 }));
    data[25] = 31;
    Assert.Throws<InvalidDataException>(() => LispMachineBitmapFile.FromSpan(data));
  }

  [Test]
  public void Gray16RoundTripsWithoutReducingPrecision() {
    var raw = new RawImage { Width = 3, Height = 1, Format = PixelFormat.Gray16, PixelData = [0x12,0x34,0xAB,0xCD,0xFF,0xFF] };
    var file = LispMachineBitmapFile.FromRawImage(raw);
    Assert.That(file.PackedData[..6], Is.EqualTo(new byte[] { 0xCB,0xED,0x32,0x54,0,0 }));
    Assert.That(LispMachineBitmapFile.ToRawImage(LispMachineBitmapFile.FromSpan(LispMachineBitmapFile.ToBytes(file))).PixelData, Is.EqualTo(raw.PixelData));
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Bmp)]
  public void RefusesForeignBytes(ImageFormat format) {
    var data = FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, format)!;
    Assert.Throws<InvalidDataException>(() => LispMachineBitmapFile.FromSpan(data));
  }
}
