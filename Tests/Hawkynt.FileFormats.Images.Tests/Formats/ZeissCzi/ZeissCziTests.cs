using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.ZeissCzi.Tests;

[TestFixture]
public sealed class ZeissCziTests {

  private static ushort _Gray16(RawImage image, int x, int y) => BinaryPrimitives.ReadUInt16BigEndian(image.PixelData.AsSpan((y * image.Width + x) * 2));

  [Test]
  public void LibCzi_Gray8Raw() {
    var file = ZeissCziReader.FromBytes(ZeissCziSamples.Gray8Raw);
    Assert.That(file.Metadata, Does.Contain("<PixelType>Gray8</PixelType>"));
    var page = ZeissCziFile.ToRawImage(file);
    Assert.That((page.Width, page.Height, page.Format), Is.EqualTo((7, 5, PixelFormat.Gray8)));
    for (var y = 0; y < 5; ++y)
      for (var x = 0; x < 7; ++x)
        Assert.That(page.PixelData[y * 7 + x], Is.EqualTo(x * 30 + y));
  }

  [Test]
  public void LibCzi_Gray16Zstd() {
    foreach (var bytes in new[] { ZeissCziSamples.Gray16Zstd0, ZeissCziSamples.Gray16Zstd1HiLo }) {
      var file = ZeissCziReader.FromBytes(bytes);
      var page = ZeissCziFile.ToRawImage(file);
      Assert.That(page.Format, Is.EqualTo(PixelFormat.Gray16));
      for (var y = 0; y < 5; ++y)
        for (var x = 0; x < 7; ++x)
          Assert.That(_Gray16(page, x, y), Is.EqualTo(x * 1000 + y * 7 + 3), $"compression {file.SubBlocks[0].Compression} at {x},{y}");
    }
  }

  [Test]
  public void LibCzi_ColourAndFloat() {
    var bgr24 = ZeissCziFile.ToRawImage(ZeissCziReader.FromBytes(ZeissCziSamples.Bgr24Zstd0));
    Assert.That(bgr24.Format, Is.EqualTo(PixelFormat.Rgb24));
    var at = (4 * 7 + 3) * 3;
    Assert.That(bgr24.PixelData[at..(at + 3)], Is.EqualTo(new byte[] { (3 * 4) % 256, 4 * 50, 3 * 30 }), "stored B, G, R");

    var bgr48 = ZeissCziFile.ToRawImage(ZeissCziReader.FromBytes(ZeissCziSamples.Bgr48Zstd1HiLo));
    Assert.That(bgr48.Format, Is.EqualTo(PixelFormat.Rgb48));
    var p = (2 * 7 + 5) * 6;
    Assert.That(Enumerable.Range(0, 3).Select(c => (int)BinaryPrimitives.ReadUInt16BigEndian(bgr48.PixelData.AsSpan(p + c * 2))), Is.EqualTo(new[] { 5 * 2 * 100, 2 * 5000 + 1, 5 * 3000 }));

    var single = ZeissCziFile.ToRawImage(ZeissCziReader.FromBytes(ZeissCziSamples.FloatZstd1));
    Assert.That(single.Format, Is.EqualTo(PixelFormat.GrayF32));
    Assert.That(BinaryPrimitives.ReadSingleLittleEndian(single.PixelData.AsSpan((3 * 7 + 6) * 4)), Is.EqualTo((6 - 3) * 0.5f + 3 * 0.25f));
  }

