using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Pds4.Tests;

[TestFixture]
public sealed class Pds4Tests {

  private DirectoryInfo _scratch = null!;

  [SetUp]
  public void SetUp() => this._scratch = Directory.CreateTempSubdirectory("pds4");

  [TearDown]
  public void TearDown() => this._scratch.Delete(true);

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Pds4Fixtures", name);

  private static Pds4File _Read(string name) => Pds4Reader.FromFile(new(_Fixture(name)));

  private FileInfo _File(string name) => new(Path.Combine(this._scratch.FullName, name));

  private FileInfo _Write(Pds4File product, string name) {
    var file = this._File(name);
    File.WriteAllBytes(file.FullName, Pds4Writer.ToBytes(product));
    Pds4Writer.WriteCompanions(product, file);
    return file;
  }

  private static string _Hash(Pds4Array array) => Convert.ToHexString(SHA256.HashData([.. Enumerable.Range(0, array.Bands).SelectMany(array.ReadBandBytes)]));

  private static string _MaskHash(Pds4Array array)
    => Convert.ToHexString(SHA256.HashData([.. Enumerable.Range(0, array.Bands).SelectMany(array.ReadBandKinds).Select(static k => k == Pds4SpecialConstant.None ? (byte)1 : (byte)0)]));

  private static RawImage _Pattern(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, int> sample)
    => new() { Width = width, Height = height, Format = format, PixelData = [.. Enumerable.Range(0, width * height * bytesPerPixel).Select(i => (byte)sample(i))] };

  private static Dictionary<string, string> _Text(RawImage picture) => picture.Metadata!.TextEntries.ToDictionary(static e => e.Keyword, static e => e.Text);

  /// <summary>A label with nothing but what an array needs, and changes to it.</summary>
  private static byte[] _Label(params (string From, string To)[] changes) {
    var text = """
      <?xml version="1.0" encoding="UTF-8"?>
      <Product_Observational xmlns="http://pds.nasa.gov/pds4/pds/v1" xmlns:disp="http://pds.nasa.gov/pds4/disp/v1">
        <Observation_Area><Discipline_Area>
          <disp:Display_Settings><disp:Display_Direction /></disp:Display_Settings>
        </Discipline_Area></Observation_Area>
        <File_Area_Observational>
          <File><file_name>data.img</file_name></File>
          <Array_2D>
            <offset unit="byte">0</offset>
            <axes>2</axes>
            <axis_index_order>Last Index Fastest</axis_index_order>
            <Element_Array><data_type>UnsignedByte</data_type></Element_Array>
            <Axis_Array><axis_name>Line</axis_name><elements>2</elements><sequence_number>1</sequence_number></Axis_Array>
            <Axis_Array><axis_name>Sample</axis_name><elements>3</elements><sequence_number>2</sequence_number></Axis_Array>
          </Array_2D>
        </File_Area_Observational>
      </Product_Observational>
      """.ReplaceLineEndings("\n");
    foreach (var (from, to) in changes) {
      Assert.That(text, Does.Contain(from));
      text = text.Replace(from, to);
    }

    return Encoding.UTF8.GetBytes(text);
  }

  private static Pds4File _Parts(byte[] label, params byte[] data) => Pds4Reader.FromParts(label, new Dictionary<string, byte[]> { ["data.img"] = data });

  // ------------------------------------------------------------------------------------------
  // Against GDAL and pds4_tools
  // ------------------------------------------------------------------------------------------

  /// <summary>The products whose written form is kept as a fixture for GDAL and pds4_tools to have read.</summary>
  private static readonly Dictionary<string, Func<FileInfo, Pds4File>> _Written = new() {
    ["written-gray8.xml"] = static f => Pds4File.FromRawImage(_Pattern(17, 5, PixelFormat.Gray8, 1, static i => i * 3), f),
    ["written-gray16.xml"] = static f => Pds4File.FromRawImage(_Pattern(9, 4, PixelFormat.Gray16, 2, static i => i % 2 == 0 ? i : i * 37), f),
    ["written-rgb.xml"] = static f => Pds4File.FromRawImage(_Pattern(7, 5, PixelFormat.Rgb24, 3, static i => i * 11), f),
    ["written-rgb48.xml"] = static f => Pds4File.FromRawImage(_Pattern(5, 3, PixelFormat.Rgb48, 6, static i => 255 - i * 13), f),
    ["written-alpha.xml"] = static f => Pds4File.FromRawImage(_Pattern(4, 3, PixelFormat.Rgba32, 4, static i => i % 4 == 3 ? i % 3 * 127 : i * 5), f),
    ["written-map.xml"] = static f => Pds4File.FromRawImage(Pds4File.ToRawImage(_Read("gdal-signed-map.xml")), f),
    ["written-double-msb.xml"] = static _ => Pds4File.Create(3, 2, [[-3000.125, 0, double.NaN, 1e300, -1e-300, 7]], Pds4DataType.IEEE754MSBDouble, 0.5, 3396000, Pds4Elements_DoubleNull, "K", dataFileName: "written-double-msb.img"),
    ["written-single.xml"] = static _ => Pds4File.Create(3, 1, [[-3.5, double.NaN, 1e30]], Pds4DataType.IEEE754LSBSingle, missing: -9.5, dataFileName: "written-single.img"),
    ["written-bil.xml"] = static _ => Pds4File.Create(3, 2, _Bands(4), Pds4DataType.SignedMSB4, missing: -1, interleave: Pds4Interleave.LineInterleaved, dataFileName: "written-bil.img"),
    ["written-bip.xml"] = static _ => Pds4File.Create(3, 2, _Bands(3), Pds4DataType.UnsignedMSB2, interleave: Pds4Interleave.SampleInterleaved, dataFileName: "written-bip.img"),
  };

