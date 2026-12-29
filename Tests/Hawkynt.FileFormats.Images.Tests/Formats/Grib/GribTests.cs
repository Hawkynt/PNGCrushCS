using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Grib.Tests;

[TestFixture]
public sealed class GribTests {

  internal static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "GribFixtures", name);

  internal static IEnumerable<string> Fixtures => Directory.GetFiles(Fixture(""), "*.gr*");

  internal static byte[] Bytes(string name) => File.ReadAllBytes(Fixture(name));

  internal static GribFile Read(string name) => GribReader.FromSpan(Bytes(name));

  internal static RawImage Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample, params (string Keyword, string Text)[] texts) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray(),
    Metadata = new() { TextEntries = [.. texts.Select(static t => new TextMetadataEntry(t.Keyword, t.Text))] },
  };

  private static GribFile _Again(GribFile file) => GribReader.FromSpan(GribWriter.ToBytes(file));

  private static string? _Text(RawImage image, string name) => image.Metadata?.TextEntries?.Where(e => e.Keyword == "GRIB." + name).Select(static e => e.Text).FirstOrDefault();

  // ------------------------------------------------------------------------------------------
  // Against ecCodes and GDAL
  // ------------------------------------------------------------------------------------------

  /// <summary>One field as ecCodes and GDAL read it; capture_oracle.py says how.</summary>
  public sealed record Expected(string Name, int Field, string[] Columns) {

    public override string ToString() => $"{this.Name}:{this.Field}";
  }

  private static IEnumerable<Expected> _Expected() => File.ReadLines(Fixture("expected.tsv")).Select(static line => {
    var columns = line.Split('\t');
    return new Expected(columns[0], int.Parse(columns[1], CultureInfo.InvariantCulture), columns);
  });

  private static string _Digest(double[] values) => Convert.ToHexString(SHA256.HashData(values.SelectMany(static v => BitConverter.GetBytes(double.IsNaN(v) ? 0f : (float)v + 0f)).ToArray())).ToLowerInvariant();

  private static readonly Dictionary<string, GribPacking> _packings = new() {
    ["grid_simple"] = GribPacking.Simple,
    ["grid_complex"] = GribPacking.Complex,
    ["grid_complex_spatial_differencing"] = GribPacking.SpatialDifferencing,
    ["grid_ieee"] = GribPacking.IeeeFloat,
    ["grid_jpeg"] = GribPacking.Jpeg2000,
    ["grid_png"] = GribPacking.Png,
    ["grid_ccsds"] = GribPacking.Ccsds,
    ["grid_run_length"] = GribPacking.RunLength,
    ["grid_simple_log_preprocessing"] = GribPacking.Logarithmic,
    ["grid_second_order_row_by_row"] = GribPacking.SecondOrderRowByRow,
    ["grid_second_order_constant_width"] = GribPacking.SecondOrderConstantWidth,
    ["grid_second_order_general_grib1"] = GribPacking.SecondOrderGeneral,
    ["grid_second_order"] = GribPacking.SecondOrderExtended,
    ["grid_second_order_no_SPD"] = GribPacking.SecondOrderExtended,
    ["grid_second_order_SPD1"] = GribPacking.SecondOrderExtended,
    ["grid_second_order_SPD3"] = GribPacking.SecondOrderExtended,
  };

  [TestCaseSource(nameof(_Expected))]
  public void Fields_AreWhatTheOraclesRead(Expected expected) {
    var field = Read(expected.Name).Fields[expected.Field];
    var values = field.ReadValues();
    var c = expected.Columns;
    Assert.Multiple(() => {
      Assert.That(field.Message.Edition.ToString(CultureInfo.InvariantCulture), Is.EqualTo(c[2]));
      Assert.That(field.Packing, Is.EqualTo(_packings[c[5]]));
      Assert.That(values, Has.Length.EqualTo(int.Parse(c[6], CultureInfo.InvariantCulture)));
      Assert.That(values.Count(double.IsNaN), Is.EqualTo(int.Parse(c[7], CultureInfo.InvariantCulture)));
      Assert.That(_Digest(values), Is.EqualTo(c[8]));
      Assert.That(field.Product.Parameter, Is.EqualTo(c[9]));
      Assert.That(field.Product.Center.ToString(CultureInfo.InvariantCulture), Is.EqualTo(c[10]));
      Assert.That(field.Product.ReferenceTime?.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture), Is.EqualTo(c[11]));
      if (c[3] != "-")
        Assert.That($"{field.Grid.Width} {field.Grid.Height}", Is.EqualTo($"{c[3]} {c[4]}"));
      if (c[12] != "-" && field.Refusal == null)
        Assert.That(_Digest(field.ReadRaster()), Is.EqualTo(c[12]));
      if (c[14] != "-" && field.Grid.GeoTransform is { } terms) {
        var stated = c[14].Split(' ').Select(static t => double.Parse(t, CultureInfo.InvariantCulture)).ToArray();
        for (var i = 0; i < 6; ++i)
          Assert.That(terms[i], Is.EqualTo(stated[i]).Within(Math.Max(1e-9, Math.Abs(stated[i]) * 1e-9)), $"term {i}");
      }
    });
  }

  [Test]
  public void Table_NamesEveryFixture()
    => Assert.That(_Expected().Select(static e => e.Name).Distinct(), Is.EquivalentTo(Fixtures.Select(Path.GetFileName)));

  [Test]
  public void EveryFile_IsWrittenByteForByte() {
    foreach (var path in Fixtures)
      Assert.That(GribWriter.ToBytes(GribReader.FromSpan(File.ReadAllBytes(path))).AsSpan().SequenceEqual(File.ReadAllBytes(path)), Is.True, path);
  }

  /// <summary>PROJ made the same systems of these texts as of those GDAL gives for the files.</summary>
  [TestCase("gdal-transverse_mercator.grb2", "SPHEROID[\"Sphere\",6367470,0]", "PROJECTION[\"Transverse_Mercator\"],PARAMETER[\"latitude_of_origin\",0],PARAMETER[\"central_meridian\",-117],PARAMETER[\"scale_factor\",0.9996],PARAMETER[\"false_easting\",500000]")]
  [TestCase("gdal-mercator.grb2", "SPHEROID[\"WGS 84\",6378137,298.257223563]", "PROJECTION[\"Mercator_1SP\"],PARAMETER[\"central_meridian\",0],PARAMETER[\"scale_factor\",1]")]
  [TestCase("gdal-mercator_2sp.grb2", "SPHEROID[\"WGS 84\",6378137,298.257223563]", "PROJECTION[\"Mercator_2SP\"],PARAMETER[\"standard_parallel_1\",33.5],PARAMETER[\"central_meridian\",0]")]
  [TestCase("gdal-polar_stereographic.grb2", "SPHEROID[\"WGS 84\",6378137,298.257223563]", "PROJECTION[\"Polar_Stereographic\"],PARAMETER[\"latitude_of_origin\",60],PARAMETER[\"central_meridian\",0]")]
  [TestCase("gdal-lambert_conformal_conic.grb2", "SPHEROID[\"WGS 84\",6378137,298.257223563]", "PROJECTION[\"Lambert_Conformal_Conic_2SP\"],PARAMETER[\"latitude_of_origin\",33.5],PARAMETER[\"central_meridian\",117],PARAMETER[\"standard_parallel_1\",33],PARAMETER[\"standard_parallel_2\",34]")]
  [TestCase("gdal-albers_equal_area.grb2", "SPHEROID[\"WGS 84\",6378137,298.257223563]", "PROJECTION[\"Albers_Conic_Equal_Area\"],PARAMETER[\"latitude_of_center\",33.5],PARAMETER[\"longitude_of_center\",117],PARAMETER[\"standard_parallel_1\",33],PARAMETER[\"standard_parallel_2\",34]")]
  [TestCase("gdal-lambert_azimuthal_equal_area.grb2", "SPHEROID[\"WGS 84\",6378137,298.257223563]", "PROJECTION[\"Lambert_Azimuthal_Equal_Area\"],PARAMETER[\"latitude_of_center\",33.5],PARAMETER[\"longitude_of_center\",-117]")]
  [TestCase("made-rotated.grib1", "ELLIPSOID[\"Sphere\",6367470,0,", "PARAMETER[\"Latitude of the southern pole (GRIB convention)\",-39.25,")]
  [TestCase("gdal-Sample_QuikSCAT.grb", "SPHEROID[\"Sphere\",6371200,0]", "GEOGCS[")]
  public void CoordinateSystem_SaysWhatTheGridSays(string name, string shape, string projection) {
    var text = Read(name).Fields[0].Grid.CoordinateSystem;
    Assert.That(text, Does.Contain(shape).And.Contain(projection));
  }

  [Test]
  public void EarthOfAnImpossibleSize_HasNoPlace() {
    var grid = Read("gdal-byte_wrong_earth_shape.grib2").Fields[0].Grid;
    Assert.That(grid.GeoTransform, Is.Null);
    Assert.That(grid.CoordinateSystem, Is.Null);
  }

  [Test]
  public void Parameters_HaveNamesAndUnits() {
    var product = Read("made-ieee.grib2").Fields[0].Product;
    Assert.That((product.Name, product.Units), Is.EqualTo(("Temperature", "K")).IgnoreCase);
    Assert.That(Read("ecc-regular_latlon_surface.grib1").Fields[0].Product.Center, Is.EqualTo(98));
  }

  // ------------------------------------------------------------------------------------------
  // As pictures
  // ------------------------------------------------------------------------------------------

  [Test]
  public void WholeNumbers_AreShownAsTheyAre_AndOthersSpreadOverSixteenBits() {
    var values = new double[] { 0, 7, 200, 255, 3, 1 };
    var whole = GribFile.ToRawImage(GribFile.FromRawImage(new() { Width = 3, Height = 2, Format = PixelFormat.Gray8, PixelData = [.. values.Select(static v => (byte)v)] }));
    Assert.That((whole.Format, _Text(whole, "Lowest")), Is.EqualTo((PixelFormat.Gray8, (string?)null)));
    Assert.That(whole.PixelData, Is.EqualTo(new byte[] { 0, 7, 200, 255, 3, 1 }));

    var spread = GribFile.ToRawImage(GribFile.Create(GribGrid.LatitudeLongitude(3, 2, 10, 50, 1, 1), [-1, 0, 1, 0.5, 1, -1]));
    Assert.That((spread.Format, _Text(spread, "Lowest"), _Text(spread, "Highest")), Is.EqualTo((PixelFormat.Gray16, "-1", "1")));
    Assert.That(spread.PixelData.Chunk(2).Select(static w => w[0] << 8 | w[1]), Is.EqualTo(new[] { 0, 32768, 65535, 49151, 65535, 0 }).Within(1));
    Assert.That(_Text(spread, "GeoTransform"), Is.EqualTo("9.5 1 0 50.5 0 -1"));
  }

  [Test]
  public void PointsWithoutANumber_AreTransparent() {
    var file = Read("ecc-simple_bitmap.grib");
    var gaps = file.Fields[0].ReadRaster().Select(double.IsNaN).ToArray();
    var picture = GribFile.ToRawImage(file);
    var pixel = picture.Format == PixelFormat.GrayAlpha16 ? 2 : 4;
    Assert.That(gaps, Does.Contain(true));
    Assert.That(picture.PixelData.Chunk(pixel).Select(static p => p[^1] == 0), Is.EqualTo(gaps));
  }

  [Test]
  public void RowsOfAReducedGrid_AreStretchedToTheLongest() {
    var field = Read("ecc-reduced_gaussian_surface.grib1").Fields[0];
    var lengths = field.Grid.RowLengths!;
    var (values, raster) = (field.ReadValues(), field.ReadRaster());
    Assert.That((field.Grid.Width, field.Grid.Height, lengths[0]), Is.EqualTo((lengths.Max(), lengths.Count, 20)));

    // The first row runs from Greenwich eastwards, and every point of it is in the picture, in order.
    var first = raster[..field.Grid.Width];
    Assert.That(first[0], Is.EqualTo(values[0]));
    Assert.That(first.Distinct(), Is.EquivalentTo(values[..20].Distinct()));

    // A row as long as the picture is in it as it is.
    var longest = lengths.TakeWhile(l => l < field.Grid.Width).Count();
    var start = lengths.Take(longest).Sum();
    Assert.That(raster.AsSpan(longest * field.Grid.Width, field.Grid.Width).SequenceEqual(values.AsSpan(start, field.Grid.Width)), Is.True);
  }

  // ------------------------------------------------------------------------------------------
  // Written files
  // ------------------------------------------------------------------------------------------

  [Test]
  public void Pictures_ComeBackAsTheyWere([Values(1, 17)] int width, [Values(1, 6)] int height,
    [Values(PixelFormat.Gray8, PixelFormat.Gray16, PixelFormat.GrayAlpha16, PixelFormat.GrayAlpha32, PixelFormat.Rgb24, PixelFormat.Rgba32, PixelFormat.Rgb48, PixelFormat.Rgba64)] PixelFormat format) {
    var size = RawImage.BitsPerPixel(format) / 8;

    // Grey knows gaps only, and the smallest picture has none, so that it comes back without opacity.
    var picture = Picture(width, height, format, size, format switch {
      PixelFormat.GrayAlpha16 => static i => (byte)(i / 2 % 3 == 1 ? 0 : i % 2 == 0 ? i * 11 : 255),
      PixelFormat.GrayAlpha32 => static i => (byte)(i / 4 % 3 == 1 ? 0 : i % 4 < 2 ? i * 11 : 255),
      _ => static i => (byte)(i * 37 + 1),
    });
    var again = GribFile.ToRawImage(_Again(GribFile.FromRawImage(picture)));
    Assert.That((again.Width, again.Height), Is.EqualTo((width, height)));
    var (kept, samples) = (width * height, format) switch {
      (1, PixelFormat.GrayAlpha16) => (PixelFormat.Gray8, picture.PixelData[..1]),
      (1, PixelFormat.GrayAlpha32) => (PixelFormat.Gray16, picture.PixelData[..2]),
      _ => (format, picture.PixelData),
    };
    Assert.That(again.Format, Is.EqualTo(kept));
    Assert.That(again.PixelData, Is.EqualTo(samples));
  }

  [Test]
  public void FloatingPointSamples_StayAsTheyAre() {
    var numbers = new[] { -1.5f, 2.25f, 1e-7f, 3e9f };
    var file = _Again(GribFile.FromRawImage(new() { Width = 2, Height = 2, Format = PixelFormat.GrayF32, PixelData = [.. numbers.SelectMany(BitConverter.GetBytes)] }));
    Assert.That(file.Fields[0].Packing, Is.EqualTo(GribPacking.IeeeFloat));
    Assert.That(file.Fields[0].ReadRaster(), Is.EqualTo(numbers));
  }

  [TestCase(GribPacking.Simple, 0, 24)]
  [TestCase(GribPacking.Simple, 9, 9)]
  [TestCase(GribPacking.Simple, 31, 31)]
  [TestCase(GribPacking.Png, 0, 24)]
  [TestCase(GribPacking.Png, 12, 12)]
  [TestCase(GribPacking.Jpeg2000, 0, 24)]
  [TestCase(GribPacking.Jpeg2000, 11, 11)]
  public void Numbers_AreKeptAsExactlyAsTheirBitsAllow(GribPacking packing, int bits, int effective) {
    var values = Enumerable.Range(0, 23 * 9).Select(static i => i % 13 == 4 ? double.NaN : 250 + 40 * Math.Sin(i * 0.37)).ToArray();
    var file = _Again(GribFile.Create(GribGrid.LatitudeLongitude(23, 9, -3, 60, 0.25, 0.5), values, packing, bits));
    Assert.That(file.Fields[0].Packing, Is.EqualTo(packing));

    // Half a step, which is a power of two and so up to twice the span over the numbers there are, and what a single leaves of the lowest.
    var tolerance = 80 / (Math.Pow(2, effective) - 1) + 290 * Math.Pow(2, -23) / Math.Pow(2, effective);
    Assert.That(file.Fields[0].ReadRaster(), Is.EqualTo(values).Within(tolerance));
  }

  [Test]
  public void Doubles_StayExact() {
    double[] values = [Math.PI, -Math.E, 1e300, double.NaN, 0, 1e-300];
    Assert.That(_Again(GribFile.Create(GribGrid.LatitudeLongitude(3, 2, 0, 0, 1, 1), values, GribPacking.IeeeFloat, 64)).Fields[0].ReadRaster(), Is.EqualTo(values));
  }

  /// <summary>Three bytes state the length of a message of GRIB 1; larger ones are counted in units of 120, as ECMWF does.</summary>
  [Test]
  public void LargeMessagesOfTheFirstEdition_StateTheirLengthInUnits() {
    var small = GribFile.ToRawImage(Read("ecc-regular_latlon_surface.grib1"));
    var section = Convert.FromBase64String(_Text(small, "GridSection")!);
    (section[6], section[7], section[8], section[9]) = (0x0B, 0xB8, 0x05, 0xDC);
    var picture = Picture(3000, 1500, PixelFormat.Gray16, 2, static i => (byte)(i * 7 >> 3),
      ("GRIB.GridSection", Convert.ToBase64String(section)), ("GRIB.IdentificationSection", _Text(small, "IdentificationSection")!));
    var file = GribFile.FromRawImage(picture);
    Assert.That((file.Messages[0].Edition, file.Messages[0].Data.Length > 0x800000, file.Messages[0].Data[4] >= 0x80), Is.EqualTo((1, true, true)));
    Assert.That(GribFile.ToRawImage(_Again(file)).PixelData.AsSpan().SequenceEqual(picture.PixelData), Is.True);
  }

  // ------------------------------------------------------------------------------------------
  // Damaged and refused files
  // ------------------------------------------------------------------------------------------

  [Test]
  public void Bulletins_KeepTheirHeadings() {
    var heading = Encoding.ASCII.GetBytes("\x01\r\r\n123\r\r\nHPXK98 ECMG 290000\r\r\n");
    byte[] data = [.. heading, .. Bytes("ecc-regular_latlon_surface.grib1"), .. "\r\r\n\x03"u8];
    Assert.That(GribFile.MatchesSignature(data), Is.True);
    Assert.That(GribFile.MatchesSignature([.. "a text about "u8, .. Bytes("ecc-regular_latlon_surface.grib1")]), Is.Not.True);
    var file = GribReader.FromSpan(data);
    Assert.That((file.Fields.Count, file.Messages[0].Preamble, file.Trailer.Length), Is.EqualTo((1, heading, 4)));
    Assert.That(GribWriter.ToBytes(file), Is.EqualTo(data));
  }

  [Test]
  public void FieldsWithoutAPicture_SayWhy() {
    // The first bit of the flags of the data section stands for spherical harmonics.
    var data = Bytes("ecc-regular_latlon_surface.grib1");
    var section = 8 + (data[9] << 8 | data[10]);
    section += data[section + 1] << 8 | data[section + 2];
    data[section + 3] |= 0x80;
    var spectral = GribReader.FromSpan(data);
    Assert.That(GribFile.ImageCount(spectral), Is.EqualTo(0));
    Assert.That(() => GribFile.ToRawImage(spectral), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("spectral"));

    var unstructured = Bytes("made-ieee.grib2");
    unstructured[16 + 21 + 13] = 101;
    Assert.That(() => GribFile.ToRawImage(GribReader.FromSpan(unstructured)), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("101"));
  }

  [TestCase("ecc-regular_latlon_surface.grib1")]
  [TestCase("made-ccsds.grib2")]
  public void TruncatedFiles_AreInvalid(string name) {
    var data = Bytes(name);
    for (var length = 0; length < data.Length; length += 1 + length / 7)
      Assert.That(() => GribReader.FromSpan(data.AsSpan(0, length)), Throws.InstanceOf<InvalidDataException>(), $"{length}");
  }

  [Test]
  public void DamagedFiles_AreInvalidOrRefused() {
    var random = new Random(624);
    foreach (var path in Fixtures.Where(static p => new FileInfo(p).Length < 2500))
      for (var round = 0; round < 60; ++round) {
        var data = File.ReadAllBytes(path);
        for (var i = random.Next(1, 5); i > 0; --i)
          data[random.Next(Math.Min(data.Length, 260))] = (byte)random.Next(256);

        try {
          GribFile.ReadImageInfo(data);
          var file = GribReader.FromSpan(data);
          if (GribFile.ImageCount(file) > 0)
            GribFile.ToRawImage(file);
        } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
          // Said what is wrong.
        }
      }
  }

  [Test]
  public void ImageInfo_IsThatOfThePicture() {
    foreach (var name in new[] { "ecc-regular_latlon_surface.grib1", "gdal-two_bands_with_bitmap.grib2", "gdal-gfs_across.grib2" }) {
      var info = GribFile.ReadImageInfo(Bytes(name))!.Value;
      var picture = GribFile.ToRawImage(Read(name));
      Assert.That((info.Width, info.Height), Is.EqualTo((picture.Width, picture.Height)), name);
    }
  }
}