  [Test]
  public void LibCzi_MosaicComposedPerPlane() {
    var file = ZeissCziReader.FromBytes(ZeissCziSamples.MosaicC2Z3);
    Assert.That(ZeissCziFile.ImageCount(file), Is.EqualTo(6));
    var info = ZeissCziFile.ReadImageInfo(ZeissCziSamples.MosaicC2Z3);
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.FrameCount), Is.EqualTo((14, 5, 6)));

    // Z is listed before C, so it varies fastest: page 4 is Z 1, C 1.
    var page = ZeissCziFile.ToRawImage(file, 4);
    for (var y = 0; y < 5; ++y)
      for (var x = 0; x < 14; ++x)
        Assert.That(_Gray16(page, x, y), Is.EqualTo(x * 10 + y + 100 + 1000), $"{x},{y}");
  }

  [Test]
  public void Codecs_LzwJpegXrJpeg() {
    foreach (var bytes in new[] { ZeissCziSamples.Gray16Lzw, ZeissCziSamples.Gray16JpegXr }) {
      var page = ZeissCziFile.ToRawImage(ZeissCziReader.FromBytes(bytes));
      Assert.That((page.Width, page.Height, page.Format), Is.EqualTo((24, 16, PixelFormat.Gray16)));
      for (var y = 0; y < 16; ++y)
        for (var x = 0; x < 24; ++x)
          Assert.That(_Gray16(page, x, y), Is.EqualTo(x * 1000 + y * 37 + 3), $"{x},{y}");
    }

    var jxr = ZeissCziFile.ToRawImage(ZeissCziReader.FromBytes(ZeissCziSamples.Gray8JpegXr));
    var jpeg = ZeissCziFile.ToRawImage(ZeissCziReader.FromBytes(ZeissCziSamples.Gray8Jpeg));
    for (var y = 0; y < 16; ++y)
      for (var x = 0; x < 24; ++x) {
        var expected = (x * 9 + y * 5) % 256;
        Assert.That(jxr.PixelData[y * 24 + x], Is.EqualTo(expected), "lossless JPEG XR");
        // Quality 95 JPEG: libjpeg-turbo itself lands within 5 of the source here.
        Assert.That(Math.Abs(jpeg.PixelData[y * 24 + x] - expected), Is.LessThanOrEqualTo(6), $"JPEG at {x},{y}");
      }
  }

  [TestCase(PixelFormat.Gray8)]
  [TestCase(PixelFormat.Gray16)]
  [TestCase(PixelFormat.GrayF32)]
  [TestCase(PixelFormat.Rgb24)]
  [TestCase(PixelFormat.Rgb48)]
  [TestCase(PixelFormat.RgbF32)]
  [TestCase(PixelFormat.Rgba32)]
  public void Writer_RoundTrip(PixelFormat format) {
    var length = RawImage.BytesPerPixel(format) * 6 * 4;
    var data = Enumerable.Range(0, length).Select(static i => (byte)(i * 37 + 11)).ToArray();
    if (format is PixelFormat.GrayF32 or PixelFormat.RgbF32)
      for (var i = 0; i < length / 4; ++i)
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(i * 4), i * 0.125f - 1);
    var source = new RawImage { Width = 6, Height = 4, Format = format, PixelData = data };

    var bytes = FormatRegistry.Write(source, ImageFormat.ZeissCzi)!;
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.ZeissCzi));
    var back = ZeissCziFile.ToRawImage(ZeissCziReader.FromBytes(bytes));
    Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((6, 4, format)));
    Assert.That(back.PixelData, Is.EqualTo(data));
  }

  [Test]
  public void Writer_SegmentsLikeLibCzi() {
    var bytes = ZeissCziWriter.ToBytes(ZeissCziFile.FromRawImage(new RawImage { Width = 2, Height = 1, Format = PixelFormat.Gray8, PixelData = [1, 2] }));
    Assert.That(System.Text.Encoding.ASCII.GetString(bytes, 0, 10), Is.EqualTo("ZISRAWFILE"));
    Assert.That(BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(16)), Is.EqualTo(512), "file header allocated like libCZI");
    Assert.That(System.Text.Encoding.ASCII.GetString(bytes, 544, 14), Is.EqualTo("ZISRAWSUBBLOCK"));
    Assert.That(bytes.Length % 32, Is.EqualTo(0));
  }

  [Test]
  public void ForeignTruncatedAndAbsurdInputRefused() {
    Assert.That(() => ZeissCziReader.FromBytes(new byte[300]), Throws.InstanceOf<InvalidDataException>());

    var good = ZeissCziSamples.Gray8Raw;
    // The last segment's alignment padding (under 32 bytes) may be cut; its used part may not.
    foreach (var cut in new[] { 40, 600, 1000, good.Length - 40 })
      Assert.That(() => ZeissCziReader.FromBytes(good[..cut]), Throws.InstanceOf<InvalidDataException>(), $"cut at {cut}");

    // A tile claiming 1000000 x 1000000 pixels is refused before anything is allocated.
    var block = new ZeissCziSubBlock { PixelType = 0, Dimensions = [new("X", 0, 1000000, 1000000), new("Y", 0, 1000000, 1000000)], Data = new byte[4] };
    var huge = ZeissCziReader.FromBytes(ZeissCziWriter.ToBytes(new ZeissCziFile { SubBlocks = [block] }));
    Assert.That(() => ZeissCziFile.ToRawImage(huge), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("too large"));

    // A zstd tile that could never expand to its stated size is refused before decoding.
    var bomb = new ZeissCziSubBlock { PixelType = 1, Compression = 5, Dimensions = [new("X", 0, 4000, 4000), new("Y", 0, 4000, 4000)], Data = [0x28, 0xB5, 0x2F, 0xFD] };
    Assert.That(() => ZeissCziFile.DecodeTile(bomb), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("cannot expand"));

    var complex = new ZeissCziSubBlock { PixelType = 11, Dimensions = [new("X", 0, 1, 1), new("Y", 0, 1, 1)], Data = new byte[24] };
    Assert.That(() => ZeissCziFile.ToRawImage(new ZeissCziFile { SubBlocks = [complex] }), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("Bgr192ComplexFloat"));
  }

  [Test]
  public void PyramidSubBlocksAreSkipped() {
    ZeissCziSubBlock Tile(int stored, byte value) => new() {
      PixelType = 0, PyramidType = stored == 4 ? 0 : 1,
      Dimensions = [new("X", 0, 4, stored), new("Y", 0, 4, stored), new("C", 0, 1, 1)],
      Data = Enumerable.Repeat(value, stored * stored).ToArray(),
    };

    var file = ZeissCziReader.FromBytes(ZeissCziWriter.ToBytes(new ZeissCziFile { SubBlocks = [Tile(4, 9), Tile(2, 1)] }));
    Assert.That(ZeissCziFile.ImageCount(file), Is.EqualTo(1));
    Assert.That(ZeissCziFile.ToRawImage(file).PixelData, Is.All.EqualTo(9));
  }
}

