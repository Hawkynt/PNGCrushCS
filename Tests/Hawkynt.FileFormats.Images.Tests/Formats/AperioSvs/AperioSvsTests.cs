using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.AperioSvs;
using FileFormat.CameraRaw.Tests;
using FileFormat.Core;
using FileFormat.Tiff;
using Hawkynt.FileFormats.Images;

namespace FileFormat.AperioSvs.Tests;

[TestFixture]
public sealed class AperioSvsTests {

  /// <summary>A smooth, deterministic RGB picture, so that JPEG stays close and every tile differs.</summary>
  private static RawImage _Picture(int width, int height) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 3;
      pixels[at] = (byte)(x * 255 / Math.Max(1, width - 1));
      pixels[at + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
      pixels[at + 2] = (byte)(128 + 100 * Math.Sin(x / 23.0) * Math.Cos(y / 17.0));
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  private static byte[] _Crop(RawImage image, int x, int y, int width, int height) {
    var result = new byte[width * height * 3];
    for (var r = 0; r < height; ++r)
      image.PixelData.AsSpan(((y + r) * image.Width + x) * 3, width * 3).CopyTo(result.AsSpan(r * width * 3));
    return result;
  }

  private static readonly KeyValuePair<string, string>[] _Properties = [new("AppMag", "40"), new("MPP", "0.2498"), new("ScanScope ID", "SS1234")];

  [TestCase(AperioSvsCompression.Jpeg2000Rgb)]
  [TestCase(AperioSvsCompression.Lzw)]
  [TestCase(AperioSvsCompression.None)]
  [Category("Unit")]
  public void LosslessRoundTrip_ExactPixels(AperioSvsCompression compression) {
    var source = _Picture(300, 200);
    var file = AperioSvsReader.FromBytes(AperioSvsWriter.ToBytes(source, compression, tileSize: 128, properties: _Properties));
    var decoded = AperioSvsFile.ToRawImage(file);

    Assert.Multiple(() => {
      Assert.That(file.Levels, Has.Count.EqualTo(1));
      Assert.That(file.Levels[0].IsTiled, Is.True);
      Assert.That(file.Levels[0].TileWidth, Is.EqualTo(128));
      Assert.That(file.Thumbnail, Is.Not.Null);
      Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Rgb24));
      Assert.That(decoded.Width, Is.EqualTo(300));
      Assert.That(decoded.Height, Is.EqualTo(200));
      Assert.That(decoded.PixelData, Is.EqualTo(source.PixelData));
    });
  }

  [Test]
  [Category("Unit")]
  public void Jpeg_StaysClose() {
    var source = _Picture(160, 96);
    var file = AperioSvsReader.FromBytes(AperioSvsWriter.ToBytes(source, AperioSvsCompression.Jpeg, quality: 95, tileSize: 64));
    var decoded = AperioSvsFile.ToRawImage(file);

    Assert.That(file.Levels[0].Compression, Is.EqualTo(7));
    var squared = 0.0;
    for (var i = 0; i < source.PixelData.Length; ++i)
      squared += Math.Pow(source.PixelData[i] - decoded.PixelData[i], 2);
    var psnr = 10 * Math.Log10(255.0 * 255 / (squared / source.PixelData.Length));
    Assert.That(psnr, Is.GreaterThan(35));
  }

  [Test]
  [Category("Unit")]
  public void Description_PropertiesAndSummary() {
    var file = AperioSvsReader.FromBytes(AperioSvsWriter.ToBytes(_Picture(64, 48), AperioSvsCompression.Lzw, tileSize: 32, properties: _Properties));

    Assert.Multiple(() => {
      Assert.That(file.ImageLibrary, Is.EqualTo(AperioSvsWriter.Library));
      Assert.That(file.Summary, Is.EqualTo("64x48 [0,0 64x48] (32x32) LZW/RGB"));
      Assert.That(file.ApparentMagnification, Is.EqualTo(40));
      Assert.That(file.MicronsPerPixel, Is.EqualTo(0.2498));
      Assert.That(file.GetProperty("ScanScope ID"), Is.EqualTo("SS1234"));
      Assert.That(file.Properties.Select(p => p.Key), Is.EqualTo(new[] { "AppMag", "MPP", "ScanScope ID" }));
    });
  }

  [Test]
  [Category("Unit")]
  public void ParseDescription_AperioSample() {
    // The baseline description of OpenSlide's JP2K-33003-1.svs, shortened.
    const string text = "Aperio Image Library v10.0.50\r\n16000x17597 [0,100 15374x17497] (256x256) J2K/YUV16 Q=70|AppMag = 40|StripeWidth = 1000|MPP = 0.2498|Left = 39.010742";
    var (library, summary, properties) = AperioSvsFile.ParseDescription(text);

    Assert.Multiple(() => {
      Assert.That(library, Is.EqualTo("Aperio Image Library v10.0.50"));
      Assert.That(summary, Is.EqualTo("16000x17597 [0,100 15374x17497] (256x256) J2K/YUV16 Q=70"));
      Assert.That(properties, Has.Count.EqualTo(4));
      Assert.That(properties[3], Is.EqualTo(new KeyValuePair<string, string>("Left", "39.010742")));
    });
  }

  [Test]
  [Category("Unit")]
  public void Pyramid_LevelsShrinkByFour() {
    var file = AperioSvsReader.FromBytes(AperioSvsWriter.ToBytes(_Picture(1100, 1030), AperioSvsCompression.Lzw, tileSize: 64));

    Assert.Multiple(() => {
      Assert.That(file.Levels.Select(l => (l.Width, l.Height)), Is.EqualTo(new[] { (1100, 1030), (275, 257), (68, 64) }));
      Assert.That(file.Images.Select(i => i.Role), Is.EqualTo(new[] { AperioSvsRole.Level, AperioSvsRole.Thumbnail, AperioSvsRole.Level, AperioSvsRole.Level }));
      Assert.That(file.Thumbnail!.Width, Is.EqualTo(768));
      Assert.That(file.Thumbnail.Height, Is.EqualTo(719));
      Assert.That(file.Downsample(1), Is.EqualTo(4.0));
      Assert.That(AperioSvsFile.ImageCount(file), Is.EqualTo(4));
    });

    // A level pixel averages the 4x4 block of the level above it.
    var top = AperioSvsFile.ToRawImage(file);
    var second = file.Decode(file.Levels[1]);
    var sum = 0;
    for (var y = 0; y < 4; ++y)
    for (var x = 0; x < 4; ++x)
      sum += top.PixelData[((40 + y) * 1100 + 40 + x) * 3 + 2];
    Assert.That(second.PixelData[(10 * 275 + 10) * 3 + 2], Is.EqualTo((sum + 8) / 16));
  }

  [Test]
  [Category("Unit")]
  public void LabelAndMacro_RolesAndPixels() {
    var label = _Picture(40, 30);
    var macro = _Picture(90, 33);
    var file = AperioSvsReader.FromBytes(AperioSvsWriter.ToBytes(_Picture(64, 64), AperioSvsCompression.Lzw, tileSize: 32, label: label, macro: macro));

    Assert.Multiple(() => {
      Assert.That(file.Label, Is.Not.Null);
      Assert.That(file.Macro, Is.Not.Null);
      Assert.That(file.Decode(file.Label!).PixelData, Is.EqualTo(label.PixelData));
      Assert.That(file.Decode(file.Macro!).PixelData, Is.EqualTo(macro.PixelData));
      Assert.That(file.Macro!.Description, Does.EndWith("macro 90x33"));
    });
  }

  [TestCase(0, 0, 300, 200)]
  [TestCase(100, 50, 60, 70)]
  [TestCase(127, 127, 2, 2)]
  [TestCase(250, 150, 50, 50)]
  [Category("Unit")]
  public void DecodeRegion_EqualsCrop(int x, int y, int width, int height) {
    var source = _Picture(300, 200);
    var file = AperioSvsReader.FromBytes(AperioSvsWriter.ToBytes(source, AperioSvsCompression.Jpeg2000Rgb, tileSize: 64));
    var region = file.DecodeRegion(0, x, y, width, height);

    Assert.That(region.PixelData, Is.EqualTo(_Crop(source, x, y, width, height)));
  }

  [Test]
  [Category("Unit")]
  public void DecodeRegion_OutsideRefused() {
    var file = AperioSvsReader.FromBytes(AperioSvsWriter.ToBytes(_Picture(64, 64), AperioSvsCompression.None, tileSize: 32));
    Assert.Multiple(() => {
      Assert.Throws<ArgumentOutOfRangeException>(() => file.DecodeRegion(0, 60, 0, 8, 8));
      Assert.Throws<ArgumentOutOfRangeException>(() => file.DecodeRegion(1, 0, 0, 8, 8));
    });
  }

  [Test]
  [Category("Unit")]
  public void Write_ReadBack_KeepsBytes() {
    var bytes = AperioSvsWriter.ToBytes(_Picture(64, 64), AperioSvsCompression.Lzw, tileSize: 32);
    var file = AperioSvsReader.FromBytes(bytes);
    Assert.That(AperioSvsWriter.ToBytes(file), Is.EqualTo(bytes));
  }

  [Test]
  [Category("Unit")]
  public void Reencode_KeepsPropertiesAndPixels() {
    var source = _Picture(96, 80);
    var original = AperioSvsReader.FromBytes(AperioSvsWriter.ToBytes(source, AperioSvsCompression.Lzw, tileSize: 32, label: _Picture(20, 10), properties: _Properties));
    var copy = AperioSvsReader.FromBytes(AperioSvsWriter.Reencode(original, AperioSvsCompression.Jpeg2000Rgb, tileSize: 48));

    Assert.Multiple(() => {
      Assert.That(copy.Levels[0].Compression, Is.EqualTo(33005));
      Assert.That(copy.Properties, Is.EqualTo(original.Properties));
      Assert.That(copy.Label, Is.Not.Null);
      Assert.That(AperioSvsFile.ToRawImage(copy).PixelData, Is.EqualTo(source.PixelData));
    });
  }

  [Test]
  [Category("Unit")]
  public void FromRawImage_RoundTrip() {
    var source = _Picture(50, 40);
    var file = AperioSvsFile.FromRawImage(source);
    Assert.That(AperioSvsFile.ToRawImage(file).PixelData, Is.EqualTo(source.PixelData));
  }

  /// <summary>
  /// Aperio's own JPEG tiles: photometric RGB over a stream whose components a JFIF reader would take
  /// for YCbCr. OpenSlide and tifffile both honour the tag and return the components unconverted
  /// (checked on CMU-1-Small-Region.svs and the JPEG thumbnails and macros of OpenSlide's test slides),
  /// so this does too, exactly as the plain TIFF reader does.
  /// </summary>
  [TestCase(true)]
  [TestCase(false)]
  [Category("Unit")]
  public void JpegWithRgbPhotometric_TakenAsTagged(bool littleEndian) {
    var source = _Picture(16, 16);
    var jpeg = FileFormat.Jpeg.JpegManagedEncoder.Encode(source.PixelData, 16, 16, 98, FileFormat.Jpeg.JpegMode.Baseline,
      FileFormat.Jpeg.JpegSubsampling.Chroma444, true, false);
    var tiff = new RawTiffBuilder(littleEndian);
    tiff.Add()
      .Set(256, new uint[] { 16 }).Set(257, new uint[] { 16 }).Set(258, new ushort[] { 8, 8, 8 }).Set(259, new ushort[] { 7 })
      .Set(262, new ushort[] { 2 }).Set(270, "Aperio Image Library v10.0.50\r\n16x16 [0,0 16x16] (16x16) JPEG/RGB Q=98|AppMag = 20")
      .Set(277, new ushort[] { 3 }).Set(322, new uint[] { 16 }).Set(323, new uint[] { 16 })
      .Set(324, new RawTiffBuilder.Blob(jpeg)).Set(325, new uint[] { (uint)jpeg.Length });
    var bytes = tiff.Build();

    var file = AperioSvsReader.FromBytes(bytes);
    var decoded = AperioSvsFile.ToRawImage(file);

    // The components as stored: the encoder's YCbCr, so luma tracks the source's brightness.
    var luma = 0.299 * source.PixelData[0] + 0.587 * source.PixelData[1] + 0.114 * source.PixelData[2];
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.AperioSvs));
      Assert.That(file.ApparentMagnification, Is.EqualTo(20));
      Assert.That(decoded.PixelData, Is.EqualTo(TiffReader.FromBytes(bytes).PixelData));
      Assert.That(decoded.PixelData[0], Is.EqualTo(luma).Within(4));
    });
  }

  [Test]
  [Category("Unit")]
  public void Detection_ClaimsSvsOnly() {
    var svs = AperioSvsWriter.ToBytes(_Picture(64, 64), AperioSvsCompression.Lzw, tileSize: 32);
    var tiled = TiffWriter.ToBytes(new TiffFile { Width = 64, Height = 64, SamplesPerPixel = 3, BitsPerSample = 8, PixelData = _Picture(64, 64).PixelData },
      TiffCompression.Lzw, tileWidth: 32, tileHeight: 32);
    var stripped = TiffWriter.ToBytes(new TiffFile { Width = 8, Height = 8, SamplesPerPixel = 3, BitsPerSample = 8, PixelData = new byte[192] });

    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(svs), Is.EqualTo(ImageFormat.AperioSvs));
      Assert.That(FormatRegistry.DetectFromBytes(tiled), Is.EqualTo(ImageFormat.Tiff));
      Assert.That(FormatRegistry.DetectFromBytes(stripped), Is.EqualTo(ImageFormat.Tiff));
      // The writer puts each directory after its tiles, so a short header cannot show the description: plain TIFF it stays.
      Assert.That(FormatRegistry.DetectFromBytes(svs.AsSpan(0, 64)), Is.EqualTo(ImageFormat.Tiff));
      Assert.Throws<InvalidDataException>(() => AperioSvsReader.FromBytes(tiled));
      Assert.Throws<InvalidDataException>(() => AperioSvsReader.FromBytes(stripped));
    });
  }

  [Test]
  [Category("Unit")]
  public void TiffReader_StillReadsSvs() {
    var source = _Picture(64, 64);
    var tiff = TiffReader.FromBytes(AperioSvsWriter.ToBytes(source, AperioSvsCompression.Jpeg2000Rgb, tileSize: 32));
    Assert.That(tiff.PixelData, Is.EqualTo(source.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void Foreign_And_Truncated_Refused() {
    var svs = AperioSvsWriter.ToBytes(_Picture(64, 64), AperioSvsCompression.Lzw, tileSize: 32);
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => AperioSvsReader.FromBytes(new byte[8]));
      Assert.Throws<InvalidDataException>(() => AperioSvsReader.FromBytes("GIF89a__________________"u8.ToArray()));
      // The directories sit at the end of each page: cutting the file loses the baseline's.
      Assert.That(() => AperioSvsFile.ToRawImage(AperioSvsReader.FromBytes(svs[..(svs.Length / 3)])), Throws.InstanceOf<InvalidDataException>());
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_RefusedBeforeAllocating() {
    // A baseline stating 2^30 x 2^30 pixels over a 16-pixel tile.
    var tile = new byte[16 * 16 * 3];
    var tiff = new RawTiffBuilder();
    tiff.Add()
      .Set(256, new uint[] { 1u << 30 }).Set(257, new uint[] { 1u << 30 }).Set(258, new ushort[] { 8, 8, 8 }).Set(259, new ushort[] { 1 })
      .Set(262, new ushort[] { 2 }).Set(270, "Aperio Image Library v10.0.50\r\nhuge")
      .Set(277, new ushort[] { 3 }).Set(322, new uint[] { 16 }).Set(323, new uint[] { 16 })
      .Set(324, new RawTiffBuilder.Blob(tile)).Set(325, new uint[] { (uint)tile.Length });
    var file = AperioSvsReader.FromBytes(tiff.Build());

    Assert.Multiple(() => {
      Assert.That(file.Width, Is.EqualTo(1 << 30));
      Assert.Throws<InvalidDataException>(() => AperioSvsFile.ToRawImage(file));
      Assert.Throws<InvalidOperationException>(() => file.Decode(file.Levels[0]));
      Assert.Throws<InvalidOperationException>(() => file.DecodeRegion(0, 0, 0, 1 << 20, 1 << 20));
      // Even a small region is refused: the TIFF decoder will not believe a picture its file cannot hold.
      Assert.Throws<InvalidDataException>(() => file.DecodeRegion(0, 0, 0, 16, 16));
    });
  }

  [Test]
  [Category("Unit")]
  public void Jpeg2000Tile_StatingMoreThanItsTile_RefusedBeforeAllocating() {
    // A JPEG 2000 tile whose SIZ height has been bent from 40 to 25,640 rows: the TIFF says the tile is
    // 256 x 256, so the codestream is broken and must not be decoded at its own word.
    var svs = AperioSvsWriter.ToBytes(_Picture(64, 40), AperioSvsCompression.Jpeg2000Rgb);
    var at = svs.AsSpan().IndexOf(new byte[] { 0xFF, 0x4F, 0xFF, 0x51 });
    Assert.That(at, Is.GreaterThanOrEqualTo(0), "the slide holds a JPEG 2000 codestream");
    svs[at + 14] ^= 0x64;
    var file = AperioSvsReader.FromBytes(svs);

    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => file.Decode(file.Levels[0]));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(64L << 20));
  }
}