  private static readonly double Pds4Elements_DoubleNull = BitConverter.UInt64BitsToDouble(0xFFEFFFFFFFFFFFFB);

  private static double[][] _Bands(int count) => [.. Enumerable.Range(0, count).Select(static b => Enumerable.Range(0, 6).Select(i => b * 1000d + i).ToArray())];

  private static IEnumerable<string[]> _Table(string folder, string name) => File.ReadLines(Path.Combine(folder, name)).Select(static l => l.Split('\t'));

  private static IEnumerable<TestCaseData> GdalArrays() => _Table(_Fixture(""), "expected.tsv").Select(static e => new TestCaseData((object)e).SetName($"{{m}}({e[0]}, {e[1]})"));

  private static IEnumerable<TestCaseData> ToolsArrays() => _Table(_Fixture(""), "expected-pds4_tools.tsv").Select(static e => new TestCaseData((object)e).SetName($"{{m}}({e[0]}, {e[1]})"));

  private static IEnumerable<string> EveryLabel() => _Table(_Fixture(""), "expected.tsv").Select(static e => e[0]).Distinct().Append("M044416018S_map_raw.xml").Append("M044416018SE_browse.xml");

  private static void _AssertLikeGdal(Pds4File product, string[] expected) {
    double Number(int column) => double.Parse(expected[column], CultureInfo.InvariantCulture);

    var array = product.Arrays[int.Parse(expected[1])];
    Assert.That((array.Width, array.Height, array.Bands), Is.EqualTo((int.Parse(expected[2]), int.Parse(expected[3]), int.Parse(expected[4]))), expected[0]);
    var type = array.DataType.ToString().Replace("LSB", "").Replace("MSB", "") switch {
      "UnsignedByte" => "uint8", "SignedByte" => "int8", "Unsigned2" => "uint16", "Signed2" => "int16", "Unsigned4" => "uint32", "Signed4" => "int32",
      "Unsigned8" => "uint64", "Signed8" => "int64", "IEEE754Single" => "float32", "IEEE754Double" => "float64", "Complex8" => "complex64", _ => "complex128",
    };
    Assert.That((type, array.ScalingFactor, array.ValueOffset), Is.EqualTo((expected[5], Number(6), Number(7))), expected[0]);

    // GDAL gives the identity where there is no map.
    Assert.That(product.GeoTransform ?? [0, 1, 0, 0, 0, 1], Is.EqualTo(Enumerable.Range(8, 6).Select(Number)).Within(1).Ulps, expected[0]);

    // GDAL knows no bit masks.
    if (expected[0] != "made-axes.xml")
      Assert.That(_Hash(array), Is.EqualTo(expected[14]).IgnoreCase, expected[0]);
    if (expected[15] != "-")
      Assert.That(_MaskHash(array), Is.EqualTo(expected[15]).IgnoreCase, expected[0]);
  }

  [TestCaseSource(nameof(GdalArrays))]
  [Category("Unit")]
  public void EveryElementAndTheLabelAgreeWithGdal(string[] expected) => _AssertLikeGdal(_Read(expected[0]), expected);

  [TestCaseSource(nameof(ToolsArrays))]
  [Category("Unit")]
  public void EveryElementAgreesWithPds4Tools(string[] expected) {
    var array = _Read(expected[0]).Arrays[int.Parse(expected[1])];

    // pds4_tools gives the elements as they are stored; bands that lie between rows, and mirrored pictures, are in another order here.
    if (array.Axes.Count > 2 && array.Axes[^1].Name == "Band" || array.Axes.Count > 2 && array.Axes[1].Name == "Band" && array.Axes.Count == 3 || expected[0] is "made-upside-down.xml" or "made-turned.xml" or "made-mirrored-msb.xml")
      Assert.That(array.Bands * (long)array.Width * array.Height, Is.EqualTo(array.Axes.Aggregate(1L, static (n, a) => n * a.Elements)));
    else
      Assert.That(_Hash(array), Is.EqualTo(expected[2]).IgnoreCase);
  }