/// <summary>Compares this reader with czifile on a public CZI sample, which is not committed.</summary>
/// <remarks>
/// <c>Plate1-Blue-A-02-Scene-1-P2-E1-01.czi</c> from the OME sample data (downloads.openmicroscopy.org,
/// images/Zeiss-CZI). Expected value captured with czifile 2019.7.2.3 (<c>CziFile.asarray()</c>): the
/// SHA-256 of every page in this reader's order (Z fastest, then C; uint16 big-endian), hex digests concatenated and hashed again. Point
/// <c>CZI_CORPUS</c> at the folder holding it.
/// </remarks>
[TestFixture]
[Explicit("Needs the OME CZI sample; set CZI_CORPUS.")]
[Category("Conformance")]
public sealed class ZeissCziCorpusTests {

  [TestCase("Plate1-Blue-A-02-Scene-1-P2-E1-01.czi")]
  public void SampleMatchesCzifile(string name) {
    var root = Environment.GetEnvironmentVariable("CZI_CORPUS");
    var path = string.IsNullOrEmpty(root) ? null : Path.Combine(root, name);
    if (path == null || !File.Exists(path))
      Assert.Ignore("Set CZI_CORPUS to the folder holding the OME CZI sample.");

    var file = ZeissCziReader.FromFile(new FileInfo(path));
    var digests = new System.Text.StringBuilder();
    for (var page = 0; page < ZeissCziFile.ImageCount(file); ++page)
      digests.Append(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(ZeissCziFile.ToRawImage(file, page).PixelData)));
    var info = ZeissCziFile.ReadImageInfo(File.ReadAllBytes(path))!.Value;
    TestContext.Out.WriteLine($"{info.Width}x{info.Height} {info.ColorMode} {info.Compression} {info.FrameCount} pages");
    Assert.That(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(digests.ToString()))), Is.EqualTo(_EXPECTED));
  }

  private const string _EXPECTED = "277049a3199f8796ad6fa247097045095638fd45b9a6d744efe83614ccdae312";
}
