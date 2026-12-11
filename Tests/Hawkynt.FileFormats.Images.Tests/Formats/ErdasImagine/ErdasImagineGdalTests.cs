using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.ErdasImagine.Tests;

/// <summary>GDAL, where it is installed, reads every kind of file the writer makes and gets every sample back.</summary>
/// <remarks>
/// <c>gdal_translate</c> converts the written file to ENVI, whose data file is the bands' raw samples one after
/// the other, so the comparison is exact for every pixel type; <c>gdalinfo -json</c> answers for the
/// georeferencing, no-data, colour table and metadata. Without GDAL on the machine these are ignored —
/// CI installs only FFmpeg — and the fixtures GDAL itself wrote hold the reader to it everywhere.
/// </remarks>
[TestFixture]
[Category("Oracle")]
public sealed class ErdasImagineGdalTests {

  private static string _Tool(string name, string variable) {
    var configured = Environment.GetEnvironmentVariable(variable);
    if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
      return Path.Combine(Path.GetDirectoryName(configured)!, name);

    return name;
  }

  private static (int Exit, string Output, string Error) _Run(string tool, params string[] arguments) {
    using var process = ExternalTool.StartOrIgnore(_Tool(tool, "GDAL_TRANSLATE"), string.Join(" ", arguments.Select(static a => "\"" + a + "\"")));
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(60_000)) {
      process.Kill();
      Assert.Fail($"{tool} did not finish");
    }