  /// <summary>Products that are not committed: set <c>PDS4_SAMPLES</c> to a folder with them and what <c>capture_oracle.py --read</c> makes of it.</summary>
  [Test]
  [Category("Conformance")]
  public void OtherProducts_AgreeWithGdal() {
    if (Environment.GetEnvironmentVariable("PDS4_SAMPLES") is not { Length: > 0 } folder)
      Assert.Inconclusive("Set PDS4_SAMPLES to a folder of products with an expected.tsv.");
    else
      foreach (var expected in _Table(folder, "expected.tsv")) {
        var product = Pds4Reader.FromFile(new(Path.Combine(folder, expected[0])));
        _AssertLikeGdal(product, expected);
        for (var i = 0; i < Math.Min(3, Pds4File.ImageCount(product)); ++i)
          Assert.That(Pds4File.ToRawImage(product, i).HasEnoughPixelData, expected[0]);
      }
  }

  [Test]
  [Category("Unit")]
  public void TheWriterStillWritesWhatGdalRead() {
    // Set to the fixture folder after a change to the writer; then run capture_oracle.py --read over it again.
    var update = Environment.GetEnvironmentVariable("UPDATE_PDS4_FIXTURES");
    foreach (var (name, make) in _Written) {
      this._Write(make(new(name)), name);
      foreach (var file in this._scratch.GetFiles(Path.GetFileNameWithoutExtension(name) + ".*"))
        if (!string.IsNullOrEmpty(update))
          file.CopyTo(Path.Combine(update, file.Name), true);
        else
          Assert.That(File.ReadAllBytes(file.FullName), Is.EqualTo(File.ReadAllBytes(_Fixture(file.Name))), file.Name);
    }

    if (string.IsNullOrEmpty(update))
      Assert.That(EveryLabel().Where(static n => n.StartsWith("written-")), Is.EquivalentTo(_Written.Keys));
  }

  [TestCaseSource(nameof(EveryLabel))]
  [Category("Unit")]
  public void ReadAndWrittenAgain_TheFilesAreTheSame(string name) {
    var product = _Read(name);
    this._Write(product, name);
    foreach (var file in product.Files.Keys.Append(name))
      Assert.That(File.ReadAllBytes(this._File(file).FullName), Is.EqualTo(File.ReadAllBytes(_Fixture(file))), file);

    Assert.That(this._scratch.GetFiles(), Has.Length.EqualTo(1 + product.Files.Count));
  }

  [TestCaseSource(nameof(EveryLabel))]
  [Category("Unit")]
  public void TheLabelAlone_SaysWhatThePictureIs(string name) {
    var product = _Read(name);
    if (Pds4File.ReadImageInfo(product.Label) is not { } info) {
      Assert.That(product.Arrays, Is.Empty);
      return;
    }

    var picture = Pds4File.ToRawImage(product);

    var channels = picture.Format is PixelFormat.Rgb24 or PixelFormat.Rgba32 or PixelFormat.Rgb48 or PixelFormat.Rgba64 ? 3 : 1;
    var depth = picture.Format is PixelFormat.Gray8 or PixelFormat.GrayAlpha16 or PixelFormat.Rgb24 or PixelFormat.Rgba32 ? 8 : 16;
    Assert.That((info.Width, info.Height, info.BitsPerPixel, info.FrameCount), Is.EqualTo((picture.Width, picture.Height, channels * depth, Pds4File.ImageCount(product))));
    Assert.That(info.ColorMode, Is.EqualTo(channels == 3 ? "RGB" : "Grayscale"));
    Assert.That(Pds4File.ReadImageInfo(product.Label.AsSpan(0, product.Label.Length / 2)), Is.Null);
  }

  // ------------------------------------------------------------------------------------------
  // Pictures of other formats
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void ABrowseProduct_ShowsThePictureItNames() {
    var product = _Read("M044416018SE_browse.xml");
    Assert.That((product.Product, product.Arrays.Count, product.EncodedImages.Single().Standard), Is.EqualTo(("Product_Browse", 0, "PNG")));
    Assert.That(Pds4File.ImageCount(product), Is.EqualTo(1));

    // The hash is of what GDAL 3.12.2 reads from the PNG file itself.
    Assert.That(Convert.ToHexString(SHA256.HashData(Pds4File.ToRawImage(product).PixelData)), Is.EqualTo("d0f9b20e11b4dee02da0e8da52ebeda2c6f00792f241238819f2b280ad10ba33").IgnoreCase);
  }

  [Test]
  [Category("Unit")]
  public void APictureTooLargeForAny_IsRefused() {
    // 82056 rows of 26454 fractions in 2602 bytes, since every tile of the file is left out.
    var product = _Read("M044416018S_map_raw.xml");
    Assert.That(product.EncodedImages.Single().Standard, Is.EqualTo("TIFF"));
    Assert.That(() => Pds4File.ToRawImage(product), Throws.Exception);
  }

