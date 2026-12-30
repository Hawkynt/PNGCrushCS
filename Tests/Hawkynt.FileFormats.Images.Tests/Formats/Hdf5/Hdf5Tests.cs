using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.NetCdf;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Hdf5.Tests;

[TestFixture]
public sealed class Hdf5Tests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Hdf5Fixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static Hdf5File _Read(string name) => Hdf5Reader.FromFile(new(_Fixture(name)));

  private static Hdf5File _Again(Hdf5File file) => Hdf5Reader.FromBytes(Hdf5Writer.ToBytes(file));

  private static string _Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

  private static Hdf5File _Sample(string name) {
    if (new[] { _Fixture(name), Path.Combine(Environment.GetEnvironmentVariable("HDF5_SAMPLES") ?? "", name) }.FirstOrDefault(File.Exists) is { } path)
      return Hdf5Reader.FromFile(new(path));

    Assert.Ignore($"HDF5_SAMPLES does not point at a folder with {name}.");
    throw new InvalidOperationException();
  }

  private static ushort[] _Words(RawImage image) => [.. image.PixelData.Chunk(2).Select(static w => (ushort)(w[0] << 8 | w[1]))];

  private static Hdf5File _FileOf(params Hdf5Dataset[] datasets) => new() { Root = new() { Links = [.. datasets.Select(static (d, i) => new Hdf5Link("d" + i, d))] } };

  private static Hdf5Dataset _Grid(Hdf5DataType type, long[] dimensions, double[] values, params Hdf5Attribute[] attributes)
    => new() { Type = type, Dimensions = dimensions, Data = Hdf5Numbers.ToBytes(type, values), Attributes = attributes };

  private static readonly Hdf5DataType _byte = Hdf5DataType.Integer(1, false);

  // ------------------------------------------------------------------------------------------
  // Against libhdf5 and GDAL
  // ------------------------------------------------------------------------------------------

  private static IEnumerable<TestCaseData> _Rows(string table)
    => File.ReadLines(_Fixture(table)).Select(static l => l.Split('\t')).GroupBy(static e => e[0]).Select(static g => new TestCaseData(g.Key, g.ToArray()).SetName($"{{m}}({g.Key})"));

  private static IEnumerable<TestCaseData> Values() => _Rows("expected-values.tsv");

  private static IEnumerable<TestCaseData> Rasters() => _Rows("expected-rasters.tsv");

  private static void _CompareValues(Hdf5File file, string[][] rows) {
    static string Size(IReadOnlyList<long>? dimensions) => dimensions == null ? "null" : dimensions.Count == 0 ? "one" : string.Join(' ', dimensions);

    var names = new HashSet<string>();
    foreach (var row in rows) {
      var (path, attribute) = row[1].Split('@', 2) is [var before, var behind] ? (before, behind) : (row[1], null);
      var item = file.Find(path);
      Assert.That(item, Is.Not.Null, row[1]);
      names.Add(path);
      if (attribute != null) {
        var found = item!.Attribute(attribute)!;
        Assert.That(Size(found.Dimensions), Is.EqualTo(row[2]), row[1]);
        if (row[3] != "-")
          Assert.That(_Hash(found.Data), Is.EqualTo(row[3]), row[1]);
      } else if (item is Hdf5Dataset dataset) {
        Assert.That(Size(dataset.Dimensions), Is.EqualTo(row[2]), row[1]);
        if (row[3] != "-")
          Assert.That(_Hash(dataset.ReadData()), Is.EqualTo(row[3]), row[1]);
      } else
        Assert.That(item is Hdf5Group ? "Group" : "Datatype", Is.EqualTo(row[2]), row[1]);
    }

    // Nothing more is there than libhdf5 finds. It gives an object that has several names under the first by the alphabet.
    Hdf5Object[] all = [file.Root, .. file.Root.Descend()];
    Assert.That(all, Has.Length.EqualTo(names.Count));
    Assert.That(all.Sum(static o => o.Attributes.Count), Is.EqualTo(rows.Count(static r => r[1].Contains('@'))));
  }

  [TestCaseSource(nameof(Values))]
  [Category("Unit")]
  public void EveryValueAndAttribute_AgreesWithLibHdf5(string name, string[][] rows) {
    var file = _Sample(name);
    _CompareValues(file, rows);

    if (name == "made-huge.h5") {
      Assert.That(() => Hdf5Writer.ToBytes(file), Throws.TypeOf<NotSupportedException>());
      return;
    }

    // And so it does after the file has been written again, whatever its structures and filters were.
    var again = _Again(file);
    _CompareValues(again, rows);
    Assert.That(again.UserBlock, Is.EqualTo(file.UserBlock));
  }

  private static double _Number(string text) => text == "nan" ? double.NaN : double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

  [TestCaseSource(nameof(Rasters))]
  [Category("Unit")]
  public void EveryRasterAndItsPlace_AgreeWithGdal(string name, string[][] rows) {
    var file = _Sample(name);
    var netCdf = Hdf5NetCdf.ReadAll(file.Root).SelectMany(static f => f.Rasters).ToArray();
    Assert.That(netCdf, rows[0][1] == "netCDF" ? Is.Not.Empty : Is.Empty);
    foreach (var row in rows) {
      int[] size;
      double? noData;
      double[]? place;
      Func<int, double[]> read;
      if (rows[0][1] == "netCDF") {
        // What only holds coordinates is not shown. Complex numbers and other compounds have no counterpart here.
        if (Array.Find(netCdf, r => r.Variable.Name == row[2][(row[2].LastIndexOf('/') + 1)..]) is not { } raster)
          continue;

        (size, noData, place, read) = ([raster.Width, raster.Height, raster.Bands], raster.NoData, raster.GeoTransform, raster.ReadBand);
      } else {
        var dataset = (Hdf5Dataset)file.Find(row[2])!;
        if (dataset.Type.Class is Hdf5TypeClass.Compound || dataset.Says("CLASS", "PALETTE"))
          continue;

        // Three channels behind each other are a picture here, and as many columns to GDAL.
        var raster = file.Rasters.FirstOrDefault(r => r.Dataset == dataset) ?? Hdf5Raster.Of(dataset).First();
        if (raster.Kind == Hdf5RasterKind.Color)
          continue;

        (size, noData, place, read) = ([raster.Width, raster.Height, raster.Bands], raster.NoData, raster.GeoTransform, raster.ReadBand);
      }

      Assert.That(size, Is.EqualTo(row[3..6].Select(int.Parse)), row[2]);

      // The binding for Python does not tell what GDAL gives for 64 bits without a sign.
      if (row[2] != "/uint64_var")
        Assert.That((float?)noData, row[6] == "None" ? Is.Null : Is.EqualTo((float?)_Number(row[6])), row[2]);

      // For an HDF5 file that is not HDF-EOS5 GDAL has no way to be told a place.
      if (name != "written-placed.h5")
        Assert.That(place, row[7] == "-" ? Is.Null : Is.EqualTo(row[7].Split(' ').Select(_Number)).Within(1e-9).Percent, row[2]);
      var values = Enumerable.Range(0, size[2]).SelectMany(read)
        .SelectMany(static v => BitConverter.GetBytes(double.IsNaN(v) ? 0x7FF8000000000000 : BitConverter.DoubleToInt64Bits(v))).ToArray();
      Assert.That(_Hash(values), Is.EqualTo(row[8]), row[2]);
    }
  }

  private static IEnumerable<TestCaseData> WrittenFiles() => Hdf5WrittenFiles.Names.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  /// <summary>The committed bytes are those libhdf5 and GDAL have read, so this is what ties their word to the writer.</summary>
  /// <remarks>None of these files is compressed, as what Deflate gives is not the same with every version of .NET.</remarks>
  [TestCaseSource(nameof(WrittenFiles))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatTheOraclesRead(string name) => Assert.That(Hdf5Writer.ToBytes(Hdf5WrittenFiles.Make(name)), Is.EqualTo(_Bytes(name)));

  // ------------------------------------------------------------------------------------------
  // The container
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void Files_AreKnownByTheirContent() {
    foreach (var path in Directory.GetFiles(_Fixture(""), "*.h5").Concat(Directory.GetFiles(_Fixture(""), "*.nc"))) {
      Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.EqualTo(ImageFormat.Hdf5), path);
      Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(path)), Is.EqualTo(ImageFormat.Hdf5), path);
    }
  }

  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Bmp)]
  [TestCase(ImageFormat.NetCdf)]
  [Category("Unit")]
  public void OtherPicturesUnderTheseNames_AreNotTakenForHdf5(ImageFormat format) {
    var data = FormatRegistry.Write(Hdf5WrittenFiles.Picture(8, 8, PixelFormat.Rgb24, 3, static i => (byte)(i * 7)), format)!;
    var folder = Directory.CreateTempSubdirectory("hdf5");
    try {
      foreach (var extension in new[] { ".h5", ".hdf5", ".he5", ".nc" }) {
        var file = new FileInfo(Path.Combine(folder.FullName, "picture" + extension));
        File.WriteAllBytes(file.FullName, data);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), extension);
      }
    } finally {
      folder.Delete(true);
    }

    Assert.That(() => Hdf5Reader.FromBytes(data), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void LinksAttributesReferencesAndTheUserBlock_SurviveWriting() {
    foreach (var name in new[] { "made-earliest.h5", "made-latest.h5" }) {
      var file = _Again(_Read(name));
      Assert.That(file.Find("/again"), Is.SameAs(file.Find("/half")), name);
      Assert.That(file.Find("/many/loop"), Is.SameAs(file.Root), name);
      Assert.That(file.Find("/soft"), Is.SameAs(file.Find("/order/mid")), name);
      Assert.That(file.Root.Links.Single(static l => l.Name == "external"), Is.EqualTo(new Hdf5Link("external", null, "/b", "other.h5")), name);
      Assert.That(((Hdf5Group)file.Find("/order")!).Links.Select(static l => l.Name), Is.EqualTo(new[] { "zeta", "alpha", "mid" }), name);
      Assert.That((file.Root.Attribute("word")!.Text, file.UserBlock.Length), Is.EqualTo(("Größe", 512)), name);

      Hdf5Attribute Seen(string path) => new() { Name = "x", Type = ((Hdf5Dataset)file.Find(path)!).Type, Storage = ((Hdf5Dataset)file.Find(path)!).Layout!.Storage, Data = ((Hdf5Dataset)file.Find(path)!).ReadData() };
      Assert.That(Seen("/words").Texts, Is.EqualTo(new[] { "one", "", "drei" }), name);
      Assert.That(Seen("/points").References, Is.EqualTo(new[] { file.Find("/half")!.Id, file.Find("/order")!.Id }), name);
    }
  }

  [Test]
  [Category("Unit")]
  public void MembersOfRecords_AreRastersOfTheirOwn() {
    var rasters = _Read("made-latest.h5").Rasters.ToDictionary(static r => r.Name);
    Assert.That(rasters.Keys.Where(static n => n.StartsWith("/records") || n.StartsWith("/tables") || n.StartsWith("/complex")),
      Is.EquivalentTo(new[] { "/records.red", "/records.pair", "/records.deep.a", "/records.deep.b", "/tables.picture", "/complex.r", "/complex.i" }));
    Assert.That((rasters["/tables.picture"].Width, rasters["/tables.picture"].Height, rasters["/tables.picture"].Bands), Is.EqualTo((5, 4, 3)));
    Assert.That(rasters["/complex.i"].ReadBand(0), Is.All.EqualTo(1));

    var records = ((Hdf5Dataset)rasters["/records.deep.a"].Dataset).ReadData();
    Assert.That(rasters["/records.deep.a"].ReadBand(0)[5], Is.EqualTo(BinaryPrimitives.ReadInt32BigEndian(records.AsSpan(5 * 23 + 17))));
  }

  [Test]
  [Category("Unit")]
  public void AFileCutOffAnywhere_IsRefusedOrHasNoValues() {
    foreach (var name in new[] { "u8be.h5", "written-tree.h5", "h5stat_tsohm.h5" }) {
      var data = _Bytes(name);
      for (var length = 0; length < data.Length; length += 7)
        Assert.That(() => Hdf5Reader.FromSpan(data.AsSpan(0, length)), Throws.TypeOf<InvalidDataException>(), $"{name} at {length}");
    }
  }

  [TestCase("written-indexed.h5")]
  [TestCase("written-tree.h5")]
  [TestCase("h5stat_tsohm.h5")]
  [TestCase("complex.h5")]
  [TestCase("FillValue_of_different_type.h5")]
  [Category("Unit")]
  public void ChangedBytes_AreReadOrRefused(string name) {
    var whole = _Bytes(name);
    for (var at = 0; at < Math.Min(whole.Length, 4000); ++at)
      foreach (var change in new byte[] { 0x80, 0x01, 0xFF }) {
        var data = (byte[])whole.Clone();
        data[at] ^= change;
        Assert.That(() => Hdf5File.ReadImageInfo(data), Throws.Nothing, $"at {at}");
        try {
          var file = Hdf5Reader.FromBytes(data);
          if (Hdf5File.ImageCount(file) > 0)
            Hdf5File.ToRawImage(file);
        } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
          // Said by name, which is all that is asked for.
        }
      }
  }

  [Test]
  [Category("Unit")]
  public void AHugeDatasetNobodyWrote_IsRefusedBeforeThereIsRoomForIt() {
    var file = _Again(_FileOf(new Hdf5Dataset { Type = _byte, Dimensions = [0, 40000], MaximumDimensions = [-1, 40000], ChunkDimensions = [100, 100] }));
    var data = Hdf5Writer.ToBytes(file);

    // The dataspace says 0 rows; 40000 of them make 1.6 GB of nothing. The header's checksum has to be right for that.
    var space = data.AsSpan().IndexOf((byte[])[2, 2, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0x40, 0x9C]);
    BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(space + 4), 40000);
    var start = data.AsSpan(0, space).LastIndexOf("OHDR"u8);
    var length = 10 + BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(start + 6));
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(start + length), Hdf5Checksum.Lookup3(data.AsSpan(start, length)));

    var huge = Hdf5Reader.FromBytes(data);
    Assert.That(huge.Rasters.Single().Height, Is.EqualTo(40000));
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.That(() => Hdf5File.ToRawImage(huge), Throws.TypeOf<InvalidDataException>());
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void WhatNoFileCanHold_IsNotWritten() {
    Assert.That(() => Hdf5Writer.ToBytes(new() { UserBlock = new byte[100] }), Throws.ArgumentException);
    Assert.That(() => Hdf5Writer.ToBytes(new() { Root = new() { Links = [new("a/b", new Hdf5Group())] } }), Throws.ArgumentException);
    Assert.That(() => Hdf5Writer.ToBytes(_FileOf(new Hdf5Dataset { Type = _byte, Dimensions = [5], Data = new byte[4] })), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => Hdf5Writer.ToBytes(new() { Root = new() { Attributes = [Hdf5Attribute.Of("long", new string('x', 70000))] } }), Throws.TypeOf<NotSupportedException>());
  }

  // ------------------------------------------------------------------------------------------
  // Rasters and pictures
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void ImagesOfTheSpecification_AreDrawnAsTheySay() {
    var file = _Read("ex_image2.h5");
    byte[] Raw(string name) => ((Hdf5Dataset)file.Find(name)!).ReadData();

    // Each pixel is an entry of the palette in the dataset beside.
    Assert.That(file.Rasters.Select(static r => r.Name), Is.EqualTo(new[] { "/image24bitpixel", "/image8bit" }));
    var indexed = Hdf5File.ToRawImage(file, 1);
    Assert.That((indexed.Format, indexed.PaletteCount), Is.EqualTo((PixelFormat.Indexed8, 256)));
    Assert.That((indexed.PixelData, indexed.Palette), Is.EqualTo((Raw("image8bit"), Raw("palette"))));

    // Red, green and blue lie side by side.
    var pixel = Hdf5File.ToRawImage(file, 0);
    Assert.That((pixel.Width, pixel.Height, pixel.Format), Is.EqualTo((227, 149, PixelFormat.Rgb24)));
    Assert.That(pixel.PixelData, Is.EqualTo(Raw("image24bitpixel")));
  }

  private static Hdf5Attribute[] _ImageOf(params Hdf5Attribute[] more) => [Hdf5Attribute.Of("CLASS", "IMAGE"), .. more];

  [TestCase("UL", new byte[] { 1, 2, 3, 4, 5, 6 })]
  [TestCase("LL", new byte[] { 4, 5, 6, 1, 2, 3 })]
  [TestCase("UR", new byte[] { 3, 2, 1, 6, 5, 4 })]
  [TestCase("LR", new byte[] { 6, 5, 4, 3, 2, 1 })]
  [Category("Unit")]
  public void TheCornerAnImageBeginsIn_IsHeeded(string origin, byte[] expected)
    => Assert.That(Hdf5File.ToRawImage(_FileOf(_Grid(_byte, [2, 3], [1, 2, 3, 4, 5, 6], _ImageOf(Hdf5Attribute.Of("DISPLAY_ORIGIN", origin))))).PixelData, Is.EqualTo(expected));

  [Test]
  [Category("Unit")]
  public void WhatAnImageSaysAboutItsSamples_IsHeeded() {
    byte[] Shown(long[] dimensions, double[] values, params Hdf5Attribute[] attributes) => Hdf5File.ToRawImage(_FileOf(_Grid(_byte, dimensions, values, _ImageOf(attributes)))).PixelData;

    Assert.That(Shown([1, 2], [0, 200], Hdf5Attribute.Of("IMAGE_WHITE_IS_ZERO", _byte, 1)), Is.EqualTo(new byte[] { 255, 55 }));
    Assert.That(Shown([1, 2], [0, 1], Hdf5Attribute.Of("IMAGE_SUBCLASS", "IMAGE_BITMAP")), Is.EqualTo(new byte[] { 0, 255 }));
    Assert.That(Shown([1, 2], [7, 9], Hdf5Attribute.Of("IMAGE_TRANSPARENCY", _byte, 9)), Is.EqualTo(new byte[] { 7, 255, 0, 0 }));
    Assert.That(Shown([1, 1, 3], [1, 2, 3], Hdf5Attribute.Of("IMAGE_COLORMODEL", "CMY")), Is.EqualTo(new byte[] { 254, 253, 252 }));
    Assert.That(Shown([1, 3, 2], [1, 2, 3, 4, 5, 6], Hdf5Attribute.Of("INTERLACE_MODE", "INTERLACE_LINE")), Is.EqualTo(new byte[] { 1, 3, 5, 2, 4, 6 }));
    Assert.That(Shown([3, 1, 2], [1, 2, 3, 4, 5, 6], Hdf5Attribute.Of("INTERLACE_MODE", "INTERLACE_PLANE")), Is.EqualTo(new byte[] { 1, 3, 5, 2, 4, 6 }));
    Assert.That(() => Shown([1, 1, 3], [1, 2, 3], Hdf5Attribute.Of("IMAGE_COLORMODEL", "YCbCr")), Throws.TypeOf<NotSupportedException>().With.Message.Contains("YCBCR"));
  }

  [Test]
  [Category("Unit")]
  public void Numbers_AreShownAsTheyAreOrSpread() {
    static ushort[] Shown(Hdf5DataType type, params double[] values) => _Words(Hdf5File.ToRawImage(_FileOf(_Grid(type, [1, values.Length], values))));

    Assert.That(Shown(Hdf5DataType.Integer(2, true), 0, 300, 32767), Is.EqualTo(new ushort[] { 0, 300, 32767 }));
    Assert.That(Shown(Hdf5DataType.Integer(2, true), -1, 0, 1), Is.EqualTo(new ushort[] { 0, 32768, 65535 }));
    Assert.That(Shown(Hdf5DataType.Integer(2, false), 0, 65535), Is.EqualTo(new ushort[] { 0, 65535 }));
    Assert.That(Shown(Hdf5DataType.Integer(8, false), 0, 65536), Is.EqualTo(new ushort[] { 0, 65535 }));
    Assert.That(Shown(Hdf5DataType.Float(8), double.MinValue, 0, double.MaxValue), Is.EqualTo(new ushort[] { 0, 32768, 65535 }));
    Assert.That(Shown(Hdf5DataType.Float(4), 4, 4), Is.EqualTo(new ushort[] { 0, 0 }));
    Assert.That(Shown(Hdf5DataType.Float(4), 1, double.NaN, 3), Is.EqualTo(new ushort[] { 0, 65535, 0, 0, 65535, 65535 }));

    var truth = _Read("made-latest.h5");
    var index = truth.Rasters.TakeWhile(static r => r.Name != "/truth").Sum(static r => r.Pictures);
    Assert.That(Hdf5File.ToRawImage(truth, index).PixelData, Is.EqualTo(((Hdf5Dataset)truth.Find("/truth")!).ReadData().Select(static b => (byte)(b * 255))));
  }

  [Test]
  [Category("Unit")]
  public void EveryBandOfEveryRaster_IsAnImage() {
    var file = _FileOf(_Grid(_byte, [2, 3, 1, 2], [.. Enumerable.Range(0, 12).Select(static i => (double)i)]), _Grid(_byte, [5, 5, 3], new double[75]));
    Assert.That(Hdf5File.ImageCount(file), Is.EqualTo(7));
    Assert.That(Hdf5File.ToRawImage(file, 4).PixelData, Is.EqualTo(new byte[] { 8, 9 }));
    Assert.That(Hdf5File.ToRawImage(file, 6).Format, Is.EqualTo(PixelFormat.Rgb24));
    Assert.That(() => Hdf5File.ToRawImage(file, 7), Throws.TypeOf<ArgumentOutOfRangeException>());
    Assert.That(() => Hdf5File.ToRawImage(file, -1), Throws.TypeOf<ArgumentOutOfRangeException>());

    var path = new FileInfo(_Fixture("ex_image2.h5"));
    Assert.That(FormatRegistry.GetEntry(ImageFormat.Hdf5)!.LoadAllRawImages!(path)!, Has.Count.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void AFileWithoutRasters_IsReadButDrawsNothing() {
    var file = _Again(new() { Root = new() { Attributes = [Hdf5Attribute.Of("title", "nothing")] } });
    Assert.That((Hdf5File.ImageCount(file), file.Root.Attribute("title")!.Text), Is.EqualTo((0, "nothing")));
    Assert.That(() => Hdf5File.ToRawImage(file), Throws.TypeOf<InvalidDataException>());
    Assert.That(Hdf5File.ReadImageInfo(Hdf5Writer.ToBytes(file)), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void TheInfo_TellsWhatADecodeGives() {
    foreach (var path in Directory.GetFiles(_Fixture(""), "*.h5").Concat(Directory.GetFiles(_Fixture(""), "*.nc"))) {
      var name = Path.GetFileName(path);
      var data = File.ReadAllBytes(path);
      var file = Hdf5Reader.FromBytes(data);
      var info = Hdf5File.ReadImageInfo(data);
      if (Hdf5File.ImageCount(file) == 0) {
        Assert.That(info, Is.Null, name);
        continue;
      }

      var picture = Hdf5File.ToRawImage(file);
      var mode = picture.IsIndexed ? "Indexed" : picture.Format is PixelFormat.Rgb24 or PixelFormat.Rgb48 or PixelFormat.Rgba32 or PixelFormat.Rgba64 ? "RGB" : "Grayscale";
      var isEight = picture.Format is PixelFormat.Indexed8 or PixelFormat.Gray8 or PixelFormat.GrayAlpha16 or PixelFormat.Rgb24 or PixelFormat.Rgba32;
      Assert.That(info!.Value with { Compression = null }, Is.EqualTo(new ImageInfo(picture.Width, picture.Height, (isEight ? 8 : 16) * (mode == "RGB" ? 3 : 1), mode, null, Hdf5File.ImageCount(file))), name);

      // The start of a file tells the same or nothing.
      Assert.That(Hdf5File.ReadImageInfo(data.AsSpan(0, data.Length / 2)), Is.Null, name);
    }
  }

  private static IEnumerable<TestCaseData> Pictures() => Hdf5WrittenFiles.Pictures.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  /// <summary>Together with what libhdf5 and GDAL say of the same files this says that they see the picture that went in.</summary>
  [TestCaseSource(nameof(Pictures))]
  [Category("Unit")]
  public void Pictures_ComeBackAsTheyWere(string name) {
    var picture = Hdf5WrittenFiles.Pictures[name]();
    var file = _Read(name);
    var back = Hdf5File.ToRawImage(file);
    Assert.That(Hdf5File.ImageCount(file), Is.EqualTo(1));
    Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((picture.Width, picture.Height, picture.Format)));
    Assert.That((back.Palette, back.AlphaTable), Is.EqualTo((picture.Palette, picture.AlphaTable)));
    if (!name.Contains("gaps")) {
      Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
      return;
    }

    // What a transparent pixel has below it is lost; everything else is not.
    foreach (var (now, before) in Enumerable.Zip(back.PixelData.Chunk(2), picture.PixelData.Chunk(2)))
      Assert.That(now, Is.EqualTo(before[1] == 0 ? new byte[2] : before));
  }

  [Test]
  [Category("Unit")]
  public void ALargePicture_IsCompressedAndComesBack() {
    var picture = Hdf5WrittenFiles.Picture(1031, 613, PixelFormat.Rgba64, 8, static i => (byte)(i >> 6));
    var data = Hdf5Writer.ToBytes(Hdf5File.FromRawImage(picture));
    var back = Hdf5File.ToRawImage(Hdf5Reader.FromBytes(data));
    Assert.That((back.Format, back.PixelData.AsSpan().SequenceEqual(picture.PixelData)), Is.EqualTo((PixelFormat.Rgba64, true)));
    Assert.That(data.Length, Is.LessThan(picture.PixelData.Length / 10));
    Assert.That(Hdf5File.ReadImageInfo(data)!.Value.Compression, Is.EqualTo("Deflate"));
  }

  [Test]
  [Category("Unit")]
  public void ASixteenBitPictureWithEveryValue_ComesBack() {
    byte[] words = [.. Enumerable.Range(0, 65536).SelectMany(static i => new[] { (byte)(i >> 8), (byte)i })];
    var back = Hdf5File.ToRawImage(_Again(Hdf5File.FromRawImage(new() { Width = 256, Height = 256, Format = PixelFormat.Gray16, PixelData = words })));
    Assert.That((back.Format, back.PixelData.AsSpan().SequenceEqual(words)), Is.EqualTo((PixelFormat.Gray16, true)));
  }

  [Test]
  [Category("Unit")]
  public void AnIndexedPictureWithSeveralOpacities_KeepsItsLook() {
    var picture = Hdf5WrittenFiles.Indexed(7, 3, [255, 128, 0, 255, 3]);
    Assert.That(Hdf5File.ToRawImage(_Again(Hdf5File.FromRawImage(picture))).ToRgba32(), Is.EqualTo(picture.ToRgba32()));
  }

  [TestCase("dummy_HDFEOS_with_geo_projection.h5", 0)]
  [TestCase("dummy_HDFEOS_with_utm_projection.h5", 0)]
  [TestCase("trmm-nc4z.nc", 1e-3)]
  [TestCase("byte_hdf5_starting_at_offset_1024.nc", 0)]
  [TestCase("uint16_netcdf4_without_fill.nc", 0)]
  [TestCase("made-filters.h5", 1e-2)]
  [Category("Unit")]
  public void ARasterConvertedByWayOfAPng_GetsItsNumbersNameAndPlaceBack(string name, double tolerance) {
    var file = _Read(name);
    var picture = Hdf5File.ToRawImage(file);
    var png = FormatRegistry.Write(FormatRegistry.Read(new FileInfo(_Fixture(name)))!, ImageFormat.Png)!;
    var again = _Again(Hdf5File.FromRawImage(FormatRegistry.Read(png)!));
    var raster = again.Rasters.Single();
    if (Hdf5NetCdf.ReadAll(file.Root) is [{ Rasters: [var netCdf, ..] }, ..]) {
      Assert.That((raster.Name, raster.CoordinateSystem), Is.EqualTo(("/" + netCdf.Variable.Name, netCdf.CoordinateSystem)));
      Assert.That(raster.ReadBand(0), Is.EqualTo(netCdf.ReadBand(0)).Within(tolerance));
      Assert.That(raster.GeoTransform, netCdf.GeoTransform == null ? Is.Null : Is.EqualTo(netCdf.GeoTransform).Within(1e-9));
    } else {
      var first = file.Rasters[0];
      Assert.That((raster.Name, raster.Type.ToString()), Is.EqualTo((first.Name, first.Type.ToString())));
      Assert.That(raster.ReadBand(0), Is.EqualTo(first.ReadBand(0)).Within(tolerance));
      Assert.That(raster.GeoTransform, first.GeoTransform == null ? Is.Null : Is.EqualTo(first.GeoTransform).Within(1e-9));
      Assert.That(raster.Dataset.TextOf("Projection"), Is.EqualTo(first.Projection.FirstOrDefault(static p => p.Name == "Projection").Value));
    }

    Assert.That(Hdf5File.ToRawImage(again).ToRgba32(), Is.EqualTo(picture.ToRgba32()));
  }
}