    return (process.ExitCode, output.Result, error.Result);
  }

  /// <summary>The samples GDAL reads, band after band; s8 goes through Int16, which ENVI can hold and Int8 it cannot.</summary>
  private static byte[] _Samples(string path, DirectoryInfo directory, bool widen = false) {
    var output = Path.Combine(directory.FullName, Path.GetFileNameWithoutExtension(path) + ".bin");
    string[] arguments = widen
      ? ["-q", "--config", "GDAL_PAM_ENABLED", "NO", "-ot", "Int16", "-of", "ENVI", path, output]
      : ["-q", "--config", "GDAL_PAM_ENABLED", "NO", "-of", "ENVI", path, output];
    var (exit, _, error) = _Run("gdal_translate", arguments);
    Assert.That(exit, Is.EqualTo(0), error);
    return File.ReadAllBytes(output);
  }

  private static JsonElement _Info(string path) {
    var (exit, output, error) = _Run("gdalinfo", "--config", "GDAL_PAM_ENABLED", "NO", "-json", path);
    Assert.That(exit, Is.EqualTo(0), error);
    return JsonDocument.Parse(output).RootElement;
  }

  private static IEnumerable<TestCaseData> Files() {
    foreach (var type in Enum.GetValues<ErdasImagineDataType>())
      yield return new TestCaseData(type, false, false).SetName($"{{m}}({type})");

    foreach (var type in new[] { ErdasImagineDataType.U1, ErdasImagineDataType.U4, ErdasImagineDataType.U8, ErdasImagineDataType.S16, ErdasImagineDataType.U32, ErdasImagineDataType.F32 })
      yield return new TestCaseData(type, true, false).SetName($"{{m}}({type}, compressed)");

    yield return new TestCaseData(ErdasImagineDataType.U8, false, true).SetName("{m}(U8, spill)");
    yield return new TestCaseData(ErdasImagineDataType.S16, false, true).SetName("{m}(S16, spill)");
  }

  [TestCaseSource(nameof(Files))]
  public void GdalReadsEverySampleTheWriterWrote(ErdasImagineDataType type, bool compressed, bool spill) {
    var directory = Directory.CreateTempSubdirectory("hfagdal");
    try {
      var layers = Enumerable.Range(0, 3)
        .Select(i => ErdasImagineRoundTripTests.Layer(type, 83, 70, 11 * i + 1, i == 0 || spill ? 64 : 32, flat: compressed, name: $"Layer_{i + 1}"))
        .ToArray();
      var file = new ErdasImagineFile {
        Width = 83, Height = 70, Layers = layers, Compressed = compressed, SpillFileName = spill ? "written.ige" : null,
      };

      var target = new FileInfo(Path.Combine(directory.FullName, "written.img"));
      File.WriteAllBytes(target.FullName, ErdasImagineWriter.ToBytes(file));
      ErdasImagineWriter.WriteCompanions(file, target);

      var expected = layers.SelectMany(static l => l.Samples).ToArray();
      if (type == ErdasImagineDataType.S8)
        expected = expected.SelectMany(static b => BitConverter.GetBytes((short)(sbyte)b)).ToArray();
      Assert.That(_Samples(target.FullName, directory, widen: type == ErdasImagineDataType.S8), Is.EqualTo(expected));

      var info = _Info(target.FullName);
      var bands = info.GetProperty("bands");
      Assert.That(bands.GetArrayLength(), Is.EqualTo(3));
      Assert.That(bands[1].GetProperty("description").GetString(), Is.EqualTo("Layer_2"));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  public void GdalSeesTheGeoreferencingNoDataColoursAndMetadata() {
    var directory = Directory.CreateTempSubdirectory("hfagdal");
    try {
      var source = ErdasImagineReader.FromFile(new(ErdasImagineOracleTests.FixturePath("s16.img")));
      var pct = ErdasImagineReader.FromFile(new(ErdasImagineOracleTests.FixturePath("pct_u8.img")));
      var file = new ErdasImagineFile {
        Width = pct.Width, Height = pct.Height, Layers = pct.Layers,
        MapInfo = source.MapInfo, Projection = source.Projection, Datum = source.Datum, PeCoordinateSystem = source.PeCoordinateSystem,
        Metadata = [new("Title", "Written here"), new("Remark", "two words")],
      };

      var target = Path.Combine(directory.FullName, "georef.img");
      File.WriteAllBytes(target, ErdasImagineWriter.ToBytes(new() {
        Width = file.Width, Height = file.Height, MapInfo = file.MapInfo, Projection = file.Projection, Datum = file.Datum,
        PeCoordinateSystem = file.PeCoordinateSystem, Metadata = file.Metadata,
        Layers = [new() {
          Name = "Layer_1", Width = file.Width, Height = file.Height, DataType = pct.Layers[0].DataType, Thematic = true,
          Samples = pct.Layers[0].Samples, ColorTable = pct.Layers[0].ColorTable, NoData = 7,
        }],
      }));

      var info = _Info(target);
      var transform = info.GetProperty("geoTransform").EnumerateArray().Select(static v => v.GetDouble()).ToArray();
      Assert.That(transform, Is.EqualTo(source.GeoTransform).Within(1e-9));
      Assert.That(info.GetProperty("coordinateSystem").GetProperty("wkt").GetString(), Does.Contain("32N"));
      var metadata = info.GetProperty("metadata").GetProperty("");
      Assert.That(metadata.GetProperty("Title").GetString(), Is.EqualTo("Written here"));
      Assert.That(metadata.GetProperty("Remark").GetString(), Is.EqualTo("two words"));

      var band = info.GetProperty("bands")[0];
      Assert.That(band.GetProperty("noDataValue").GetDouble(), Is.EqualTo(7));
      var entries = band.GetProperty("colorTable").GetProperty("entries");
      Assert.That(entries.GetArrayLength(), Is.EqualTo(16));
      for (var i = 0; i < 16; ++i) {
        var entry = entries[i].EnumerateArray().Select(static v => v.GetInt32()).ToArray();
        Assert.That(entry, Is.EqualTo(new[] { i * 17, 255 - i * 16, i * 53 % 256, i == 0 ? 0 : 255 }), $"entry {i}");
      }
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  public void GdalTurnsAWrittenPictureIntoTheSamePng() {
    var directory = Directory.CreateTempSubdirectory("hfagdal");
    try {
      var data = new byte[61 * 47 * 4];
      new Random(5).NextBytes(data);
      var source = new FileFormat.Core.RawImage { Width = 61, Height = 47, Format = FileFormat.Core.PixelFormat.Rgba32, PixelData = data };
      var target = Path.Combine(directory.FullName, "picture.img");
      File.WriteAllBytes(target, ErdasImagineWriter.ToBytes(ErdasImagineFile.FromRawImage(source)));

      var png = Path.Combine(directory.FullName, "picture.png");
      var (exit, _, error) = _Run("gdal_translate", "-q", "--config", "GDAL_PAM_ENABLED", "NO", "-of", "PNG", target, png);
      Assert.That(exit, Is.EqualTo(0), error);
      var back = Hawkynt.FileFormats.Images.FormatRegistry.Read(new FileInfo(png))!;
      Assert.That(back.Format, Is.EqualTo(FileFormat.Core.PixelFormat.Rgba32).Or.EqualTo(FileFormat.Core.PixelFormat.Bgra32));
      var rgba = FileFormat.Core.RawImageExtensions.EnsureFormat(back, FileFormat.Core.PixelFormat.Rgba32);
      Assert.That(rgba.PixelData, Is.EqualTo(data));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  public void TheCapturedOracleStillMatchesTheInstalledGdal() {
    var path = ErdasImagineOracleTests.FixturePath("87test.img");
    var info = _Info(path);
    Assert.That(info.GetProperty("size").EnumerateArray().Select(static v => v.GetInt32()), Is.EqualTo(new[] { 32, 24 }));
    Assert.That(info.GetProperty("bands")[0].GetProperty("noDataValue").GetDouble().ToString(CultureInfo.InvariantCulture), Is.EqualTo("0"));
  }
}
