using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.NetCdf.Tests;

[TestFixture]
public sealed class NetCdfTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "NetCdfFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static NetCdfFile _Read(string name) => NetCdfReader.FromFile(new(_Fixture(name)));

  private static NetCdfFile _Again(NetCdfFile file) => NetCdfReader.FromBytes(NetCdfWriter.ToBytes(file));

  private static string _Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

  private static string? _PathOf(string name)
    => new[] { _Fixture(name), Path.Combine(Environment.GetEnvironmentVariable("NETCDF_SAMPLES") ?? "", name) }.FirstOrDefault(File.Exists);

  private static NetCdfFile _Sample(string name) {
    if (_PathOf(name) is { } path)
      return NetCdfReader.FromFile(new(path));

    Assert.Ignore($"NETCDF_SAMPLES does not point at a folder with {name}.");
    throw new InvalidOperationException();
  }

  private static double _Number(string text) => text == "nan" ? double.NaN : double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

  private static ushort[] _Words(RawImage image) => [.. image.PixelData.Chunk(2).Select(static w => (ushort)(w[0] << 8 | w[1]))];

  // ------------------------------------------------------------------------------------------
  // Against the netCDF library and GDAL
  // ------------------------------------------------------------------------------------------

  private static IEnumerable<TestCaseData> _Rows(string table)
    => File.ReadLines(_Fixture(table)).Select(static l => l.Split('\t')).GroupBy(static e => e[0]).Select(static g => new TestCaseData(g.Key, g.ToArray()).SetName($"{{m}}({g.Key})"));

  private static IEnumerable<TestCaseData> Values() => _Rows("expected-values.tsv");

  private static IEnumerable<TestCaseData> Rasters() => _Rows("expected-rasters.tsv");

  private static string _Digest(IEnumerable<NetCdfAttribute> attributes) => _Hash(Encoding.UTF8.GetBytes(string.Join('\n', attributes.Select(static a
    => $"{a.Name}\t{(int)a.Type}\t{Convert.ToHexString(a.Type == NetCdfType.Char ? [.. a.Data.Where(static c => c != 0)] : a.Data).ToLowerInvariant()}"))));

  private static void _CompareValues(NetCdfFile file, string[][] rows) {
    Assert.That(file.Version, Is.EqualTo(rows[0][1] switch { "NETCDF3_CLASSIC" => 1, "NETCDF3_64BIT_OFFSET" => 2, _ => 5 }));
    Assert.That(_Digest(file.Attributes), Is.EqualTo(rows[0][6]));
    Assert.That(file.Variables.Select(static v => v.Name), Is.EqualTo(rows.Skip(1).Select(static r => r[2])));
    foreach (var (variable, row) in Enumerable.Zip(file.Variables, rows.Skip(1))) {
      var shape = string.Join(' ', variable.DimensionIds.Select(i => $"{file.Dimensions[i].Name}={file.Dimensions[i].Length}"));
      Assert.That((((int)variable.Type).ToString(), shape), Is.EqualTo((row[3], row[4] == "-" ? "" : row[4])), row[2]);
      Assert.That(_Hash(variable.Data), Is.EqualTo(row[5]), row[2]);
      Assert.That(_Digest(variable.Attributes), Is.EqualTo(row[6]), row[2]);
    }
  }

  [TestCaseSource(nameof(Values))]
  [Category("Unit")]
  public void EveryValueAndAttribute_AgreesWithTheNetCdfLibrary(string name, string[][] rows) {
    var file = _Sample(name);
    _CompareValues(file, rows);
    _CompareValues(_Again(file), rows);
    var path = new FileInfo(_PathOf(name)!);
    Assert.That(FormatRegistry.DetectFromFile(path), Is.EqualTo(ImageFormat.NetCdf));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(path.FullName)), Is.EqualTo(ImageFormat.NetCdf));
  }

  [TestCaseSource(nameof(Rasters))]
  [Category("Unit")]
  public void EveryRasterAndItsPlace_AgreeWithGdal(string name, string[][] rows) {
    var file = _Sample(name);
    foreach (var row in rows) {
      var raster = file.Raster(row[1])!;
      Assert.That(raster, Is.Not.Null, row[1]);
      Assert.That(new[] { raster.Width, raster.Height, raster.Bands }, Is.EqualTo(row[2..5].Select(int.Parse)), row[1]);
      if (row[6] == "None")
        Assert.That(raster.NoData, Is.Null, row[1]);
      else
        Assert.That((float?)raster.NoData, Is.EqualTo((float?)_Number(row[6])), row[1]);

      if (row[7] == "-")
        Assert.That(raster.GeoTransform, Is.Null, row[1]);
      else
        Assert.That(raster.GeoTransform, Is.EqualTo(row[7].Split(' ').Select(_Number)).Within(1e-9).Percent, row[1]);

      var values = Enumerable.Range(0, raster.Bands).SelectMany(raster.ReadBand)
        .SelectMany(v => BitConverter.GetBytes(raster.IsNoData(v) ? 0x7FF8000000000000 : BitConverter.DoubleToInt64Bits(v))).ToArray();
      Assert.That(_Hash(values), Is.EqualTo(row[8]), row[1]);
    }
  }

  private static IEnumerable<TestCaseData> WrittenFiles() => NetCdfWrittenFiles.Names.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  /// <summary>The committed bytes are those GDAL and the netCDF library have read, so this is what ties their word to the writer.</summary>
  [TestCaseSource(nameof(WrittenFiles))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatTheOraclesRead(string name) => Assert.That(NetCdfWriter.ToBytes(NetCdfWrittenFiles.Make(name)), Is.EqualTo(_Bytes(name)));

  [TestCase("gdal-byte.nc")]
  [TestCase("cdf1-lone-record.nc")]
  [TestCase("cdf1-lone-short-record.nc")]
  [TestCase("cdf5-fixed.nc")]
  [TestCase("trmm-nc2.nc")]
  [TestCase("foo_5dimensional.nc")]
  [Category("Unit")]
  public void FilesOfTheNetCdfLibrary_AreWrittenBackByteForByte(string name) => Assert.That(NetCdfWriter.ToBytes(_Read(name)), Is.EqualTo(_Bytes(name)));

  // ------------------------------------------------------------------------------------------
  // The container
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void AStreamWithoutARecordCount_HasAsManyAsThereAre() {
    foreach (var name in new[] { "cdf1-records.nc", "cdf1-lone-record.nc", "cdf1-lone-short-record.nc" }) {
      var data = _Bytes(name);
      data.AsSpan(4, 4).Fill(0xFF);
      var file = NetCdfReader.FromBytes(data);
      Assert.That(file.Dimensions.Single(static d => d.IsUnlimited).Length, Is.EqualTo(3), name);
      Assert.That(file.Variables[0].Data, Is.EqualTo(_Read(name).Variables[0].Data), name);
    }
  }

  [Test]
  [Category("Unit")]
  public void AStreamWhoseValuesBeginBeyondAnyFile_IsRefused() {
    // Without records the file ends with its header, and that with the place of the only variable.
    var data = NetCdfWriter.ToBytes(new() {
      Version = 2, Dimensions = [new("time", 0, true), new("x", 4, false)],
      Variables = [new() { Name = "v", Type = NetCdfType.Byte, DimensionIds = [0, 1], Data = [] }],
    });
    data.AsSpan(4, 4).Fill(0xFF);
    BinaryPrimitives.WriteInt64BigEndian(data.AsSpan(data.Length - 8), long.MaxValue);
    var file = NetCdfReader.FromBytes(data);
    Assert.That(file.Dimensions[0].Length, Is.Zero);
    Assert.That(file.Variables[0].Data, Is.Empty);
  }

  [Test]
  [Category("Unit")]
  public void AFileCutOffAnywhere_IsRefused() {
    foreach (var name in new[] { "cdf1-records.nc", "cdf2-records.nc", "cdf5-fixed.nc", "gdal-byte.nc" }) {
      var data = _Bytes(name);

      // The last bytes may only be there to fill up four.
      for (var length = 0; length < data.Length - 3; ++length)
        Assert.That(() => NetCdfReader.FromSpan(data.AsSpan(0, length)), Throws.TypeOf<InvalidDataException>(), $"{name} at {length}");
    }
  }

  [Test]
  [Category("Unit")]
  public void ChangedBytes_AreReadOrRefused() {
    foreach (var name in new[] { "cdf1-records.nc", "cdf5-records.nc", "gmt_file.nc" }) {
      var whole = _Bytes(name);
      for (var at = 0; at < Math.Min(whole.Length, 900); ++at)
        foreach (var change in new byte[] { 0x80, 0x01, 0xFF }) {
          var data = (byte[])whole.Clone();
          data[at] ^= change;
          Assert.That(() => NetCdfFile.ReadImageInfo(data), Throws.Nothing, $"{name} at {at}");
          try {
            var file = NetCdfReader.FromBytes(data);
            if (NetCdfFile.ImageCount(file) > 0)
              NetCdfFile.ToRawImage(file);
          } catch (Exception e) when (e is InvalidDataException) {
            // Said by name, which is all that is asked for.
          }
        }
    }
  }

  [Test]
  [Category("Unit")]
  public void WhatIsNoClassicNetCdf_IsRefusedByName() {
    Assert.That(() => NetCdfReader.FromBytes(_Bytes("bad_cdf5_begin.nc")), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => NetCdfReader.FromBytes([0x89, .. "HDF\r\n\x1a\n"u8, 0, 0, 0, 0]), Throws.TypeOf<InvalidDataException>().With.Message.Contains("HDF5"));
    Assert.That(() => NetCdfReader.FromBytes([.. "CDF\x03"u8, .. new byte[28]]), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => NetCdfReader.FromBytes([]), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void AFileWithoutRasters_IsReadButDrawsNothing() {
    var file = _Again(new() { Attributes = [NetCdfAttribute.Of("title", "nothing")] });
    Assert.That((NetCdfFile.ImageCount(file), file.Attribute("title")!.Text), Is.EqualTo((0, "nothing")));
    Assert.That(() => NetCdfFile.ToRawImage(file), Throws.TypeOf<InvalidDataException>());
  }

  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Bmp)]
  [Category("Unit")]
  public void OtherPicturesUnderTheseNames_AreNotTakenForNetCdf(ImageFormat format) {
    var data = FormatRegistry.Write(NetCdfWrittenFiles.Picture(8, 8, PixelFormat.Rgb24, 3, static i => (byte)(i * 7)), format)!;
    var folder = Directory.CreateTempSubdirectory("netcdf");
    try {
      foreach (var extension in new[] { ".nc", ".cdf" }) {
        var file = new FileInfo(Path.Combine(folder.FullName, "picture" + extension));
        File.WriteAllBytes(file.FullName, data);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format));
      }
    } finally {
      folder.Delete(true);
    }

    Assert.That(() => NetCdfReader.FromBytes(data), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void WhatNoFileCanHold_IsNotWritten() {
    static NetCdfFile With(int version, NetCdfType type, int bytes, params NetCdfDimension[] dimensions) => new() {
      Version = version, Dimensions = dimensions,
      Variables = [new() { Name = "v", Type = type, DimensionIds = [.. Enumerable.Range(0, dimensions.Length)], Data = new byte[bytes] }],
    };

    Assert.That(() => NetCdfWriter.ToBytes(With(1, NetCdfType.UShort, 4, new NetCdfDimension("x", 2))), Throws.ArgumentException);
    Assert.That(() => NetCdfWriter.ToBytes(With(3, NetCdfType.Short, 4, new NetCdfDimension("x", 2))), Throws.ArgumentException);
    Assert.That(() => NetCdfWriter.ToBytes(With(1, NetCdfType.Short, 3, new NetCdfDimension("x", 2))), Throws.ArgumentException);
    Assert.That(() => NetCdfWriter.ToBytes(With(1, NetCdfType.Short, 4, new("x", 2), new("t", 1, true))), Throws.ArgumentException);
    Assert.That(() => NetCdfWriter.ToBytes(With(1, NetCdfType.Short, 0, new NetCdfDimension("x", 0))), Throws.ArgumentException);
  }

  // ------------------------------------------------------------------------------------------
  // Rasters and pictures
  // ------------------------------------------------------------------------------------------

  private static NetCdfFile _Grid(NetCdfType type, double[] values, params NetCdfAttribute[] attributes) => new() {
    Version = 5, Dimensions = [new("y", 1), new("x", values.Length)],
    Variables = [new() { Name = "v", Type = type, DimensionIds = [0, 1], Attributes = attributes, Data = NetCdfNumbers.ToBytes(type, values) }],
  };

  [Test]
  [Category("Unit")]
  public void Numbers_AreShownAsTheyAreOrSpread() {
    static ushort[] Shown(NetCdfType type, params double[] values) => _Words(NetCdfFile.ToRawImage(_Grid(type, values)));

    Assert.That(Shown(NetCdfType.Short, 0, 300, 32767), Is.EqualTo(new ushort[] { 0, 300, 32767 }));
    Assert.That(Shown(NetCdfType.Short, -1, 0, 1), Is.EqualTo(new ushort[] { 0, 32768, 65535 }));
    Assert.That(Shown(NetCdfType.UShort, 0, 65534), Is.EqualTo(new ushort[] { 0, 65534 }));
    Assert.That(Shown(NetCdfType.UInt64, 0, 65536), Is.EqualTo(new ushort[] { 0, 65535 }));
    Assert.That(Shown(NetCdfType.Double, double.MinValue, 0, double.MaxValue), Is.EqualTo(new ushort[] { 0, 32768, 65535 }));
    Assert.That(Shown(NetCdfType.Float, 4, 4), Is.EqualTo(new ushort[] { 0, 0 }));

    var bytes = NetCdfFile.ToRawImage(_Grid(NetCdfType.UByte, [0, 128, 255]));
    Assert.That((bytes.Format, bytes.PixelData), Is.EqualTo((PixelFormat.Gray8, new byte[] { 0, 128, 255 })));
  }

  [Test]
  [Category("Unit")]
  public void WhatHoldsNoData_IsTransparent() {
    var stated = NetCdfFile.ToRawImage(_Grid(NetCdfType.Float, [1, -9, double.NaN, 3], NetCdfAttribute.Of("_FillValue", NetCdfType.Float, -9)));
    Assert.That(stated.Format, Is.EqualTo(PixelFormat.GrayAlpha32));
    Assert.That(_Words(stated), Is.EqualTo(new ushort[] { 0, 65535, 0, 0, 0, 0, 65535, 65535 }));

    var unwritten = NetCdfFile.ToRawImage(_Grid(NetCdfType.Short, [5, -32767]));
    Assert.That(_Words(unwritten), Is.EqualTo(new ushort[] { 5, 65535, 0, 0 }));

    var invalid = NetCdfFile.ToRawImage(_Grid(NetCdfType.Short, [5, 11], NetCdfAttribute.Of("valid_range", NetCdfType.Short, 0, 10)));
    Assert.That(_Words(invalid), Is.EqualTo(new ushort[] { 5, 65535, 0, 0 }));
  }

  /// <summary>Checked against what netCDF4 for Python 1.7.6 unpacks from the first stored row, which is the lowest: 100, 90 and 80.</summary>
  [Test]
  [Category("Unit")]
  public void PackedNumbers_CanBeUnpacked() {
    var raster = _Read("scale_offset.nc").Raster("z")!;
    Assert.That((raster.ScaleFactor, raster.AddOffset), Is.EqualTo((0.01, 1.5)));
    Assert.That(raster.ReadBand(0)[^21..^18].Select(raster.Unpack), Is.EqualTo(new[] { 2.5, 2.4, 2.3 }).Within(1e-12));
    var plain = _Read("foo_5dimensional.nc").Rasters[0];
    Assert.That(plain.Unpack(42), Is.EqualTo(42));
  }

  [Test]
  [Category("Unit")]
  public void EveryBandOfEveryRaster_IsAnImage() {
    var path = new FileInfo(_Fixture("two_vars_scale_offset.nc"));
    var file = NetCdfReader.FromFile(path);
    var images = FormatRegistry.GetEntry(ImageFormat.NetCdf)!.LoadAllRawImages!(path)!;
    Assert.That(file.Rasters.Select(static r => r.Variable.Name), Is.EqualTo(new[] { "z", "q" }));
    Assert.That((NetCdfFile.ImageCount(file), images.Count), Is.EqualTo((2, 2)));
    Assert.That(images.Select(static i => i.Metadata!.TextEntries!.First(static e => e.Keyword == "netCDF.Variable").Text), Is.EqualTo(new[] { "z", "q" }));

    var many = _Read("foo_5dimensional.nc");
    Assert.That(NetCdfFile.ImageCount(many), Is.EqualTo(many.Rasters.Sum(static r => r.Bands)).And.GreaterThan(1));
    Assert.That(() => NetCdfFile.ToRawImage(many, NetCdfFile.ImageCount(many)), Throws.TypeOf<ArgumentOutOfRangeException>());
    Assert.That(() => NetCdfFile.ToRawImage(many, -1), Throws.TypeOf<ArgumentOutOfRangeException>());
  }

  [Test]
  [Category("Unit")]
  public void Bounds_AreShownOnlyWhereThereIsNothingElse() {
    var file = _Read("with_bounds.nc");
    var bounds = file.Variable("lat_bnds")!;
    Assert.That(file.Rasters.Select(static r => r.Variable.Name), Is.EqualTo(new[] { "lat_bnds" }));

    var data = new NetCdfVariable { Name = "tas", Type = bounds.Type, DimensionIds = bounds.DimensionIds, Data = bounds.Data };
    var more = _Again(new() { Version = file.Version, Dimensions = file.Dimensions, Attributes = file.Attributes, Variables = [.. file.Variables, data] });
    Assert.That(more.Rasters.Select(static r => r.Variable.Name), Is.EqualTo(new[] { "tas" }));
    Assert.That(NetCdfFile.ImageCount(_Read("2d_dim_char_variable.nc")), Is.Zero, "words are no picture");
  }

  [Test]
  [Category("Unit")]
  public void TheHeaderAlone_TellsWhatADecodeGives() {
    foreach (var path in Directory.GetFiles(_Fixture(""), "*.nc")) {
      var name = Path.GetFileName(path);
      if (name == "bad_cdf5_begin.nc")
        continue;

      var data = File.ReadAllBytes(path);
      var file = NetCdfReader.FromBytes(data);
      var info = NetCdfFile.ReadImageInfo(data);
      if (file.Rasters.Count == 0) {
        Assert.That(info, Is.Null, name);
        continue;
      }

      var picture = NetCdfFile.ToRawImage(file);
      var isColor = picture.Format is PixelFormat.Rgb24 or PixelFormat.Rgb48 or PixelFormat.Rgba32 or PixelFormat.Rgba64;
      var isEight = picture.Format is PixelFormat.Gray8 or PixelFormat.GrayAlpha16 or PixelFormat.Rgb24 or PixelFormat.Rgba32;
      Assert.That(info, Is.EqualTo(new ImageInfo(picture.Width, picture.Height, (isEight ? 8 : 16) * (isColor ? 3 : 1), isColor ? "RGB" : "Grayscale", "None", NetCdfFile.ImageCount(file))), name);
    }
  }

  private static IEnumerable<TestCaseData> Pictures() => NetCdfWrittenFiles.Pictures.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  /// <summary>Together with GDAL's word on the same files this says that GDAL sees the picture that went in.</summary>
  [TestCaseSource(nameof(Pictures))]
  [Category("Unit")]
  public void Pictures_ComeBackAsTheyWere(string name) {
    var picture = NetCdfWrittenFiles.Pictures[name]();
    var back = NetCdfFile.ToRawImage(_Read(name));
    Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((picture.Width, picture.Height, picture.Format)));
    if (!name.Contains("gaps")) {
      Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
      return;
    }

    // What a transparent pixel has below it is lost; everything else is not.
    var size = back.Format == PixelFormat.GrayAlpha16 ? 1 : 2;
    foreach (var (now, before) in Enumerable.Zip(back.PixelData.Chunk(size * 2), picture.PixelData.Chunk(size * 2)))
      Assert.That(now, Is.EqualTo(before[size] == 0 ? new byte[size * 2] : before));
  }

  [Test]
  [Category("Unit")]
  public void ASixteenBitPictureWithEveryValue_ComesBack() {
    var words = Enumerable.Range(0, 65536).Select(static i => (ushort)i).ToArray();
    var full = NetCdfWrittenFiles.Words(256, 256, PixelFormat.Gray16, words);
    var back = NetCdfFile.ToRawImage(_Again(NetCdfFile.FromRawImage(full)));
    Assert.That((back.Format, back.PixelData.AsSpan().SequenceEqual(full.PixelData)), Is.EqualTo((PixelFormat.Gray16, true)));

    var withGap = NetCdfWrittenFiles.Words(257, 256, PixelFormat.GrayAlpha32, [.. Enumerable.Range(0, 257 * 256).SelectMany(static i => i < 65536 ? new[] { (ushort)i, (ushort)65535 } : [0, 0])]);
    back = NetCdfFile.ToRawImage(_Again(NetCdfFile.FromRawImage(withGap)));
    Assert.That((back.Format, back.PixelData.AsSpan().SequenceEqual(withGap.PixelData)), Is.EqualTo((PixelFormat.GrayAlpha32, true)));
  }

  [Test]
  [Category("Unit")]
  public void AGreyPalette_StaysGreyAndAColouredOneBecomesColours() {
    static NetCdfFile Of(params byte[] palette) => NetCdfFile.FromRawImage(new() { Width = 2, Height = 1, Format = PixelFormat.Indexed8, PixelData = [1, 0], Palette = palette, PaletteCount = 2 });

    Assert.That(NetCdfFile.ToRawImage(Of(10, 10, 10, 20, 20, 20)).PixelData, Is.EqualTo(new byte[] { 20, 10 }));
    Assert.That(NetCdfFile.ToRawImage(Of(1, 2, 3, 4, 5, 6)).PixelData, Is.EqualTo(new byte[] { 4, 5, 6, 1, 2, 3 }));
  }

  [TestCase("gdal-byte.nc", 0)]
  [TestCase("gdal-int16.nc", 0.51)]
  [TestCase("gdal-float32.nc", 1e-4)]
  [TestCase("short_as_unsigned.nc", 0)]
  [TestCase("scale_offset.nc", 2e-3)]
  [TestCase("cf_geog.nc", 1e-3)]
  [TestCase("cdf5-fixed.nc", 0)]
  [Category("Unit")]
  public void ARasterConvertedByWayOfAPng_GetsItsNumbersNameAndPlaceBack(string name, double tolerance) {
    var raster = _Read(name).Rasters[0];
    var png = FormatRegistry.Write(FormatRegistry.Read(new FileInfo(_Fixture(name)))!, ImageFormat.Png)!;
    var again = _Again(NetCdfFile.FromRawImage(FormatRegistry.Read(png)!)).Rasters.Single();
    Assert.That((again.Variable.Name, again.IsUnsigned), Is.EqualTo((raster.Variable.Name, raster.IsUnsigned)));

    // What is no number holds no data whatever the marker is, so that one is not kept as a marker.
    if (raster.NoData is not double.NaN)
      Assert.That(again.NoData, Is.EqualTo(raster.NoData));

    Assert.That((again.ScaleFactor, again.AddOffset, again.CoordinateSystem), Is.EqualTo((raster.ScaleFactor, raster.AddOffset, raster.CoordinateSystem)));

    // Values out of the valid range hold no data either, and come back as the marker.
    static double[] Data(NetCdfRaster r) => [.. r.ReadBand(0).Select(v => r.IsNoData(v) ? double.NaN : v)];
    Assert.That(Data(again), Is.EqualTo(Data(raster)).Within(tolerance));
    Assert.That(again.GeoTransform, raster.GeoTransform == null ? Is.Null : Is.EqualTo(raster.GeoTransform).Within(1e-9));
  }
}
