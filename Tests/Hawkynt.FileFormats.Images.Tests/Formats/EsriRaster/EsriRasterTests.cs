using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.EsriRaster.Tests;

[TestFixture]
public sealed class EsriRasterTests {

  private const string _WORLD_CLIM = "wc_10m_CCCMA_A2a_2020_tmin_9";

  private DirectoryInfo _scratch = null!;

  [SetUp]
  public void SetUp() => this._scratch = Directory.CreateTempSubdirectory("esriraster");

  [TearDown]
  public void TearDown() => this._scratch.Delete(true);

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "EsriRasterFixtures", name);

  private static EsriRasterFile _Read(string name) => EsriRasterReader.FromFile(new(_Fixture(name)));

  private FileInfo _File(string name) => new(Path.Combine(this._scratch.FullName, name));

  private FileInfo _Put(string name, byte[] data, string? header = null) {
    var file = this._File(name);
    File.WriteAllBytes(file.FullName, data);
    if (header != null)
      File.WriteAllText(Path.ChangeExtension(file.FullName, ".hdr"), header);

    return file;
  }

  private FileInfo _Write(EsriRasterFile raster, string name) {
    var file = this._File(name);
    File.WriteAllBytes(file.FullName, EsriRasterWriter.ToBytes(raster));
    EsriRasterWriter.WriteCompanions(raster, file);
    return file;
  }

  private static double[] _Values(EsriRasterFile raster) => [.. Enumerable.Range(0, raster.Bands).SelectMany(raster.ReadBand)];

  private static string _Hash(EsriRasterFile raster) {
    var values = _Values(raster).Select(static v => double.IsNaN(v) ? BitConverter.Int64BitsToDouble(0x7FF8000000000000) : v).ToArray();
    return Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes<double>(values)));
  }

  private static RawImage _Picture(int width, int height, PixelFormat format, params byte[] pixels)
    => new() { Width = width, Height = height, Format = format, PixelData = pixels };

  private static RawImage _Pattern(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, int> sample)
    => _Picture(width, height, format, [.. Enumerable.Range(0, width * height * bytesPerPixel).Select(i => (byte)sample(i))]);

  // ------------------------------------------------------------------------------------------
  // Against GDAL and Esri's paper
  // ------------------------------------------------------------------------------------------

  /// <summary>The rasters whose written form is kept as a fixture for GDAL to have read.</summary>
  private static readonly Dictionary<string, Func<FileInfo, EsriRasterFile>> _Written = new() {
    ["written-gray8.bil"] = static f => EsriRasterFile.FromRawImage(_Pattern(17, 5, PixelFormat.Gray8, 1, static i => i * 3), f),
    ["written-gray16.bil"] = static f => EsriRasterFile.FromRawImage(_Pattern(9, 4, PixelFormat.Gray16, 2, static i => i * 37), f),
    ["written-rgb.bip"] = static f => EsriRasterFile.FromRawImage(_Pattern(7, 5, PixelFormat.Rgb24, 3, static i => i * 11), f),
    ["written-rgb48.bsq"] = static f => EsriRasterFile.FromRawImage(_Pattern(5, 3, PixelFormat.Rgb48, 6, static i => i * 13), f),
    ["written-alpha.bil"] = static f => EsriRasterFile.FromRawImage(_Pattern(4, 3, PixelFormat.Rgba32, 4, static i => i % 4 == 3 ? i % 3 * 127 : i * 5), f),
    ["written-grid.flt"] = static f => EsriRasterFile.FromRawImage(_Pattern(6, 4, PixelFormat.Gray8, 1, static i => i * 10), f),
    ["written-1x1.bil"] = static f => EsriRasterFile.FromRawImage(_Pattern(1, 1, PixelFormat.Gray8, 1, static _ => 7), f),
    ["written-heights.bil"] = static _ => EsriRasterFile.Create(3, 2, [[-9999, -5, 12, 8848, 0, -418]], EsriRasterSampleType.Signed, 16, noData: -9999, geoTransform: [6.5, 0.25, 0, 47.75, 0, -0.125]),
    ["written-int32.bsq"] = static _ => EsriRasterFile.Create(2, 2, [[int.MinValue, -1, 0, int.MaxValue], [1, 2, 3, 4]], EsriRasterSampleType.Signed, 32, EsriRasterLayout.Bsq),
    ["written-uint32.bip"] = static _ => EsriRasterFile.Create(2, 2, [[uint.MaxValue, 1, 0, 70000], [1, 2, 3, 4]], EsriRasterSampleType.Unsigned, 32, EsriRasterLayout.Bip),
    ["written-float.bil"] = static _ => EsriRasterFile.Create(3, 1, [[0.5, double.NaN, -3.0517578125e-5]], EsriRasterSampleType.Float, 32),
    ["written-turned.bil"] = static _ => EsriRasterFile.Create(2, 1, [[1, 2]], EsriRasterSampleType.Unsigned, 8, geoTransform: [100, 2, 0.5, 200, 0.25, -3]),
  };

  private static IEnumerable<string[]> _Expected(string table) => File.ReadLines(_Fixture(table)).Select(static l => l.Split('\t'));

  private static IEnumerable<TestCaseData> GdalRasters() => _Expected("expected.tsv").Select(static e => new TestCaseData((object)e).SetName($"{{m}}({e[0]})"));

  private static IEnumerable<TestCaseData> PaperRasters() => _Expected("spec-expected.tsv").Select(static e => new TestCaseData((object)e).SetName($"{{m}}({e[0]})"));

  private static IEnumerable<string> EveryRaster() => _Expected("expected.tsv").Concat(_Expected("spec-expected.tsv")).Select(static e => e[0]);

  [TestCaseSource(nameof(GdalRasters))]
  [Category("Unit")]
  public void EveryValueAndTheHeaderAgreeWithGdal(string[] expected) {
    var raster = _Read(expected[0]);
    double Number(int column) => double.Parse(expected[column], CultureInfo.InvariantCulture);

    Assert.That((raster.Width, raster.Height, raster.Bands), Is.EqualTo((int.Parse(expected[1]), int.Parse(expected[2]), int.Parse(expected[3]))));
    var letter = raster.SampleType switch { EsriRasterSampleType.Float => "float", EsriRasterSampleType.Signed => "int", _ => "uint" };
    Assert.That($"{letter}{Math.Max(8, raster.BitsPerSample)}", Is.EqualTo(expected[4]));
    Assert.That(raster.Header.NoData, expected[5] == "None" ? Is.Null : Is.EqualTo(expected[5] == "None" ? 0 : Number(5)));

    // GDAL gives the identity where nothing says where the raster lies.
    Assert.That(raster.GeoTransform ?? [0, 1, 0, 0, 0, 1], Is.EqualTo(Enumerable.Range(6, 6).Select(Number)).Within(1e-9));
    Assert.That(_Hash(raster), Is.EqualTo(expected[12]).IgnoreCase);
  }

  [TestCaseSource(nameof(PaperRasters))]
  [Category("Unit")]
  public void PackedAndPaddedLayouts_AreReadAsThePaperDescribesThem(string[] expected) {
    var raster = _Read(expected[0]);
    Assert.That((raster.Width, raster.Height, raster.Bands), Is.EqualTo((int.Parse(expected[1]), int.Parse(expected[2]), int.Parse(expected[3]))));
    Assert.That(_Hash(raster), Is.EqualTo(expected[4]).IgnoreCase);
  }

  [Test]
  [Category("Unit")]
  public void TheSmallestRasters_ArePackedAndKeepTheirValues([Values(1, 2, 4, 7, 8, 16, 32)] int bits, [Values(1, 2, 3)] int width, [Values] EsriRasterLayout layout) {
    double[] first = [1, 0, 1];
    double[] second = [0, 1, 1];
    foreach (var bands in new[] { new[] { first[..width] }, [first[..width], second[..width]] }) {
      var file = this._Write(EsriRasterFile.Create(width, 1, bands, EsriRasterSampleType.Unsigned, bits, layout), $"small-{bits}-{width}-{layout}-{bands.Length}.bil");
      var packed = layout == EsriRasterLayout.Bip ? (width * bits * bands.Length + 7) / 8 : (width * bits + 7) / 8 * bands.Length;
      Assert.That(file.Length, Is.EqualTo(bits < 8 ? packed : Math.Max(2, packed)), "bytes");

      var read = EsriRasterReader.FromFile(file);
      for (var band = 0; band < bands.Length; ++band)
        Assert.That(read.ReadBand(band), Is.EqualTo(bands[band]), $"band {band} of {bands.Length}");
    }
  }

  [Test]
  [Category("Unit")]
  public void TheWriterStillWritesWhatGdalRead() {
    // Set to the fixture folder after a change to the writer; then run capture_oracle.py over it again.
    var update = Environment.GetEnvironmentVariable("UPDATE_ESRI_RASTER_FIXTURES");
    foreach (var (name, make) in _Written) {
      var written = this._Write(make(new(name)), name);
      foreach (var file in this._scratch.GetFiles(Path.GetFileNameWithoutExtension(name) + ".*")) {
        if (!string.IsNullOrEmpty(update))
          file.CopyTo(Path.Combine(update, file.Name), true);

        Assert.That(File.ReadAllBytes(file.FullName), Is.EqualTo(File.ReadAllBytes(string.IsNullOrEmpty(update) ? _Fixture(file.Name) : Path.Combine(update, file.Name))), file.Name);
      }

      Assert.That(written.Exists, name);
    }

    if (string.IsNullOrEmpty(update))
      Assert.That(_Expected("expected.tsv").Select(static e => e[0]).Where(static n => n.StartsWith("written-")), Is.EquivalentTo(_Written.Keys));
  }

  /// <summary>Whole rasters that are not committed: set <c>EHDR_CORPUS</c> to a folder with them and what capture_oracle.py makes of it.</summary>
  [Test]
  [Category("Conformance")]
  public void WholeRasters_AgreeWithGdal() {
    if (Environment.GetEnvironmentVariable("EHDR_CORPUS") is not { Length: > 0 } folder)
      Assert.Inconclusive("Set EHDR_CORPUS to a folder of rasters with an expected.tsv.");
    else
      foreach (var expected in File.ReadLines(Path.Combine(folder, "expected.tsv")).Select(static l => l.Split('\t'))) {
        var file = new FileInfo(Path.Combine(folder, expected[0]));
        Assert.That(_Hash(EsriRasterReader.FromFile(file)), Is.EqualTo(expected[12]).IgnoreCase, expected[0]);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.EsriRaster), expected[0]);
        Assert.That(FormatRegistry.Read(file), Is.Not.Null, expected[0]);
      }
  }

  [TestCaseSource(nameof(EveryRaster))]
  [Category("Unit")]
  public void ReadAndWrittenAgain_EveryFileIsTheSame(string name) {
    var written = this._Write(_Read(name), name);
    var stem = Path.GetFileNameWithoutExtension(name);
    var before = new DirectoryInfo(Path.GetDirectoryName(_Fixture(name))!).GetFiles(stem + ".*").OrderBy(static f => f.Name).ToArray();
    Assert.That(this._scratch.GetFiles().Select(static f => f.Name).Order(StringComparer.Ordinal), Is.EqualTo(before.Select(static f => f.Name).Order(StringComparer.Ordinal)));
    foreach (var file in before)
      Assert.That(File.ReadAllBytes(this._File(file.Name).FullName), Is.EqualTo(File.ReadAllBytes(file.FullName)), file.Name);

    Assert.That(_Hash(EsriRasterReader.FromFile(written)), Is.EqualTo(_Hash(_Read(name))));
  }

  // ------------------------------------------------------------------------------------------
  // Finding the files
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(EveryRaster))]
  [Category("Unit")]
  public void TheRegistry_KnowsARasterByItsHeader(string name) {
    foreach (var opened in new[] { name, Path.ChangeExtension(name, ".hdr") }) {
      var file = new FileInfo(_Fixture(opened));
      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.EsriRaster), opened);
      var picture = FormatRegistry.Read(file)!;
      Assert.That(picture.PixelData, Is.EqualTo(EsriRasterFile.ToRawImage(_Read(name)).PixelData), opened);
    }
  }

  [Test]
  [Category("Unit")]
  public void SamplesThatLookLikeASignature_AreStillSamples() {
    // Given heights whose first bytes are those of a PNG, a JPEG and a bitmap.
    foreach (var magic in new byte[][] { [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 74, 70], "BM123456"u8.ToArray() })
      foreach (var extension in new[] { ".bil", ".bip", ".bsq", ".flt", ".dem", ".BIL" }) {
        var file = this._Put("cells" + extension, magic, "nrows 2\nncols 2\nnbits 16\n");
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.EsriRaster), extension);
        Assert.That(FormatRegistry.Read(file)?.Width, Is.EqualTo(2), extension);
      }
  }

  [TestCase(".bil")]
  [TestCase(".bip")]
  [TestCase(".bsq")]
  [TestCase(".flt")]
  [TestCase(".hdr")]
  [Category("Unit")]
  public void OtherPictures_AreNotTakenForRasters(string extension) {
    var picture = _Pattern(16, 16, PixelFormat.Rgb24, 3, static i => i);
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp }) {
      var file = this._Put($"{format}{extension}", FormatRegistry.Write(picture, format)!);
      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format));
      Assert.That(EsriRasterReader.IsLabelled(file), Is.False);
      Assert.That(() => EsriRasterReader.FromFile(file), Throws.InstanceOf<IOException>().Or.InstanceOf<InvalidDataException>());
    }
  }

  [Test]
  [Category("Unit")]
  public void OtherHeaders_KeepTheirFormats() {
    var envi = this._Put("envi.hdr", "ENVI\nsamples = 2\nlines = 2\nbands = 1\ndata type = 1\ninterleave = bsq\nbyte order = 0\n"u8.ToArray());
    Assert.That(FormatRegistry.DetectFromFile(envi), Is.EqualTo(ImageFormat.Envi));
    var radiance = this._Put("radiance.hdr", FormatRegistry.Write(_Pattern(4, 4, PixelFormat.Rgb24, 3, static i => i), ImageFormat.Hdr)!);
    Assert.That(FormatRegistry.DetectFromFile(radiance), Is.EqualTo(ImageFormat.Hdr));
  }

  [Test]
  [Category("Unit")]
  public void AHeaderByItself_IsRecognisedAndRefused() {
    var text = File.ReadAllBytes(_Fixture("float32.hdr"));
    Assert.That(FormatRegistry.DetectFromBytes(text), Is.EqualTo(ImageFormat.EsriRaster));
    Assert.That(FormatRegistry.DetectFromBytes(text.AsSpan(0, 64)), Is.EqualTo(ImageFormat.EsriRaster));
    Assert.That(() => EsriRasterReader.FromSpan(text), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("beside it"));
    Assert.That(() => EsriRasterReader.FromFile(this._Put("alone.hdr", text)), Throws.InstanceOf<FileNotFoundException>());
    Assert.That(() => EsriRasterReader.FromFile(this._Put("bare.bil", new byte[4])), Throws.InstanceOf<FileNotFoundException>().With.Message.Contains(".hdr"));
  }

  // ------------------------------------------------------------------------------------------
  // The header
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void WorldClimHeader_IsSignedBecauseItsMarkerIsNegative() {
    // Given the header of a real WorldClim grid, and data of the size it states.
    var header = File.ReadAllText(_Fixture(_WORLD_CLIM + ".hdr"));
    var data = new byte[2160 * 900 * 2];
    (data[0], data[1]) = (0xF1, 0xD8);
    (data[2], data[3]) = (0x41, 0xFF);

    var raster = EsriRasterReader.FromParts(header, data);
    Assert.That((raster.Width, raster.Height, raster.BitsPerSample, raster.SampleType), Is.EqualTo((2160, 900, 16, EsriRasterSampleType.Signed)));
    Assert.That(raster.ReadBand(0)[..3], Is.EqualTo(new double[] { -9999, -191, 0 }));
    Assert.That(raster.IsNoData(-9999));
    Assert.That(raster.GeoTransform, Is.EqualTo(new[] { -180, 1 / 6d, 0, 90, 0, -1 / 6d }).Within(1e-9));

    // And only two bytes of it are what GDAL's tests come with.
    Assert.That(() => _Read(_WORLD_CLIM + ".bil"), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("cut off"));
  }

  [TestCase("", 4, 8, EsriRasterSampleType.Unsigned)]
  [TestCase("", 8, 16, EsriRasterSampleType.Unsigned)]
  [TestCase("", 16, 32, EsriRasterSampleType.Float)]
  [TestCase("nodata -1\n", 8, 16, EsriRasterSampleType.Signed)]
  [TestCase("nbits 32\n", 16, 32, EsriRasterSampleType.Unsigned)]
  [TestCase("pixeltype float\n", 16, 32, EsriRasterSampleType.Float)]
  [TestCase("pixeltype signedint\n", 4, 8, EsriRasterSampleType.Signed)]
  [Category("Unit")]
  public void WhatAHeaderLeavesOut_FollowsFromTheData(string rest, int size, int bits, EsriRasterSampleType type) {
    var raster = EsriRasterReader.FromParts("ncols 2\nnrows 2\n" + rest, new byte[size]);
    Assert.That((raster.BitsPerSample, raster.SampleType), Is.EqualTo((bits, type)));
  }

  [TestCase("nrows 2\n", "NCOLS")]
  [TestCase("nrows 2\nncols 0\n", "NCOLS 0")]
  [TestCase("nrows 2\nncols -3\n", "NCOLS -3")]
  [TestCase("nrows 2\nncols 2\nnbands 0\n", "NBANDS 0")]
  [TestCase("nrows 2\nncols 2\nnbits 12\n", "12 bits")]
  [TestCase("nrows 2\nncols 2\nnbits 64\npixeltype float\n", "64 bits")]
  [TestCase("nrows 2\nncols 2\nnbits 16\npixeltype float\n", "16 bits")]
  [TestCase("nrows 2\nncols 2\nlayout tiles\n", "tiles")]
  [TestCase("nrows 2\nncols 2\nskipbytes -1\n", "SKIPBYTES -1")]
  [TestCase("nrows 2\nncols 2\nxdim wide\n", "XDIM wide")]
  [TestCase("nrows 2147483647\nncols 2147483647\nnbands 65535\nnbits 32\n", "more than a picture can have")]
  [TestCase("nrows 40000\nncols 40000\nnbits 32\nnbands 65535\nskipbytes 2147483647\n", "cut off")]
  [TestCase("nrows 2\nncols 9\n", "cut off")]
  [Category("Unit")]
  public void WhatNoRasterCanHave_IsRefusedByName(string header, string named)
    => Assert.That(() => EsriRasterReader.FromParts(header, new byte[16]), Throws.InstanceOf<InvalidDataException>().With.Message.Contains(named));

  [Test]
  [Category("Unit")]
  public void RowSizesThatReachBeyondTheFile_AreIgnoredAsGdalDoes() {
    var raster = EsriRasterReader.FromParts("nrows 2\nncols 2\nnbits 8\nbandrowbytes 200\ntotalrowbytes 400\n", [1, 2, 3, 4]);
    Assert.That(raster.ReadBand(0), Is.EqualTo(new double[] { 1, 2, 3, 4 }));
  }

  [Test]
  [Category("Unit")]
  public void StatisticsFileOfThePaper_IsReadWithItsGaps() {
    var raster = new EsriRasterFileSource("""
      Image statistics file
      1 2 118 67 10
      Band 2 has linear contrast stretch parameters:
      2 23 251 112 23 80 90
      3 68 91 73 4
      Band 4 does not contain values for mean and standard deviation:
      4 126 198 # # 135 167
      """, null).Raster;
    Assert.That(raster.Statistics, Is.EqualTo(new EsriRasterStatistics[] {
      new(1, 2, 118, 67, 10), new(2, 23, 251, 112, 23, 80, 90), new(3, 68, 91, 73, 4), new(4, 126, 198, null, null, 135, 167),
    }));
  }

  [Test]
  [Category("Unit")]
  public void ColourMapOfThePaper_ColoursTheValuesAndLeavesOthersBlack() {
    var raster = new EsriRasterFileSource(null, """
      Colormap file for Soils map
      Entries are sorted in ascending order by pixel value.
      11 255 0 0 (red)
      16 255 165 0 (orange)
      99 160 32 240 (purple)
      """).Raster;
    var picture = EsriRasterFile.ToRawImage(raster);
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.Indexed8));
    Assert.That(picture.ToRgb24(), Is.EqualTo(new byte[] { 255, 0, 0, 255, 165, 0, 160, 32, 240, 0, 0, 0 }));
  }

  /// <summary>Four soils, with files beside them.</summary>
  private sealed record EsriRasterFileSource(string? Statistics, string? Colors) {
    public EsriRasterFile Raster => new(EsriRasterHeader.Parse("nrows 2\nncols 2\n"), [11, 16, 99, 12], false) { StatisticsText = this.Statistics, ColorMapText = this.Colors };
  }

  [Test]
  [Category("Unit")]
  public void ColourMapOfARealElevationModel_ColoursOnlyTheValuesItNames() {
    var raster = _Read("int16_rat.bil");
    Assert.That((raster.ColorMap.Count, raster.ColorMap[0]), Is.EqualTo((25, new EsriRasterColor(-500, 127, 40, 65))));
    Assert.That(raster.ColorMap[^1], Is.EqualTo(new EsriRasterColor(2000, 145, 97, 47)));

    var picture = EsriRasterFile.ToRawImage(raster).ToRgb24();
    var colors = raster.ColorMap.ToDictionary(static c => (double)c.Value);
    var values = raster.ReadBand(0);
    for (var i = 0; i < values.Length; ++i) {
      var color = colors.GetValueOrDefault(values[i]);
      Assert.That(picture[(i * 3)..(i * 3 + 3)], Is.EqualTo(new[] { color.Red, color.Green, color.Blue }), $"value {values[i]}");
    }
  }

  // ------------------------------------------------------------------------------------------
  // As pictures
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void WholeNumbersThatFit_AreShownAsTheyAre() {
    static RawImage Draw(EsriRasterSampleType type, int bits, params double[] values) => EsriRasterFile.ToRawImage(EsriRasterFile.Create(values.Length, 1, [values], type, bits));

    var bytes = Draw(EsriRasterSampleType.Unsigned, 8, 0, 7, 255);
    Assert.That((bytes.Format, Convert.ToHexString(bytes.PixelData)), Is.EqualTo((PixelFormat.Gray8, "0007FF")));
    var words = Draw(EsriRasterSampleType.Unsigned, 16, 0, 7, 65535);
    Assert.That((words.Format, Convert.ToHexString(words.PixelData)), Is.EqualTo((PixelFormat.Gray16, "00000007FFFF")));
    var heights = Draw(EsriRasterSampleType.Signed, 16, 0, 7, 8848);
    Assert.That((heights.Format, Convert.ToHexString(heights.PixelData)), Is.EqualTo((PixelFormat.Gray16, "000000072290")));
    var bits = Draw(EsriRasterSampleType.Unsigned, 4, 0, 7, 15);
    Assert.That((bits.Format, Convert.ToHexString(bits.PixelData)), Is.EqualTo((PixelFormat.Gray8, "0077FF")));
  }

  [Test]
  [Category("Unit")]
  public void OtherNumbers_AreSpreadAndGapsAreTransparent() {
    var fractions = EsriRasterFile.ToRawImage(EsriRasterFile.Create(4, 1, [[-1, 0, double.NaN, 1]], EsriRasterSampleType.Float, 32));
    Assert.That((fractions.Format, Convert.ToHexString(fractions.PixelData)), Is.EqualTo((PixelFormat.GrayAlpha32, "0000FFFF8000FFFF00000000FFFFFFFF")));
    var heights = EsriRasterFile.ToRawImage(EsriRasterFile.Create(3, 1, [[-9999, -10, 10]], EsriRasterSampleType.Signed, 16, noData: -9999));
    Assert.That((heights.Format, Convert.ToHexString(heights.PixelData)), Is.EqualTo((PixelFormat.GrayAlpha32, "000000000000FFFFFFFFFFFF")));
  }

  [TestCase(1, 1)]
  [TestCase(2, 2)]
  [TestCase(3, 1)]
  [TestCase(5, 6)]
  [Category("Unit")]
  public void BandsBecomePictures(int bands, int pictures) {
    var raster = EsriRasterFile.Create(2, 1, [.. Enumerable.Range(1, bands).Select(static b => new double[] { b, b * 10 })], EsriRasterSampleType.Unsigned, 8);
    Assert.That(EsriRasterFile.ImageCount(raster), Is.EqualTo(pictures));
    if (bands >= 3)
      Assert.That(EsriRasterFile.ToRawImage(raster).PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 10, 20, 30 }));

    if (bands != 3)
      for (var band = 1; band <= bands; ++band)
        Assert.That(EsriRasterFile.ToRawImage(raster, pictures - bands + band - 1).PixelData, Is.EqualTo(new[] { (byte)band, (byte)(band * 10) }));

    Assert.That(() => EsriRasterFile.ToRawImage(raster, pictures), Throws.InstanceOf<ArgumentOutOfRangeException>());
  }

  // ------------------------------------------------------------------------------------------
  // From pictures
  // ------------------------------------------------------------------------------------------

  private static IEnumerable<TestCaseData> Pictures() {
    static byte[] Palette(int count) => [.. Enumerable.Range(0, count * 3).Select(static i => (byte)(i * 7))];
    (string Name, RawImage Image)[] pictures = [
      ("grey", _Pattern(7, 5, PixelFormat.Gray8, 1, static i => i * 7)),
      ("grey with every value and a gap", _Pattern(257, 1, PixelFormat.GrayAlpha16, 2, static i => i >= 512 ? 0 : i % 2 == 0 ? i / 2 : 255)),
      ("grey 16", _Pattern(7, 5, PixelFormat.Gray16, 2, static i => i * 7)),
      ("grey 16, dark", _Pattern(3, 2, PixelFormat.Gray16, 2, static i => i % 2 * i)),
      ("grey 16 with gaps", _Pattern(5, 3, PixelFormat.GrayAlpha32, 4, static i => i / 4 % 3 == 0 ? 0 : i % 4 >= 2 ? 255 : i * 3)),
      ("grey 16 with every value and a gap", _Pattern(65537, 1, PixelFormat.GrayAlpha32, 4, static i => i >= 262144 ? 0 : (i % 4) switch { 0 => i / 4 >> 8, 1 => i / 4, _ => 255 })),
      ("colour", _Pattern(7, 5, PixelFormat.Rgb24, 3, static i => i * 7)),
      ("colour with gaps", _Pattern(5, 3, PixelFormat.Rgba32, 4, static i => i / 4 % 3 == 0 ? 0 : i % 4 == 3 ? 255 : i * 3)),
      ("colour with every grey and a gap", _Pattern(257, 1, PixelFormat.Rgba32, 4, static i => i >= 1024 ? 0 : i % 4 == 3 ? 255 : i / 4)),
      ("colour 48", _Pattern(5, 3, PixelFormat.Rgb48, 6, static i => i * 7)),
      ("colour 48 with gaps", _Pattern(5, 3, PixelFormat.Rgba64, 8, static i => i / 8 % 3 == 0 ? 0 : i % 8 >= 6 ? 255 : i * 3)),
      ("one pixel", _Picture(1, 1, PixelFormat.Gray8, 200)),
      ("palette", new() { Width = 5, Height = 3, Format = PixelFormat.Indexed8, PixelData = [.. Enumerable.Range(0, 15).Select(static i => (byte)i)], Palette = Palette(20), PaletteCount = 20 }),
      ("palette with gaps", new() {
        Width = 5, Height = 1, Format = PixelFormat.Indexed8, PixelData = [0, 1, 2, 3, 4], Palette = [9, 0, 0, 0, 0, 0, 0, 9, 0, 0, 0, 9, 0, 0, 0], PaletteCount = 5, AlphaTable = [255, 0, 255, 255, 0],
      }),
      ("bilevel", new() { Width = 9, Height = 2, Format = PixelFormat.Indexed1, PixelData = [0xA5, 0x80, 0x5A, 0], Palette = [255, 255, 255, 0, 0, 0], PaletteCount = 2 }),
    ];

    foreach (var extension in new[] { ".bil", ".bip", ".bsq", ".flt", ".hdr" })
      foreach (var (name, image) in pictures)
        yield return new TestCaseData(image, extension).SetName($"{{m}}({name}, {extension})");
  }

  [TestCaseSource(nameof(Pictures))]
  [Category("Unit")]
  public void PicturesWrittenAndRead_AreTheSame(RawImage picture, string extension) {
    var file = this._File("picture" + extension);
    Assert.That(FormatRegistry.Write(picture, ImageFormat.EsriRaster, file));
    Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.EsriRaster));

    var again = FormatRegistry.Read(file)!;
    Assert.That((again.Width, again.Height), Is.EqualTo((picture.Width, picture.Height)));
    var deep = !picture.IsIndexed && RawPixelFormats.Get(picture.Format).ComponentBitDepth > 8;
    byte[] Pixels(RawImage image) => deep ? image.EnsureFormat(PixelFormat.Rgba64).PixelData : image.ToRgba32();

    // A pixel without data has no colour to compare.
    var (expected, actual) = (Pixels(picture), Pixels(again));
    var size = deep ? 8 : 4;
    for (var at = 0; at < expected.Length; at += size)
      if (expected.AsSpan(at + size - size / 4, size / 4).IndexOfAnyExcept((byte)0) < 0)
        expected.AsSpan(at, size).Clear();

    Assert.That(actual, Is.EqualTo(expected));
    Assert.That(this._File("picture.hdr").Exists);
  }

  [Test]
  [Category("Unit")]
  public void TheNameSaysTheLayout() {
    var picture = _Picture(2, 1, PixelFormat.Rgb24, 1, 2, 3, 4, 5, 6);
    foreach (var (extension, data) in new[] { (".bil", "010402050306"), (".bip", "010203040506"), (".bsq", "010402050306") }) {
      var raster = EsriRasterFile.FromRawImage(picture, new("x" + extension));
      Assert.That((raster.Header.Layout.ToString(), Convert.ToHexString(raster.Data)), Is.EqualTo((extension[1..2].ToUpperInvariant() + extension[2..], data)));
    }

    Assert.That(EsriRasterFile.FromRawImage(picture, new("x.flt")).SampleType, Is.EqualTo(EsriRasterSampleType.Float));
  }

  [Test]
  [Category("Unit")]
  public void FloatingPointPictures_KeepTheirNumbers() {
    var pixels = new byte[12];
    MemoryMarshal.Cast<float, byte>(new[] { -0.25f, 1e10f, 0.1f }).CopyTo(pixels);
    var raster = EsriRasterFile.FromRawImage(_Picture(3, 1, PixelFormat.GrayF32, pixels));
    Assert.That((raster.SampleType, raster.BitsPerSample), Is.EqualTo((EsriRasterSampleType.Float, 32)));
    Assert.That(raster.ReadBand(0), Is.EqualTo(new double[] { -0.25f, 1e10f, 0.1f }));
  }

  [TestCase("written-heights.bil", 0)]
  [TestCase("written-gray16.bil", 0)]
  [TestCase("gdal-int8.bil", 0)]
  [TestCase("gdal-nbits1.bil", 0)]
  [TestCase("spec-1bit.bil", 0)]
  [TestCase("ehdr10.bil", 1e-5)]
  [TestCase("float32.bil", 1e-4)]
  [Category("Unit")]
  public void ARasterConvertedByWayOfAPng_GetsItsValuesTypeAndPlaceBack(string name, double tolerance) {
    var raster = _Read(name);
    var png = FormatRegistry.Write(EsriRasterFile.ToRawImage(raster), ImageFormat.Png)!;
    var again = EsriRasterFile.FromRawImage(FormatRegistry.Read(png)!);
    Assert.That((again.SampleType, again.BitsPerSample, again.Header.NoData), Is.EqualTo((raster.SampleType, raster.BitsPerSample, raster.Header.NoData)));
    Assert.That(again.ReadBand(0), Is.EqualTo(raster.ReadBand(0)).Within(tolerance));
    Assert.That(again.GeoTransform, raster.GeoTransform == null ? Is.Null : Is.EqualTo(raster.GeoTransform).Within(1e-9));
    Assert.That(again.Projection, Is.EqualTo(raster.Projection));
  }

  [Test]
  [Category("Unit")]
  public void WritingOverARaster_LeavesNoColoursOfTheOldOne() {
    var coloured = new EsriRasterFileSource("1 11 99 0 0\n", "11 255 0 0\n").Raster;
    var file = this._Write(coloured, "soil.bil");
    this._Put("soil.prj", "GEOGCS[]"u8.ToArray());
    Assert.That(this._File("soil.clr").Exists && this._File("soil.stx").Exists);

    this._Write(EsriRasterFile.FromRawImage(_Picture(2, 1, PixelFormat.Gray8, 11, 12)), file.Name);
    Assert.That(this._File("soil.clr").Exists, Is.False);
    Assert.That(this._File("soil.stx").Exists, Is.False);
    Assert.That(this._File("soil.prj").Exists, "a projection may belong to something else of that name");
    Assert.That(FormatRegistry.Read(file)!.PixelData, Is.EqualTo(new byte[] { 11, 12 }));

    // And a file that is no colour map at all is not touched.
    File.WriteAllText(this._File("soil.clr").FullName, "notes");
    this._Write(EsriRasterFile.FromRawImage(_Picture(2, 1, PixelFormat.Gray8, 11, 12)), file.Name);
    Assert.That(File.ReadAllText(this._File("soil.clr").FullName), Is.EqualTo("notes"));
  }

  [Test]
  [Category("Unit")]
  public void WhatDoesNotFitASample_IsRefused() {
    Assert.That(() => EsriRasterFile.Create(1, 1, [[256]], EsriRasterSampleType.Unsigned, 8), Throws.ArgumentException);
    Assert.That(() => EsriRasterFile.Create(1, 1, [[double.NaN]], EsriRasterSampleType.Signed, 16), Throws.ArgumentException);
    Assert.That(() => EsriRasterFile.Create(2, 1, [[1]], EsriRasterSampleType.Signed, 16), Throws.ArgumentException);
    Assert.That(() => EsriRasterFile.Create(1, 1, [[1]], EsriRasterSampleType.Float, 16), Throws.ArgumentException);
    Assert.That(() => EsriRasterFile.Create(1, 1, [[1]], EsriRasterSampleType.Unsigned, 24), Throws.ArgumentException);
  }

  [TestCase(1)]
  [TestCase(3)]
  [TestCase(7)]
  [Category("Unit")]
  public void PackedSamples_AreWrittenAndReadInEveryLayout(int bits) {
    var random = new Random(bits);
    foreach (var layout in Enum.GetValues<EsriRasterLayout>())
      foreach (var type in new[] { EsriRasterSampleType.Unsigned, EsriRasterSampleType.Signed }) {
        var least = type == EsriRasterSampleType.Signed ? -(1 << (bits - 1)) : 0;
        double[][] bands = [.. Enumerable.Range(0, 3).Select(_ => Enumerable.Range(0, 55).Select(_ => (double)(least + random.Next(1 << bits))).ToArray())];
        var raster = EsriRasterFile.Create(11, 5, bands, type, bits, layout);
        Assert.That(_Values(EsriRasterReader.FromParts(raster.Header.Text, raster.Data)), Is.EqualTo(bands.SelectMany(static b => b)), $"{layout} {type}");
      }
  }
}
