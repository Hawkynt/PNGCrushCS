using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.ErdasImagine.Tests;

/// <summary>Every fixture read here, held to what GDAL 3.13.3 decodes from it.</summary>
/// <remarks>
/// The expectations are in <c>Fixtures/ErdasImagine/expected.tsv</c>, captured by <c>capture_oracle.py</c>
/// with GDAL's Python bindings; the fixtures are GDAL's own test files and files GDAL's HFA driver wrote
/// (see the notice beside them). Samples are compared by the SHA-256 of the array GDAL returned, so a
/// match is a match of every sample in every layer and overview.
/// </remarks>
[TestFixture]
public sealed class ErdasImagineOracleTests {

  internal static string FixturePath(string name) {
    var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "ErdasImagine", name);
    Assert.That(File.Exists(path), Is.True, $"Test fixture missing: {path}");
    return path;
  }

  private static Dictionary<string, Dictionary<string, string>>? _expected;

  private static Dictionary<string, Dictionary<string, string>> _Expected {
    get {
      if (_expected != null)
        return _expected;

      var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ErdasImagine", "expected.tsv");
      var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
      foreach (var line in File.ReadAllLines(path)) {
        var parts = line.Split('\t');
        if (parts.Length != 3)
          continue;

        if (!result.TryGetValue(parts[0], out var entries))
          result[parts[0]] = entries = new(StringComparer.Ordinal);
        entries[parts[1]] = parts[2];
      }

      return _expected = result;
    }
  }

  private static IEnumerable<string> ReadableFiles()
    => _Expected.Where(static f => !f.Value.Any(static e => e.Key.EndsWith(".read", StringComparison.Ordinal))).Select(static f => f.Key).OrderBy(static n => n, StringComparer.Ordinal);

  private static IEnumerable<string> RefusedFiles()
    => _Expected.Where(static f => f.Value.Any(static e => e.Key.EndsWith(".read", StringComparison.Ordinal))).Select(static f => f.Key).OrderBy(static n => n, StringComparer.Ordinal);

  private static string _Sha(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

  private static string _GdalType(ErdasImagineDataType type) => type switch {
    ErdasImagineDataType.U1 or ErdasImagineDataType.U2 or ErdasImagineDataType.U4 or ErdasImagineDataType.U8 => "Byte",
    ErdasImagineDataType.S8 => "Int8",
    ErdasImagineDataType.U16 => "UInt16",
    ErdasImagineDataType.S16 => "Int16",
    ErdasImagineDataType.U32 => "UInt32",
    ErdasImagineDataType.S32 => "Int32",
    ErdasImagineDataType.F32 => "Float32",
    ErdasImagineDataType.F64 => "Float64",
    ErdasImagineDataType.C64 => "CFloat32",
    _ => "CFloat64",
  };

  private static double _Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

  private static double[] _Numbers(string text) => text.Split(' ').Select(_Number).ToArray();

  private static void _AssertClose(double actual, double expected, string what)
    => Assert.That(actual, Is.EqualTo(expected).Within(Math.Max(1e-9, Math.Abs(expected) * 1e-12)), what);

  [Test]
  [Category("Unit")]
  public void TheOracleCoversEveryFixtureKind() {
    Assert.That(ReadableFiles().Count(), Is.GreaterThanOrEqualTo(25));
    Assert.That(RefusedFiles(), Is.EquivalentTo(new[] { "F0116231.aux", "fg118-91.aux", "poc_14547.img" }));
  }

  [TestCaseSource(nameof(ReadableFiles))]
  [Category("Unit")]
  public void ReadsWhatGdalReads(string name) {
    var expect = _Expected[name];
    var file = ErdasImagineReader.FromFile(new(FixturePath(name)));

    Assert.Multiple(() => {
      Assert.That($"{file.Width}x{file.Height}x{file.Layers.Count}", Is.EqualTo(expect["size"]), "size");

      if (expect.TryGetValue("geotransform", out var gt)) {
        Assert.That(file.GeoTransform, Is.Not.Null, "geotransform");
        var expected = _Numbers(gt);
        for (var i = 0; i < 6; ++i)
          _AssertClose(file.GeoTransform![i], expected[i], $"geotransform[{i}]");
      } else
        Assert.That(file.GeoTransform, Is.Null, "GDAL has no geotransform");

      if (expect.TryGetValue("crs.semimajor", out var a) && file.Projection != null)
        Assert.That(file.Projection.SemiMajorAxis, Is.EqualTo(_Number(a)).Within(1e-3), "semi-major axis");

      foreach (var (key, value) in expect.Where(static e => e.Key.StartsWith("metadata.", StringComparison.Ordinal))) {
        var item = key["metadata.".Length..];

        // GDAL's own default, not something in the file.
        if (item == "AREA_OR_POINT")
          continue;

        Assert.That(file.Metadata, Does.Contain(new KeyValuePair<string, string>(item, value)), key);
      }

      for (var i = 0; i < file.Layers.Count; ++i)
        _AssertLayer(file.Layers[i], expect, $"band{i + 1}.");
    });
  }

  private static void _AssertLayer(ErdasImagineLayer layer, Dictionary<string, string> expect, string prefix) {
    string? Get(string key) => expect.GetValueOrDefault(prefix + key);

    Assert.That(_GdalType(layer.DataType), Is.EqualTo(Get("type")), prefix + "type");
    Assert.That(layer.Name, Is.EqualTo(Get("name")), prefix + "name");
    Assert.That(HfaSamples.IsSubByte(layer.DataType) ? HfaSamples.BitsOf(layer.DataType).ToString(CultureInfo.InvariantCulture) : null, Is.EqualTo(Get("nbits")), prefix + "nbits");
    Assert.That(layer.Compressed ? "RLE" : null, Is.EqualTo(Get("compression")), prefix + "compression");
    Assert.That(layer.Thematic ? "thematic" : "athematic", Is.EqualTo(Get("LAYER_TYPE")), prefix + "LAYER_TYPE");
    Assert.That(layer.NoData, Is.EqualTo(Get("nodata") is { } nd ? _Number(nd) : null), prefix + "nodata");
    Assert.That(_Sha(layer.Samples), Is.EqualTo(Get("sha256")), prefix + "samples");

    if (Get("STATISTICS_MINIMUM") is { } minimum) {
      Assert.That(layer.Statistics, Is.Not.Null, prefix + "statistics");
      var s = layer.Statistics!.Value;
      Assert.That(s.Minimum, Is.EqualTo(_Number(minimum)).Within(1e-9), prefix + "minimum");
      Assert.That(s.Maximum, Is.EqualTo(_Number(Get("STATISTICS_MAXIMUM")!)).Within(1e-9), prefix + "maximum");
      Assert.That(s.Mean, Is.EqualTo(_Number(Get("STATISTICS_MEAN")!)).Within(1e-9), prefix + "mean");
      Assert.That(s.StandardDeviation, Is.EqualTo(_Number(Get("STATISTICS_STDDEV")!)).Within(1e-9), prefix + "stddev");
    }

    if (Get("STATISTICS_HISTONUMBINS") is { } bins)
      Assert.That(layer.Histogram?.Length, Is.EqualTo(int.Parse(bins, CultureInfo.InvariantCulture)), prefix + "histogram bins");

    if (Get("colortable") is { } colorTable) {
      var table = layer.ColorTable;
      Assert.That(table, Is.Not.Null, prefix + "colortable");
      var rgba = new byte[table!.Count * 4];
      for (var i = 0; i < table.Count; ++i) {
        rgba[i * 4] = ErdasImagineColorTable.ToByte(table.Red[i]);
        rgba[i * 4 + 1] = ErdasImagineColorTable.ToByte(table.Green[i]);
        rgba[i * 4 + 2] = ErdasImagineColorTable.ToByte(table.Blue[i]);
        rgba[i * 4 + 3] = ErdasImagineColorTable.ToByte(table.Opacity[i]);
      }

      Assert.That($"{table.Count} {_Sha(rgba)}", Is.EqualTo(colorTable), prefix + "colortable");
    } else
      Assert.That(layer.ColorTable, Is.Null, prefix + "no colortable");

    var overviews = expect.Keys.Count(k => k.StartsWith(prefix + "overview", StringComparison.Ordinal) && k.EndsWith(".size", StringComparison.Ordinal));
    Assert.That(layer.Overviews, Has.Count.EqualTo(overviews), prefix + "overviews");
    for (var k = 0; k < Math.Min(overviews, layer.Overviews.Count); ++k) {
      var overview = layer.Overviews[k];
      Assert.That($"{overview.Width}x{overview.Height}", Is.EqualTo(Get($"overview{k}.size")), $"{prefix}overview{k}.size");
      Assert.That(_Sha(overview.Samples), Is.EqualTo(Get($"overview{k}.sha256")), $"{prefix}overview{k}.samples");
    }
  }

  [TestCaseSource(nameof(RefusedFiles))]
  [Category("Unit")]
  public void RefusesWhatGdalCannotRead(string name) {
    var path = FixturePath(name);
    var error = Assert.Throws<InvalidDataException>(() => ErdasImagineReader.FromFile(new(path)));
    Assert.That(error!.Message, Is.Not.Empty);
    Assert.That(FormatRegistry.Read(new FileInfo(path)), Is.Null, "nothing else claims it either");
  }

  [TestCase("F0116231.aux")]
  [TestCase("fg118-91.aux")]
  [Category("Unit")]
  public void AnAuxiliaryFileIsRefusedByTheNameOfTheRasterItDescribes(string name) {
    var expect = _Expected[name];
    var error = Assert.Throws<InvalidDataException>(() => ErdasImagineReader.FromFile(new(FixturePath(name))));
    Assert.That(error!.Message, Does.Contain("auxiliary"));

    // Its structure is still what GDAL sees: the size and, where there is one, the affine transform.
    var structure = ErdasImagineReader.ReadStructure(File.ReadAllBytes(FixturePath(name)));
    Assert.That($"{structure.Width}x{structure.Height}x{structure.Layers.Count}", Is.EqualTo(expect["size"]));
    if (expect.TryGetValue("geotransform", out var gt)) {
      var expected = _Numbers(gt);
      for (var i = 0; i < 6; ++i)
        _AssertClose(structure.GeoTransform![i], expected[i], $"geotransform[{i}]");
    }
  }

  [TestCaseSource(nameof(ReadableFiles))]
  [Category("Unit")]
  public void EveryPageComposesAndTheInfoAgrees(string name) {
    var path = FixturePath(name);
    var file = ErdasImagineReader.FromFile(new(path));
    var count = ErdasImagineFile.ImageCount(file);
    for (var page = 0; page < count; ++page) {
      var image = ErdasImagineFile.ToRawImage(file, page);
      Assert.That(image.HasEnoughPixelData, Is.True, $"page {page}");
      if (page == 0)
        Assert.That((image.Width, image.Height), Is.EqualTo((file.Width, file.Height)));
      else
        Assert.That((image.Width, image.Height), Is.EqualTo((file.Layers[0].Overviews[page - 1].Width, file.Layers[0].Overviews[page - 1].Height)));
    }

    var info = ErdasImagineFile.ReadImageInfo(File.ReadAllBytes(path));
    Assert.That(info, Is.Not.Null);
    var composite = ErdasImagineFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That((info!.Value.Width, info.Value.Height), Is.EqualTo((file.Width, file.Height)));
      Assert.That(info.Value.Compression, Is.EqualTo(file.Layers.Any(static l => l.Compressed) ? "RLE" : "None"));

      // Overviews from a companion .rrd are only known when the file is opened by path.
      if (!File.Exists(Path.ChangeExtension(path, ".rrd")))
        Assert.That(info.Value.FrameCount, Is.EqualTo(count));
      Assert.That(info.Value.BitsPerPixel, Is.EqualTo(RawPixelFormatsBits(composite)));
    });
  }

  private static int RawPixelFormatsBits(RawImage image) => image.Format switch {
    PixelFormat.Indexed8 or PixelFormat.Gray8 => 8,
    PixelFormat.Gray16 or PixelFormat.GrayAlpha16 => 16,
    PixelFormat.Rgb24 => 24,
    PixelFormat.Rgba32 or PixelFormat.GrayAlpha32 or PixelFormat.GrayF32 => 32,
    PixelFormat.Rgb48 => 48,
    PixelFormat.Rgba64 or PixelFormat.GrayAlphaF32 => 64,
    PixelFormat.RgbF32 => 96,
    PixelFormat.RgbaF32 => 128,
    _ => -1,
  };

  [Test]
  [Category("Unit")]
  public void ThePaletteOfAThematicLayerIsGdals() {
    var file = ErdasImagineReader.FromFile(new(FixturePath("pct_u8.img")));
    var image = ErdasImagineFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That(image.Format, Is.EqualTo(PixelFormat.Indexed8));
      Assert.That(image.PaletteCount, Is.EqualTo(16));
      Assert.That(image.PixelData, Is.EqualTo(file.Layers[0].Samples));

      // make_fixtures.py: entry i is (17i, 255 - 16i, 53i mod 256, 0 for entry 0 else 255).
      for (var i = 0; i < 16; ++i)
        Assert.That(image.Palette![(i * 3)..(i * 3 + 3)], Is.EqualTo(new[] { (byte)(i * 17), (byte)(255 - i * 16), (byte)(i * 53 % 256) }), $"entry {i}");
      Assert.That(image.AlphaTable![0], Is.EqualTo(0));
      Assert.That(image.AlphaTable[1..], Is.All.EqualTo(255));
    });
  }

  [Test]
  [Category("Unit")]
  public void AThreeLayerFileIsRgbAndItsSpillIsReadByPath() {
    var file = ErdasImagineReader.FromFile(new(FixturePath("spill_rgb.img")));
    var image = ErdasImagineFile.ToRawImage(file);
    Assert.That(image.Format, Is.EqualTo(PixelFormat.Rgb24));
    for (var i = 0; i < file.Width * file.Height; i += 97)
    for (var c = 0; c < 3; ++c)
      Assert.That(image.PixelData[i * 3 + c], Is.EqualTo(file.Layers[c].Samples[i]));

    // Opened by the spill's own name, the raster beside it is what is read.
    var bySpill = ErdasImagineReader.FromFile(new(FixturePath("spill_rgb.ige")));
    Assert.That(bySpill.Layers[2].Samples, Is.EqualTo(file.Layers[2].Samples));

    // From bytes alone there is no spill to read, and the refusal says how to read it.
    var error = Assert.Throws<InvalidDataException>(() => ErdasImagineReader.FromBytes(File.ReadAllBytes(FixturePath("spill_rgb.img"))));
    Assert.That(error!.Message, Does.Contain("spill"));
  }

  [Test]
  [Category("Unit")]
  public void AnOverviewFileOnItsOwnIsRefused() {
    var error = Assert.Throws<InvalidDataException>(() => ErdasImagineReader.FromFile(new(FixturePath("ovr_rrd.rrd"))));
    Assert.That(error!.Message, Does.Contain("ovr_rrd.img"));
  }

  [Test]
  [Category("Unit")]
  public void OverviewsFromAnRrdArePagesWhenReadByPath() {
    var file = ErdasImagineReader.FromFile(new(FixturePath("ovr_rrd.img")));
    Assert.That(ErdasImagineFile.ImageCount(file), Is.EqualTo(3));
    var half = ErdasImagineFile.ToRawImage(file, 1);
    Assert.That((half.Width, half.Height), Is.EqualTo((50, 35)));
    Assert.That(half.PixelData, Is.EqualTo(file.Layers[0].Overviews[0].Samples));
    Assert.Throws<ArgumentOutOfRangeException>(() => ErdasImagineFile.ToRawImage(file, 3));
  }

  [Test]
  [Category("Unit")]
  public void GeoreferencingAndMetadataReachTheRawImage() {
    var file = ErdasImagineReader.FromFile(new(FixturePath("meta.img")));
    var entries = ErdasImagineFile.ToRawImage(file).Metadata!.TextEntries!.ToDictionary(static e => e.Keyword, static e => e.Text);
    Assert.Multiple(() => {
      Assert.That(entries["Title"], Is.EqualTo("Fixture with dataset metadata"));
      Assert.That(entries["Author"], Is.EqualTo("PNGCrushCS test suite"));
      Assert.That(entries["HFA:GeoTransform"], Is.EqualTo("500000 30 0 5300000 0 -30"));
      Assert.That(entries["HFA:MapInfo.proName"], Is.EqualTo(file.MapInfo!.ProjectionName));
      Assert.That(entries["HFA:Projection.proZone"], Is.EqualTo("32"));
      Assert.That(entries, Does.ContainKey("HFA:Datum.datumname"));
    });
  }
}
