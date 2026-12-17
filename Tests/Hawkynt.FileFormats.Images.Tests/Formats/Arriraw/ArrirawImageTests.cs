using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Arriraw;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Arriraw.Tests;

[TestFixture]
[Category("Unit")]
public sealed class ArrirawImageTests {
  private static void Put(byte[] bytes, int offset, uint value)
    => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);

  // RDD 30: three little-endian words, adjacent 12-bit samples exchanged.
  private static byte[] Frame() {
    var bytes = new byte[4096 + 12 + 4];
    "ARRI\x12\x34\x56\x78"u8.CopyTo(bytes);
    foreach (var (offset, value) in new (int, uint)[] {
      (8, 4096), (12, 3), (16, 60), (20, 4), (24, 2), (28, 1), (32, 1),
      (68, 4096), (72, 12), (84, 224), (92, 5600), (116, 800),
      (100, 0x3FC00000), (104, 0x3F800000), (108, 0x40000000),
      (128, 0x3F800000), (236, 1), (240, 4108), (244, 4),
    })
      Put(bytes, offset, value);
    new byte[] { 0x78, 0x56, 0x34, 0x12, 0xF0, 0xDE, 0xBC, 0x9A, 0x01, 0xF0, 0xFF, 0x00 }.CopyTo(bytes, 4096);
    bytes[4108] = 123;
    bytes[4000] = 0xAB;
    return bytes;
  }

  [Test]
  public void GivenPackedFrame_WhenRead_ThenExactCodesAndMetadataArePreserved() {
    var bytes = Frame();
    var file = ArrirawFile.FromSpan(bytes);
    var raw = ArrirawFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Arriraw));
      Assert.That(ArrirawFile.ReadImageInfo(bytes.AsSpan(0, 76)),
        Is.EqualTo(new ImageInfo(4, 2, 12, "GRBG CFA", "Packed uncompressed")));
      Assert.That(raw.CfaInfo, Is.EqualTo(new RawCfaInfo(RawCfaPattern.Grbg, 12)));
      Assert.That(raw.Format, Is.EqualTo(PixelFormat.Cfa16));
      Assert.That(raw.PixelData, Is.EqualTo(new byte[] { 0x56, 4, 0x23, 1, 0xBC, 0xA, 0x89, 7, 0, 0, 0xEF, 0xD, 1, 0, 0xFF, 0xF }));
      Assert.That(file.Frame.WhiteBalanceKelvin, Is.EqualTo(5600));
      Assert.That(file.Frame.ExposureIndex, Is.EqualTo(800));
      Assert.That(file.Frame.WhiteBalanceRedFactor, Is.EqualTo(1.5f));
      Assert.That(file.Frame.ColorMatrix![0], Is.EqualTo(1f));
      Assert.That(file.Frame.LookCurve.ToArray(), Is.EqualTo(bytes[^4..]));
      Assert.That(ArrirawFile.ToBytes(file), Is.EqualTo(bytes));
      Assert.That(FormatRegistry.Read(bytes)!.PixelData, Is.EqualTo(raw.PixelData));
    });
    var encoded = ArrirawFile.ToBytes(ArrirawFile.FromRawImage(raw));
    Assert.That(encoded.AsSpan(4096).ToArray(), Is.EqualTo(bytes[4096..4108]));
    Assert.That(ArrirawFile.ToRawImage(ArrirawFile.FromSpan(encoded)).PixelData, Is.EqualTo(raw.PixelData));
  }

  [TestCase(1920, 1080)]
  [TestCase(2880, 2160)]
  [TestCase(3424, 2202)]
  [TestCase(1, 8)]
  public void GivenWordAlignedGeometry_WhenHeaderRead_ThenReportStoredSize(int width, int height) {
    var header = Frame()[..76];
    Put(header, 20, (uint)width);
    Put(header, 24, (uint)height);
    Put(header, 72, (uint)(width * height * 3 / 2));
    Assert.That(ArrirawFile.ReadImageInfo(header), Is.EqualTo(new ImageInfo(width, height, 12, "GRBG CFA", "Packed uncompressed")));
  }

  [TestCase(4, 0u)]
  [TestCase(20, uint.MaxValue)]
  [TestCase(24, 0u)]
  [TestCase(68, 4095u)]
  [TestCase(72, 13u)]
  [TestCase(240, 4096u)]
  public void GivenCorruptHeader_WhenRead_ThenRefuse(int offset, uint value) {
    var bytes = Frame();
    Put(bytes, offset, value);
    Assert.Throws<InvalidDataException>(() => ArrirawFile.FromSpan(bytes));
  }

  [Test]
  public void GivenTruncatedAndUnsupportedFrames_WhenRead_ThenRefuse() {
    Assert.Throws<InvalidDataException>(() => ArrirawFile.FromSpan(Frame()[..4107]));
    var bytes = Frame();
    Put(bytes, 32, 2);
    Assert.Throws<NotSupportedException>(() => ArrirawFile.FromSpan(bytes));
    Assert.That(ArrirawFile.ReadImageInfo(bytes), Is.Null);
    "CDXA"u8.CopyTo(bytes);
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.Not.EqualTo(ImageFormat.Arriraw));
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Bmp)]
  public void GivenForeignPictureRenamedAri_WhenReadDirectly_ThenRefuse(ImageFormat format) {
    var rgb = new RawImage { Width = 4, Height = 2, Format = PixelFormat.Rgb24, PixelData = new byte[24] };
    var bytes = FormatRegistry.Write(rgb, format)!;
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.Not.EqualTo(ImageFormat.Arriraw));
    Assert.Throws<InvalidDataException>(() => ArrirawFile.FromSpan(bytes));
  }

  [Test]
  public void GivenRgb_WhenWritten_ThenMosaicHasExplicitSyntheticChannelSamples() {
    var rgb = new RawImage { Width = 4, Height = 2, Format = PixelFormat.Rgb24,
      PixelData = Enumerable.Range(0, 8).SelectMany(_ => new byte[] { 255, 0, 128 }).ToArray() };
    var raw = FormatRegistry.Read(FormatRegistry.Write(rgb, ImageFormat.Arriraw)!)!;
    Assert.Multiple(() => {
      Assert.That(raw.Format, Is.EqualTo(PixelFormat.Cfa16));
      Assert.That(raw.CfaInfo, Is.EqualTo(new RawCfaInfo(RawCfaPattern.Grbg, 12)));
      Assert.That(raw.PixelData, Is.EqualTo(new byte[] { 0, 0, 255, 15, 0, 0, 255, 15, 8, 8, 0, 0, 8, 8, 0, 0 }));
    });
  }

  [TestCase(1, 1)]
  [TestCase(3, 2)]
  public void GivenNonWordAlignedGeometry_WhenWritten_ThenRefuse(int width, int height) {
    var rgb = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = new byte[width * height * 3] };
    Assert.Throws<InvalidDataException>(() => ArrirawFile.FromRawImage(rgb));
  }

  [Test]
  public void GivenRealFrameAndIndependentCfaExport_WhenAvailable_ThenCompareEverySample() {
    var root = Environment.GetEnvironmentVariable("ARRIRAW_IMAGE_ORACLE_DIR");
    if (string.IsNullOrEmpty(root))
      Assert.Ignore("Set ARRIRAW_IMAGE_ORACLE_DIR to camera .ari frames with matching independent .cfa16 exports.");
    var paths = Directory.GetFiles(root!, "*.ari");
    Assert.That(paths, Is.Not.Empty);
    foreach (var path in paths) {
      var expected = File.ReadAllBytes(path + ".cfa16");
      var file = ArrirawFile.FromSpan(File.ReadAllBytes(path));
      Assert.That(ArrirawFile.ToRawImage(file).PixelData, Is.EqualTo(expected), path);
      Assert.That(ArrirawFile.ToRawImage(ArrirawFile.FromSpan(ArrirawFile.ToBytes(file))).PixelData, Is.EqualTo(expected), path);
    }
  }
}