  [Test]
  [Category("Unit")]
  public void ATiffAsAPicture_IsTheArrayThatIsInIt() {
    var tiff = Tiff.TiffFile.ToRawImage(Tiff.TiffReader.FromBytes(File.ReadAllBytes(_Fixture("gdal-tiff.tif"))));
    var product = _Parts(_Label(("Array_2D", "Encoded_Image"), ("<axes>2</axes>", "<encoding_standard_id>TIFF</encoding_standard_id>")), File.ReadAllBytes(_Fixture("gdal-tiff.tif")));
    Assert.That((tiff.Width, tiff.Height), Is.EqualTo((7, 5)));
    Assert.That(Pds4File.ToRawImage(product).PixelData, Is.EqualTo(tiff.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void ABrowseProduct_KeepsItsMap()
    => Assert.That(_Read("M044416018S_map_raw.xml").GeoTransform, Is.EqualTo(new[] { -25316.39913, 1.910095, 0, 158902.713144999987, 0, -1.910095 }));

  [Test]
  [Category("Unit")]
  public void APictureInsideOfAFile_IsFoundByItsOffsetAndLength() {
    var png = File.ReadAllBytes(_Fixture("M044416018SE_browse.png"));
    (string, string)[] area = [("<Array_2D>", "<Encoded_Image><offset>5</offset><object_length>" + png.Length + "</object_length><encoding_standard_id>PNG</encoding_standard_id></Encoded_Image><Array_2D>")];
    var product = _Parts(_Label(area), [1, 2, 3, 4, 5, .. png, 6, 7]);
    Assert.That(Pds4File.ImageCount(product), Is.EqualTo(2));
    Assert.That(Pds4File.ToRawImage(product, 0).PixelData, Is.EqualTo(Pds4File.ToRawImage(_Read("M044416018SE_browse.xml")).PixelData));
    Assert.That(Pds4File.ToRawImage(product, 1).PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, png[0] }));
    Assert.That(() => _Parts(_Label(area), png), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("ends before"));
    Assert.That(() => _Parts(_Label(area[0], (">PNG<", ">PDF<")), png), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("PDF"));
  }

  // ------------------------------------------------------------------------------------------
  // The label
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void ALabel_SaysWhatItsArraysAre() {
    var product = _Read("byte_pds4_cart_1700_multi_sds.xml");
    Assert.That(product.Arrays.Select(static a => a.LocalIdentifier), Is.EqualTo(new[] { "first_sds", "second_sds", "third_sds" }));
    Assert.That((product.Files.Count, Pds4File.ImageCount(product)), Is.EqualTo((1, 3)));
    var first = product.Arrays[0];
    Assert.That((first.Kind, first.Offset, first.DataFileName), Is.EqualTo(("Array_3D", 0L, "byte_pds4_cart_1700.img")));
    Assert.That(first.Axes, Is.EqualTo(new Pds4Axis[] { new("Band", 1), new("Line", 10), new("Sample", 20) }));

    var types = _Read("test_array_data_types.xml");
    Assert.That(types.LogicalIdentifier, Does.StartWith("urn:"));
    Assert.That(types.Title, Is.Not.Empty);
    Assert.That(types.Arrays.Take(22).Select(static a => a.Name), Is.EqualTo(types.Arrays.Take(22).Select(static a => a.DataType.ToString())));
    Assert.That(types.Arrays[10].ReadBand(0)[1], Is.EqualTo((double)1.6323f));
    Assert.That(types.Arrays[10].ReadImaginaryBand(0)[1], Is.EqualTo((double)-1.236e10f));
    Assert.That(types.Arrays[2].ReadImaginaryBand(0), Is.EqualTo(new double[3]));
  }

  [Test]
  [Category("Unit")]
  public void ConstantsWrittenAsBits_AreMet() {
    foreach (var (name, bytes) in new[] {
      ("missing_constant_hexadecimal_float.xml", BitConverter.GetBytes(-3.4028226550889045e+38f)),
      ("missing_constant_hexadecimal_double.xml", BitConverter.GetBytes(-1.7976931348623157e+308)),
    }) {
      var label = File.ReadAllBytes(_Fixture(name));
      var data = new byte[400 * bytes.Length];
      bytes.CopyTo(data, 7 * bytes.Length);
      var kinds = Pds4Reader.FromParts(label, new Dictionary<string, byte[]> { ["byte_pds4_cart_1700.img"] = data }).Arrays[0].ReadBandKinds(0);
      Assert.That(kinds.Select(static (k, i) => (k, i)).Where(static p => p.k != Pds4SpecialConstant.None), Is.EqualTo(new[] { (Pds4SpecialConstant.Missing, 7) }), name);

      // GDAL's own file has too few bytes for its label.
      Assert.That(() => _Read(name), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("cut off"));
    }
  }

  [TestCase("SignedMSB2", "0x8000", new byte[] { 0x80, 0, 0x80, 1 })]
  [TestCase("SignedMSB2", "-32768", new byte[] { 0x80, 0, 0x80, 1 })]
  [TestCase("SignedMSB2", " -3.2768E4 ", new byte[] { 0x80, 0, 0x80, 1 })]
  [TestCase("UnsignedMSB2", "0x8000", new byte[] { 0x80, 0, 0x80, 1 })]
  [TestCase("UnsignedLSB2", "-32768", new byte[] { 0, 0x80 }, false)]
  [TestCase("UnsignedByte", "n/a", new byte[] { 0, 1 }, false)]
  [TestCase("IEEE754MSBSingle", "NaN", new byte[] { 0x7F, 0xC0, 0, 0, 0, 0, 0, 0 })]
  [TestCase("IEEE754MSBSingle", "-Infinity", new byte[] { 0xFF, 0x80, 0, 0, 0, 0, 0, 0 })]
  [Category("Unit")]
  public void ConstantsOfEveryNotation_MarkTheFirstElementOnly(string type, string constant, byte[] data, bool isMet = true) {
    var size = type.EndsWith('2') ? 2 : type.EndsWith("Byte") ? 1 : 4;
    var array = _Parts(
      _Label(("UnsignedByte", type), ("<elements>2<", "<elements>1<"), ("<elements>3<", $"<elements>{data.Length / size}<"), ("</Array_2D>", $"<Special_Constants><invalid_constant>{constant}</invalid_constant></Special_Constants></Array_2D>")),
      data).Arrays[0];
    var kinds = array.ReadBandKinds(0);
    Assert.That(kinds[0], Is.EqualTo(isMet ? Pds4SpecialConstant.Invalid : Pds4SpecialConstant.None));
    Assert.That(kinds.Skip(1), Is.All.EqualTo(Pds4SpecialConstant.None));
  }

  [Test]
  [Category("Unit")]
  public void TheAxesTheLabelWantsShown_MakeThePicture() {
    var array = _Parts(
      _Label(
        ("<disp:Display_Direction />", "<disp:Display_Direction><disp:horizontal_display_axis>Time</disp:horizontal_display_axis><disp:horizontal_display_direction>Left to Right</disp:horizontal_display_direction><disp:vertical_display_axis>Wavelength</disp:vertical_display_axis><disp:vertical_display_direction>Bottom to Top</disp:vertical_display_direction></disp:Display_Direction>"),
        (">Line<", ">Time<"), (">Sample<", ">Wavelength<")),
      1, 2, 3, 4, 5, 6).Arrays[0];
    Assert.That((array.Width, array.Height), Is.EqualTo((2, 3)));
    Assert.That(array.ReadBand(0), Is.EqualTo(new double[] { 3, 6, 2, 5, 1, 4 }));
  }

  [TestCase("UnsignedByte", "UnsignedBitString", "UnsignedBitString")]
  [TestCase("UnsignedByte", "7", "arrays of 7")]
  [TestCase("<data_type>UnsignedByte</data_type>", "", "without a type")]
  [TestCase("Last Index Fastest", "First Index Fastest", "First Index Fastest")]
  [TestCase("<offset unit=\"byte\">0", "<offset unit=\"byte\">-1", "byte -1")]
  [TestCase("<offset unit=\"byte\">0", "<offset unit=\"byte\">1", "cut off")]
  [TestCase("<offset unit=\"byte\">0", "<offset unit=\"byte\">9223372036854775807", "cut off")]
  [TestCase("<elements>2<", "<elements>0<", "0 elements")]
  [TestCase("<elements>2<", "<elements>2147483647<", "cut off")]
  [TestCase("<elements>2</elements>", "", "unknown number")]
  [TestCase("<sequence_number>2<", "<sequence_number>1<", "not in an order")]
  [TestCase("<sequence_number>2<", "<sequence_number>3<", "not in an order")]
  [TestCase("<axes>2<", "<axes>3<", "states 3 axes and describes 2")]
  [TestCase("UnsignedByte</data_type>", "UnsignedByte</data_type><scaling_factor>much</scaling_factor>", "scaling_factor much")]
  [TestCase("UnsignedByte</data_type>", "UnsignedByte</data_type><value_offset>NaN</value_offset>", "value_offset NaN")]
  [TestCase("</Array_2D>", "<Object_Statistics><bit_mask>111111111</bit_mask></Object_Statistics></Array_2D>", "bit mask")]
  [TestCase("<File><file_name>data.img</file_name></File>", "", "which file")]
  [TestCase("Array_2D", "Table_Binary", "no array and no picture")]
  [TestCase("</Product_Observational>", "", "broken")]
  [TestCase("<Product_Observational", "<!DOCTYPE x [<!ENTITY a \"b\">]><Product_Observational", "no PDS4 label")]
  [TestCase("<Observation_Area>", "<Observation_Area>&#0;", "broken")]
  [Category("Unit")]
  public void WhatNoProductCanHave_IsRefusedByName(string from, string to, string named)
    => Assert.That(() => _Parts(_Label((from, to)), 1, 2, 3, 4, 5, 6), Throws.InstanceOf<InvalidDataException>().With.Message.Contains(named));

  [Test]
  [Category("Unit")]
  public void ALabelThatNestsWithoutEnd_IsRefused() {
    static string Nested(int depth) => "<Observation_Area>" + string.Concat(Enumerable.Repeat("<a>", depth)) + string.Concat(Enumerable.Repeat("</a>", depth));
    Assert.That(_Parts(_Label(("<Observation_Area>", Nested(200))), 1, 2, 3, 4, 5, 6).Arrays, Has.Count.EqualTo(1));
    Assert.That(() => _Parts(_Label(("<Observation_Area>", Nested(1_000_000))), 1, 2, 3, 4, 5, 6), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("deeper"));
  }

  [TestCase("../secret.img")]
  [TestCase("/etc/hostname")]
  [TestCase("..\\secret.img")]
  [TestCase("C:secret.img")]
  [TestCase("..")]
  [Category("Unit")]
  public void ALabelThatLeadsElsewhere_IsRefused(string name) {
    var file = this._File("label.xml");
    File.WriteAllBytes(file.FullName, _Label(("data.img", name)));
    Assert.That(() => Pds4Reader.FromFile(file), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("beside the label"));
  }

  [Test]
  [Category("Unit")]
  public void ALabelWithoutItsData_SaysWhichFileIsMissing() {
    var file = this._File("label.xml");
    File.WriteAllBytes(file.FullName, _Label());
    Assert.That(() => Pds4Reader.FromFile(file), Throws.InstanceOf<FileNotFoundException>().With.Message.Contains("data.img"));
    Assert.That(() => Pds4Reader.FromSpan(_Label()), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("opened by name"));
    Assert.That(() => Pds4Reader.FromSpan([]), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void ABrowsePictureLeftBehind_IsPassedOver() {
    // The labels of InSight's cameras name a picture that comes in a folder of its own.
    var file = this._File("label.xml");
    File.WriteAllBytes(file.FullName, _Label(("</Product_Observational>", "<File_Area_Browse><File><file_name>browse.jpg</file_name></File><Encoded_Image><encoding_standard_id>JPEG</encoding_standard_id></Encoded_Image></File_Area_Browse></Product_Observational>")));
    File.WriteAllBytes(this._File("data.img").FullName, [1, 2, 3, 4, 5, 6]);
    var product = Pds4Reader.FromFile(file);
    Assert.That((Pds4File.ImageCount(product), product.EncodedImages.Count), Is.EqualTo((1, 0)));
    Assert.That(product.MissingFiles, Is.EqualTo(new[] { "browse.jpg" }));
    Assert.That(product.Files.Keys, Is.EqualTo(new[] { "data.img" }));
    Assert.That(Pds4File.ToRawImage(product).PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6 }));
  }

  // ------------------------------------------------------------------------------------------
  // As pictures and back
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void Bytes_AreShownAsTheyAre_WithoutThoseThatAreNoData() {
    var product = Pds4File.Create(4, 1, [[0, 1, double.NaN, 255]], Pds4DataType.UnsignedByte, missing: 200);
    var picture = Pds4File.ToRawImage(product);
    Assert.That((picture.Format, product.Files["image.img"]), Is.EqualTo((PixelFormat.GrayAlpha16, new byte[] { 0, 1, 200, 255 })));
    Assert.That(picture.PixelData, Is.EqualTo(new byte[] { 0, 255, 1, 255, 0, 0, 255, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void Fractions_AreSpreadAndSaturationIsBlackAndWhite() {
    var data = new[] { -1.5f, 0, 1.5f, 99, -99, float.PositiveInfinity }.SelectMany(static v => BitConverter.GetBytes(v)).ToArray();
    var picture = Pds4File.ToRawImage(_Parts(
      _Label(
        ("UnsignedByte</data_type>", "IEEE754LSBSingle</data_type><scaling_factor>2</scaling_factor><value_offset>-10</value_offset>"),
        ("</Array_2D>", "<Special_Constants><high_instrument_saturation>99</high_instrument_saturation><low_instrument_saturation>-99</low_instrument_saturation></Special_Constants></Array_2D>")),
      data));
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.Gray16));
    Assert.That(picture.PixelData, Is.EqualTo(new byte[] { 0, 0, 128, 0, 255, 255, 255, 255, 0, 0, 255, 255 }));
    Assert.That((_Text(picture)["PDS4.LowestValue"], _Text(picture)["PDS4.HighestValue"]), Is.EqualTo(("-13", "-7")));
  }

  [Test]
  [Category("Unit")]
  public void ThreeBandsAreColours_AndOthersAreAPictureEach() {
    double[][] bands = [[10], [20], [30], [40]];
    foreach (var interleave in Enum.GetValues<Pds4Interleave>()) {
      Assert.That(Pds4File.ToRawImage(Pds4File.Create(1, 1, bands[..3], Pds4DataType.UnsignedByte, interleave: interleave)).PixelData, Is.EqualTo(new byte[] { 10, 20, 30 }));
      foreach (var count in new[] { 1, 2, 4 }) {
        var product = Pds4File.Create(1, 1, bands[..count], Pds4DataType.UnsignedByte, interleave: interleave);
        Assert.That(Pds4File.ImageCount(product), Is.EqualTo(count));
        Assert.That(Pds4File.ToRawImage(product, count - 1).PixelData, Is.EqualTo(new[] { (byte)(count * 10) }));
        Assert.That(() => Pds4File.ToRawImage(product, count), Throws.InstanceOf<ArgumentOutOfRangeException>());
      }
    }

    // Three lines of a spectrum are no colours.
    var spectrum = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Pds4File.Create(1, 1, bands[..3], Pds4DataType.UnsignedByte).Label).Replace("Array_3D_Image", "Array_3D_Spectrum").Replace("Color_Display_Settings", "Other_Settings"));
    Assert.That(Pds4File.ImageCount(Pds4Reader.FromParts(spectrum, new Dictionary<string, byte[]> { ["image.img"] = [1, 2, 3] })), Is.EqualTo(3));
  }

  [Test]
  [Category("Unit")]
  public void BandsNamedAsColours_ComeBeforeAllBands() {
    var four = Pds4File.Create(1, 1, [[10], [20], [30], [40]], Pds4DataType.UnsignedByte);
    var label = Encoding.UTF8.GetString(four.Label).Replace(
      "</disp:Display_Direction>",
      "</disp:Display_Direction><disp:Color_Display_Settings><disp:color_display_axis>Band</disp:color_display_axis><disp:red_channel_band>4</disp:red_channel_band><disp:green_channel_band>2</disp:green_channel_band><disp:blue_channel_band>1</disp:blue_channel_band></disp:Color_Display_Settings>");
    var product = Pds4Reader.FromParts(Encoding.UTF8.GetBytes(label), four.Files);
    Assert.That(product.Arrays[0].ColorBands, Is.EqualTo((3, 1, 0)));
    Assert.That(Pds4File.ImageCount(product), Is.EqualTo(5));
    Assert.That(Pds4File.ToRawImage(product, 0).PixelData, Is.EqualTo(new byte[] { 40, 20, 10 }));
    Assert.That(Pds4File.ToRawImage(product, 1).PixelData, Is.EqualTo(new byte[] { 10 }));
    Assert.That(Pds4File.ReadImageInfo(product.Label)!.Value.FrameCount, Is.EqualTo(5));
  }

  [Test]
  [Category("Unit")]
  public void EveryKindOfPicture_ComesBackAsItWas() {
    foreach (var (format, bytes) in new[] { (PixelFormat.Gray8, 1), (PixelFormat.Gray16, 2), (PixelFormat.Rgb24, 3), (PixelFormat.Rgb48, 6) })
      foreach (var (width, height) in new[] { (1, 1), (7, 5), (300, 2) }) {
        var picture = _Pattern(width, height, format, bytes, static i => i * 7 + i / 256);
        var again = Pds4File.ToRawImage(Pds4Reader.FromFile(this._Write(Pds4File.FromRawImage(picture, this._File("a.xml")), "a.xml")));
        Assert.That((again.Width, again.Height, again.Format), Is.EqualTo((width, height, format)));
        Assert.That(again.PixelData, Is.EqualTo(picture.PixelData));
      }
  }

  [Test]
  [Category("Unit")]
  public void TransparentPixels_BecomeElementsWithoutData() {
    // Every byte is in use, so that none is left to stand for no data.
    var full = _Pattern(257, 1, PixelFormat.GrayAlpha16, 2, static i => i % 2 == 0 ? i / 2 : i < 514 - 1 ? 255 : 0);
    var product = Pds4File.FromRawImage(full);
    Assert.That((product.Arrays[0].DataType, product.Arrays[0].ReadBand(0)[^1]), Is.EqualTo((Pds4DataType.SignedLSB2, -32768d)));
    var again = Pds4File.ToRawImage(product);
    Assert.That(again.PixelData[^2..], Is.EqualTo(new byte[] { 0, 0 }));
    Assert.That(again.ToRgba32().Take(256 * 4), Is.EqualTo(full.ToRgba32().Take(256 * 4)));

    var some = Pds4File.FromRawImage(_Pattern(4, 1, PixelFormat.GrayAlpha16, 2, static i => i == 7 ? 0 : i == 1 ? 128 : i * 30));
    Assert.That((some.Arrays[0].DataType, some.Arrays[0].ReadBandKinds(0)[3]), Is.EqualTo((Pds4DataType.UnsignedByte, Pds4SpecialConstant.Missing)));
  }

  [TestCase("byte_pds4_cart_1700.xml")]
  [TestCase("gdal-signed-map.xml")]
  [TestCase("gdal-byte.xml")]
  [TestCase("gdal-signed-byte.xml")]
  [TestCase("made-mirrored-msb.xml")]
  [Category("Unit")]
  public void ThePictureOfAnArray_GivesBackItsElementsAndItsLabel(string name) {
    var product = _Read(name);
    var array = product.Arrays[0];
    var again = Pds4Reader.FromFile(this._Write(Pds4File.FromRawImage(Pds4File.ToRawImage(product), this._File("again.lblx")), "again.lblx"));
    var back = again.Arrays[0];
    Assert.That((back.DataType, back.ScalingFactor, back.ValueOffset, back.LocalIdentifier), Is.EqualTo((array.DataType, array.ScalingFactor, array.ValueOffset, array.LocalIdentifier ?? "image")));

    // Saturated elements come back as the highest value there is.
    if (!array.ReadBandKinds(0).Any(static k => k == Pds4SpecialConstant.Saturated))
      Assert.That(back.ReadBand(0), Is.EqualTo(array.ReadBand(0)));

    Assert.That(back.ReadBandKinds(0).Select(static k => k == Pds4SpecialConstant.Missing), Is.EqualTo(array.ReadBandKinds(0).Select(static k => k == Pds4SpecialConstant.Missing)));
    Assert.That(again.GeoTransform, Is.EqualTo(product.GeoTransform));
    Assert.That((again.LogicalIdentifier, again.Title), Is.EqualTo((product.LogicalIdentifier, product.Title)));
    Assert.That(again.Files.Keys, Is.EqualTo(new[] { "again.img" }));
  }

  [Test]
  [Category("Unit")]
  public void APictureOfAnotherSize_LosesTheMapAndKeepsTheRange() {
    var picture = Pds4File.ToRawImage(_Read("gdal-signed-map.xml"));
    var product = Pds4File.FromRawImage(new() { Width = 1, Height = 1, Format = PixelFormat.Gray16, PixelData = [255, 255], Metadata = picture.Metadata });
    Assert.That(product.GeoTransform, Is.Null);
    Assert.That(product.Arrays[0].DataType, Is.EqualTo(Pds4DataType.SignedLSB2));
    Assert.That(product.Arrays[0].ReadBand(0)[0] * 0.25 - 5.5, Is.EqualTo(double.Parse(_Text(picture)["PDS4.HighestValue"], CultureInfo.InvariantCulture)));
  }

  [Test]
  [Category("Unit")]
  public void ALabelThatIsNone_DoesNoHarm() {
    foreach (var text in new[] { "", "nonsense", "<Product_Observational", "<Product_Observational xmlns=\"http://pds.nasa.gov/pds4/pds/v1\" />" }) {
      var picture = new RawImage { Width = 1, Height = 1, Format = PixelFormat.Gray8, PixelData = [9], Metadata = new() { TextEntries = [new("PDS4.Size", "1x1"), new("PDS4.Label", text), new("PDS4.DataType", "77")] } };
      Assert.That(Pds4File.FromRawImage(picture).Arrays[0].ReadBand(0), Is.EqualTo(new double[] { 9 }), text);
    }
  }

  [Test]
  [Category("Unit")]
  public void WhatATypeCannotHold_IsNotWritten() {
    Assert.That(() => Pds4File.Create(1, 1, [[256]], Pds4DataType.UnsignedByte), Throws.ArgumentException);
    Assert.That(() => Pds4File.Create(1, 1, [[0.5]], Pds4DataType.SignedLSB8), Throws.ArgumentException);
    Assert.That(() => Pds4File.Create(1, 1, [[Math.Pow(2, 63)]], Pds4DataType.SignedLSB8), Throws.ArgumentException);
    Assert.That(() => Pds4File.Create(1, 1, [[double.NaN]], Pds4DataType.SignedLSB2), Throws.ArgumentException);
    Assert.That(() => Pds4File.Create(1, 1, [[1]], Pds4DataType.ComplexLSB8), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(() => Pds4File.Create(1, 1, [[1, 2]], Pds4DataType.UnsignedByte), Throws.ArgumentException);
    Assert.That(() => Pds4File.Create(1, 1, [[1]], Pds4DataType.UnsignedByte, dataFileName: "../a.img"), Throws.ArgumentException);
    Assert.That(Pds4File.Create(1, 1, [[Math.Pow(2, 63)]], Pds4DataType.UnsignedMSB8).Files["image.img"], Is.EqualTo(new byte[] { 128, 0, 0, 0, 0, 0, 0, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void DataIsNeverWrittenOverItsLabel() {
    var product = Pds4File.FromRawImage(_Pattern(2, 2, PixelFormat.Gray8, 1, static _ => 9), new FileInfo("a.xml"));
    Assert.That(() => this._Write(product, "a.img"), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void NamesOutsideOfAscii_LeadToTheData() {
    var picture = _Pattern(3, 2, PixelFormat.Gray8, 1, static i => i + 1);
    var file = this._File("Mars – <Übersicht> & mehr.xml");
    if (OperatingSystem.IsWindows())
      file = this._File("Mars – Übersicht & mehr.xml");

    this._Write(Pds4File.FromRawImage(picture, file), file.Name);
    Assert.That(Pds4File.ToRawImage(Pds4Reader.FromFile(file)).PixelData, Is.EqualTo(picture.PixelData));
  }
}
