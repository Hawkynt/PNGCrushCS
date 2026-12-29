using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Hdf5;
using FileFormat.NetCdf;

namespace FileFormat.Minc.Tests;

[TestFixture]
public sealed class MincTests {

  internal static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "MincFixtures", name);

  internal static byte[] Bytes(string name) => File.ReadAllBytes(Fixture(name));

  private static MincFile _Read(string name) => MincReader.FromFile(new(Fixture(name)));

  private static MincFile _Again(MincFile file) => MincReader.FromBytes(MincWriter.ToBytes(file));

  private static double[] _Numbers(string text) => text.Split(' ').Select(static v => double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();

  private static ushort[] _Words(RawImage image) => image.PixelData.Chunk(2).Select(static w => (ushort)(w[0] << 8 | w[1])).ToArray();

  private static string? _Text(RawImage image, string name) => image.Metadata?.TextEntries?.Where(e => e.Keyword == "MINC." + name).Select(static e => e.Text).FirstOrDefault();

  // ------------------------------------------------------------------------------------------
  // Against nibabel and libminc
  // ------------------------------------------------------------------------------------------

  /// <summary>One image of what nibabel and libminc's minctoraw read; capture_oracle.py says how.</summary>
  public sealed record Expected(string Name, string Image, int Version, string Type, string Dimensions, int Gaps, string Values, double[] Matrix) {

    public override string ToString() => $"{this.Name}:{this.Image}";
  }

  private static IEnumerable<Expected> _Table(string path) => File.ReadLines(path).Select(static line => {
    var e = line.Split('\t');
    return new Expected(e[0], e[1], int.Parse(e[2]), e[3], e[4], int.Parse(e[7]), e[8], _Numbers(e[9]));
  });

  private static IEnumerable<Expected> _Expected() => _Table(Fixture("expected.tsv"));

  private static void _AssertEqual(MincFile file, Expected expected) {
    var image = file.Images.Single(i => i.Name == expected.Image);
    var values = image.ReadValues();

    // The magnitudes of complex numbers differ in the last bit between libraries.
    var bytes = values.Select(v => image.IsComplex ? (float)v : v).SelectMany(static v => BitConverter.GetBytes(double.IsNaN(v) ? 0 : v + 0.0)).ToArray();
    Assert.Multiple(() => {
      Assert.That(file.Version, Is.EqualTo(expected.Version));
      Assert.That(image.DataType.ToString().ToLowerInvariant(), Is.EqualTo(expected.Type));
      Assert.That(string.Join(',', image.Dimensions.Select(static d => $"{d.Name}={d.Length}")), Is.EqualTo(expected.Dimensions));
      Assert.That(values.Count(double.IsNaN), Is.EqualTo(expected.Gaps));
      Assert.That(Convert.ToHexString(SHA256.HashData(bytes)), Is.EqualTo(expected.Values).IgnoreCase);
      if (expected.Image == "image")
        Assert.That(image.VoxelToWorld().Cast<double>(), Is.EqualTo(expected.Matrix).Within(1e-12));
    });
  }

  [TestCaseSource(nameof(_Expected))]
  public void Voxels_AreWhatTheOraclesRead_AndStayWhenWrittenAgain(Expected expected) {
    var file = MincWrittenFiles.All.TryGetValue(expected.Name, out var make) ? MincReader.FromBytes(MincWriter.ToBytes(make())) : _Read(expected.Name);
    _AssertEqual(file, expected);
    _AssertEqual(_Again(file), expected);
  }

  [Test]
  public void Table_NamesEveryFixtureAndEveryWrittenFile() {
    var files = Directory.GetFiles(Fixture(""), "*.mnc").Select(Path.GetFileName);
    Assert.That(_Expected().Select(static e => e.Name).Distinct(), Is.EquivalentTo(files.Concat(MincWrittenFiles.All.Keys)));
  }

  /// <summary>Larger files that are not kept here. MINC_SAMPLES names a folder of them with the table capture_oracle.py wrote as expected.tsv.</summary>
  [Test]
  public void Voxels_OfMoreFiles_AreWhatTheOraclesRead() {
    if (Environment.GetEnvironmentVariable("MINC_SAMPLES") is not { Length: > 0 } folder)
      Assert.Ignore("MINC_SAMPLES does not name a folder of samples.");
    else
      foreach (var expected in _Table(Path.Combine(folder, "expected.tsv")))
        _AssertEqual(MincReader.FromFile(new(Path.Combine(folder, expected.Name))), expected);
  }

  // ------------------------------------------------------------------------------------------
  // Files made here: MINC 1 of two slices, each of two rows and three columns
  // ------------------------------------------------------------------------------------------

  private static NetCdfVariable _Limit(string name, params double[] values) => new() {
    Name = name, Type = NetCdfType.Double, DimensionIds = values.Length == 1 ? [] : [0], Data = NetCdfNumbers.ToBytes(NetCdfType.Double, values),
  };

  private static NetCdfFile _Classic(NetCdfType type, double[] stored, NetCdfAttribute[] attributes, params NetCdfVariable[] others) => new() {
    Dimensions = [new("zspace", 2), new("yspace", 2), new("xspace", 3)],
    Variables = [.. others, new() { Name = "image", Type = type, DimensionIds = [0, 1, 2], Attributes = attributes, Data = NetCdfNumbers.ToBytes(type, stored) }],
  };

  private static readonly double[] _twelve = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 100];

  [Test]
  public void WholeNumbers_StandForTheRangeOfTheirSlice() {
    // Given a valid range of 0 to 100 that means 0 to 10 in the first slice and -1 to 1 in the second.
    var file = new MincFile(_Classic(NetCdfType.Short, _twelve, [NetCdfAttribute.Of("valid_range", NetCdfType.Double, 0, 100)], _Limit("image-min", 0, -1), _Limit("image-max", 10, 1)));

    // Then every slice has its own scale, and all pictures are on the one from the lowest to the highest value.
    Assert.That(file.Images[0].ReadValues(), Is.EqualTo(new[] { 0, 0.1, 0.2, 0.3, 0.4, 0.5, -0.88, -0.86, -0.84, -0.82, -0.8, 1 }).Within(1e-12));
    Assert.That(MincFile.ImageCount(file), Is.EqualTo(2));
    var second = MincFile.ToRawImage(file, 1);
    Assert.That((second.Width, second.Height, second.Format), Is.EqualTo((3, 2, PixelFormat.Gray16)));
    Assert.That(_Words(second)[0], Is.EqualTo(0));
    Assert.That(_Words(second)[^1], Is.EqualTo(65535));
    Assert.That(_Words(MincFile.ToRawImage(file, 0))[0], Is.EqualTo((ushort)Math.Round(0.88 / 1.88 * 65535)));
    Assert.That(_Numbers(_Text(second, "RealRange")!), Is.EqualTo(new[] { -0.88, 1 }).Within(1e-12));
  }

  [Test]
  public void WholeNumbers_WithoutRanges_AreSpreadOverTheirTypeFromNoughtToOne() {
    // libminc takes bytes for unsigned and everything else for signed.
    Assert.That(new MincFile(_Classic(NetCdfType.Byte, [.. Enumerable.Repeat(255.0, 12)], [])).Images[0].ReadValues(), Is.All.EqualTo(1));
    var shorts = new MincFile(_Classic(NetCdfType.Short, [-32768, 32767, .. new double[10]], [])).Images[0];
    Assert.That(shorts.DataType, Is.EqualTo(MincDataType.Int16));
    Assert.That(shorts.ReadValues()[..2], Is.EqualTo(new[] { 0.0, 1 }).Within(1e-12));
  }

  [Test]
  public void VoxelsOutsideTheValidRange_AreTransparent() {
    var file = new MincFile(_Classic(NetCdfType.Short, _twelve, [NetCdfAttribute.Of("valid_range", NetCdfType.Double, 1, 10)], _Limit("image-min", 1), _Limit("image-max", 10)));
    Assert.That(file.Images[0].ReadValues(), Is.EqualTo(new[] { double.NaN, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, double.NaN }));

    // Numbers that stand for themselves are shown as they are.
    var first = MincFile.ToRawImage(file, 0);
    Assert.That(first.Format, Is.EqualTo(PixelFormat.GrayAlpha32));
    Assert.That(_Words(first), Is.EqualTo(new ushort[] { 0, 0, 1, 65535, 2, 65535, 3, 65535, 4, 65535, 5, 65535 }));
  }

  [Test]
  public void Fractions_AreWhatTheyAre_WhateverTheRangesSay() {
    var file = new MincFile(_Classic(NetCdfType.Float, _twelve, [NetCdfAttribute.Of("valid_range", NetCdfType.Double, 0, 50)], _Limit("image-min", 7), _Limit("image-max", 8)));
    Assert.That(file.Images[0].ReadValues(), Is.EqualTo((double[])[.. _twelve[..^1], double.NaN]));
  }

  [Test]
  public void BytesOverAllOfTheirRange_AreShownAsStored() {
    var file = new MincFile(_Classic(NetCdfType.Byte, _twelve, [NetCdfAttribute.Of("signtype", "unsigned")], _Limit("image-min", -3), _Limit("image-max", 5)));
    var second = MincFile.ToRawImage(file, 1);
    Assert.That(second.Format, Is.EqualTo(PixelFormat.Gray8));
    Assert.That(second.PixelData, Is.EqualTo(new byte[] { 6, 7, 8, 9, 10, 100 }));
    Assert.That(_Numbers(_Text(second, "RealRange")!), Is.EqualTo(new[] { -3.0, 5 }));
  }

  [Test]
  public void Vectors_OfThree_AreColours_AndOthersArePictures() {
    var colours = _Read("v2-vector.mnc");
    Assert.That(MincFile.ImageCount(colours), Is.EqualTo(3));
    var last = MincFile.ToRawImage(colours, 2);
    Assert.That((last.Width, last.Height, last.Format), Is.EqualTo((7, 5, PixelFormat.Rgb24)));
    Assert.That(last.PixelData, Is.EqualTo(colours.Images[0].Voxels[^(7 * 5 * 3)..]));

    // Given two parts instead, wherever their dimension is, then each part of each slice is a picture.
    foreach (var (names, order) in new[] { (new[] { "zspace", "yspace", "xspace", "vector_dimension" }, new byte[] { 0, 2, 4, 6 }), (["vector_dimension", "zspace", "yspace", "xspace"], [0, 1, 2, 3]) }) {
      var pairs = new MincFile(new NetCdfFile {
        Dimensions = [.. names.Select(static n => new NetCdfDimension(n, n == "zspace" ? 3 : 2))],
        Variables = [new() { Name = "image", Type = NetCdfType.Byte, DimensionIds = [0, 1, 2, 3], Data = [.. Enumerable.Range(0, 24).Select(static i => (byte)i)] }],
      });
      Assert.That(MincFile.ImageCount(pairs), Is.EqualTo(6));
      Assert.That(MincFile.ToRawImage(pairs, 0).PixelData, Is.EqualTo(order), names[0]);
    }
  }

  [Test]
  public void Labels_HaveNames() {
    var image = _Read("libminc-label.mnc").Images[0];
    Assert.That(image.Labels, Is.Not.Empty);
    Assert.That(image.Labels.Select(static l => l.Value), Is.Unique);
    Assert.That(image.ReadValues().Distinct(), Is.SubsetOf(image.Labels.Select(static l => (double)l.Value).Append(0)));
    Assert.That(_Again(_Read("libminc-label.mnc")).Images[0].Labels, Is.EqualTo(image.Labels));
  }

  [Test]
  public void SmallerImages_AreFurtherPicturesInTheSameSpace() {
    var file = _Read("libminc-levels.mnc");
    Assert.That(file.Images.Select(static i => i.Name), Is.EqualTo(new[] { "image", "image/1", "image/2" }));
    Assert.That(MincFile.ImageCount(file), Is.EqualTo(11 + 5 + 2));
    var smallest = MincFile.ToRawImage(file, 17);
    Assert.That((smallest.Width, smallest.Height), Is.EqualTo((2, 3)));

    // The first voxel of the third image lies in the middle of four.
    Assert.That(file.Images[2].Dimensions[0], Has.Property("Step").EqualTo(4 * file.Images[0].Dimensions[0].Step));
    Assert.That(file.Images[2].Dimensions[0].Start, Is.EqualTo(file.Images[0].Dimensions[0].Start + 1.5 * file.Images[0].Dimensions[0].Step));
  }

  [Test]
  public void IrregularDimensions_HaveAPlaceForEachVoxel([Values("v1-irregular.mnc", "v2-irregular.mnc")] string name) {
    var time = _Read(name).Images[0].Dimensions[0];
    Assert.That((time.Name, time.Length), Is.EqualTo(("time", 3)));
    Assert.That(time.Positions, Is.EqualTo(new[] { 0, 1.5, 7 }));
  }

  // ------------------------------------------------------------------------------------------
  // Pictures
  // ------------------------------------------------------------------------------------------

  private static IEnumerable<TestCaseData> _Pictures() {
    foreach (var extension in new[] { ".mnc", ".mnc2", ".mnc.gz" })
      foreach (var (format, size) in new[] { (PixelFormat.Gray8, 1), (PixelFormat.Gray16, 2), (PixelFormat.Rgb24, 3), (PixelFormat.Rgb48, 6) })
        foreach (var (width, height) in new[] { (1, 1), (1, 7), (5, 1), (17, 3), (130, 129) })
          yield return new TestCaseData(format, size, width, height, extension).SetArgDisplayNames($"{format}", $"{width}x{height}", extension);
  }

  [TestCaseSource(nameof(_Pictures))]
  public void Pictures_ComeBackAsTheyWere(PixelFormat format, int size, int width, int height, string extension) {
    var picture = MincWrittenFiles.Picture(width, height, format, size, static i => (byte)(i * 37 ^ i >> 3));
    var file = _Again(MincWrittenFiles.From(picture, extension));
    var again = MincFile.ToRawImage(file);
    Assert.That((file.Version, file.IsCompressed), Is.EqualTo((extension == ".mnc2" ? 2 : 1, extension == ".mnc.gz")));
    Assert.That((again.Width, again.Height, again.Format), Is.EqualTo((width, height, format)));
    Assert.That(again.PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  public void TransparentPixels_AreVoxelsOutsideTheValidRange([Values(".mnc", ".mnc2")] string extension) {
    var picture = MincWrittenFiles.Picture(3, 1, PixelFormat.GrayAlpha16, 2, static i => new byte[] { 10, 255, 20, 0, 0, 255 }[i]);
    var file = _Again(MincWrittenFiles.From(picture, extension));
    Assert.That(file.Images[0].ReadValues(), Is.EqualTo(new[] { 10, double.NaN, 0 }));
    Assert.That(MincFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[] { 10, 255, 0, 0, 0, 255 }));
  }

  /// <summary>Every slice made a picture and written again is in the same place with the same real values.</summary>
  [Test]
  public void Slices_KeepVersionPlaceAndValues_ThroughPictures(
    [Values("minc1_1_scale.mnc", "v1-oblique.mnc", "v2-oblique-chunked.mnc", "v2-coronal.mnc", "v1-irregular.mnc", "small.mnc", "v1-sagittal.mnc")] string name) {
    var file = _Read(name);
    var image = file.Images[0];
    var number = MincFile.ImageCount(file) - 1;
    var slice = _Again(MincFile.FromRawImage(MincFile.ToRawImage(file, number)));
    var again = slice.Images[0];
    Assert.That(slice.Version, Is.EqualTo(file.Version));
    Assert.That(again.Dimensions.Select(static d => d.Name), Is.EqualTo(image.Dimensions.Select(static d => d.Name).Where(static n => n != "time")));
    var values = image.ReadValues();
    var (lowest, highest) = (values.Where(double.IsFinite).Min(), values.Where(double.IsFinite).Max());
    Assert.That(again.ReadValues(), Is.EqualTo(values[^again.Count..]).Within((highest - lowest) / 65535 * 0.51));

    // Its only slice is the last of the volume.
    foreach (var (before, after) in image.Dimensions.Where(static d => d.Name != "time").Zip(again.Dimensions, static (b, a) => (b, a))) {
      Assert.That((after.Step, after.DirectionCosines.ToArray()), Is.EqualTo((before.Step, before.DirectionCosines.ToArray())), before.Name);
      Assert.That(after.Start, Is.EqualTo(after == again.Dimensions[0] ? before.PositionOf(before.Length - 1) : before.Start), before.Name);
    }
  }

  [Test]
  public void TextEntries_ThatSayNothingUsable_AreIgnored() {
    var picture = MincWrittenFiles.Picture(2, 2, PixelFormat.Gray8, 1, static i => (byte)i,
      ("MINC.RealRange", "1 to 2"), ("MINC.Dimensions", "xspace,xspace,xspace"), ("MINC.xspace", "1 NaN 1 0 0"), ("MINC.yspace", "1"), ("MINC.Version", "7"));
    var file = _Again(MincFile.FromRawImage(picture));
    Assert.That(file.Version, Is.EqualTo(1));
    Assert.That(file.Images[0].Dimensions.Select(static d => (d.Name, d.Start, d.Step)), Is.EqualTo(new[] { ("zspace", 0.0, 1.0), ("yspace", 0, 1), ("xspace", 0, 1) }));
    Assert.That(file.Images[0].ReadValues(), Is.EqualTo(new[] { 0.0, 1, 2, 3 }));
  }

  [Test]
  public void EverythingElseInAFile_IsWrittenAgain() {
    var first = _Read("minc1_1_scale.mnc");
    var again = _Again(first);
    Assert.That(first.History, Is.Not.Null.And.Not.Empty);
    Assert.That(again.History, Is.EqualTo(first.History));
    Assert.That(again.NetCdf!.Variables.Select(static v => v.Name), Is.EqualTo(first.NetCdf!.Variables.Select(static v => v.Name)));
    foreach (var (a, b) in again.NetCdf.Variables.Zip(first.NetCdf.Variables, static (a, b) => (a, b)))
      Assert.That(a.Attributes.Select(static t => (t.Name, t.Type, Convert.ToHexString(t.Data))), Is.EqualTo(b.Attributes.Select(static t => (t.Name, t.Type, Convert.ToHexString(t.Data)))), a.Name);

    var second = _Read("small.mnc");
    Assert.That(_Again(second).History, Is.EqualTo(second.History).And.Not.Null);
    Assert.That(((Hdf5Group)_Again(second).Hdf5!.Find("/minc-2.0/info")!).Links.Select(static l => l.Name), Is.EqualTo(((Hdf5Group)second.Hdf5!.Find("/minc-2.0/info")!).Links.Select(static l => l.Name)));
  }

  [Test]
  public void Gzip_IsUnpackedAndKept() {
    using var packed = new MemoryStream();
    using (var gzip = new GZipStream(packed, CompressionLevel.Fastest, true))
      gzip.Write(Bytes("tiny.mnc"));

    var file = MincReader.FromBytes(packed.ToArray());
    Assert.That(file.IsCompressed, Is.True);
    Assert.That(file.Images[0].ReadValues(), Is.EqualTo(_Read("tiny.mnc").Images[0].ReadValues()));
    Assert.That(MincFile.MatchesSignature(packed.ToArray()), Is.True);
    Assert.That(MincFile.ReadImageInfo(packed.ToArray())!.Value.Compression, Is.EqualTo("GZip"));
    Assert.That(MincWriter.ToBytes(file)[..2], Is.EqualTo(new byte[] { 0x1F, 0x8B }));
    Assert.That(() => MincReader.FromBytes(packed.ToArray()[..200]), Throws.InstanceOf<InvalidDataException>());
  }

  // ------------------------------------------------------------------------------------------
  // Header, and files that are broken or something else
  // ------------------------------------------------------------------------------------------

  private static IEnumerable<string> _Names() => _Expected().Where(static e => e.Image == "image").Select(static e => e.Name);

  [TestCaseSource(nameof(_Names))]
  public void ReadImageInfo_IsWhatTheFirstPictureHas(string name) {
    var data = MincWrittenFiles.All.TryGetValue(name, out var make) ? MincWriter.ToBytes(make()) : Bytes(name);
    var info = MincFile.ReadImageInfo(data)!.Value;
    var file = MincReader.FromBytes(data);
    var pictures = Enumerable.Range(0, MincFile.ImageCount(file)).Select(i => MincFile.ToRawImage(file, i)).ToArray();
    Assert.That((info.Width, info.Height), Is.EqualTo((pictures[0].Width, pictures[0].Height)));

    // A slice with voxels outside the valid range has transparency besides.
    var bits = pictures[0].Format switch {
      PixelFormat.Gray8 or PixelFormat.GrayAlpha16 => 8,
      PixelFormat.Gray16 or PixelFormat.GrayAlpha32 => 16,
      PixelFormat.Rgb24 or PixelFormat.Rgba32 => 24,
      _ => 48,
    };
    Assert.That(info.BitsPerPixel, Is.EqualTo(bits));
    Assert.That(MincFile.MatchesSignature(data), Is.True);
  }

  [Test]
  public void OtherFilesOfTheSameContainers_AreNoVolumes() {
    var classic = NetCdfWriter.ToBytes(new NetCdfFile {
      Dimensions = [new("lat", 2), new("lon", 3)], Variables = [new() { Name = "image", Type = NetCdfType.Byte, DimensionIds = [0, 1], Data = new byte[6] }],
    });
    var hdf5 = Hdf5Writer.ToBytes(new Hdf5File { Root = new() { Links = [new("minc-2.0", new Hdf5Group())] } });
    foreach (var data in new[] { classic, hdf5, [], [0x1F, 0x8B, 8], "CDF"u8.ToArray(), new byte[64] }) {
      Assert.That(MincFile.MatchesSignature(data), Is.Null);
      Assert.That(MincFile.ReadImageInfo(data), Is.Null);
      Assert.That(() => MincReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>());
    }
  }

  [Test]
  public void BrokenVolumes_AreRefused() {
    // Ranges that fit no slice, or are for something else.
    Assert.That(() => new MincFile(_Classic(NetCdfType.Byte, _twelve, [], new NetCdfVariable { Name = "image-min", Type = NetCdfType.Double, DimensionIds = [0], Data = new byte[8] })), Throws.InstanceOf<InvalidDataException>());
    Assert.That(() => new MincFile(_Classic(NetCdfType.Char, _twelve, [])), Throws.InstanceOf<NotSupportedException>());
    Assert.That(() => MincFile.ToRawImage(new(_Classic(NetCdfType.Byte, _twelve[..5], []))), Throws.InstanceOf<InvalidDataException>());

    var lengths = _Classic(NetCdfType.Byte, [], []);
    var empty = new MincFile(new NetCdfFile { Dimensions = [new("zspace", 0), .. lengths.Dimensions.Skip(1)], Variables = lengths.Variables });
    Assert.That(MincFile.ImageCount(empty), Is.EqualTo(0));
    Assert.That(() => MincFile.ToRawImage(empty), Throws.InstanceOf<InvalidDataException>());

    Assert.That(() => MincFile.ToRawImage(_Read("tiny.mnc"), 10), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(() => MincFile.ToRawImage(_Read("tiny.mnc"), -1), Throws.InstanceOf<ArgumentOutOfRangeException>());
  }

  /// <summary>Whatever is cut off or changed, a file is read or refused, and nothing else is thrown.</summary>
  [Test]
  public void CutAndChangedFiles_AreReadOrRefused([Values("tiny.mnc", "v1-vector.mnc", "v2-oblique-chunked.mnc", "libminc-levels.mnc")] string name) {
    var data = Bytes(name);
    var refused = 0;
    void Try(byte[] broken) {
      try {
        MincFile.MatchesSignature(broken);
        MincFile.ReadImageInfo(broken);
        MincFile.ToRawImage(MincReader.FromBytes(broken));
      } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
        ++refused;
      }
    }

    for (var length = 0; length < data.Length; length += 1 + data.Length / 100)
      Try(data[..length]);

    Assert.That(refused, Is.GreaterThan(50));
    var random = new Random(708);
    for (var i = 0; i < 200; ++i) {
      var broken = (byte[])data.Clone();
      for (var j = 0; j < 4; ++j)
        broken[random.Next(Math.Min(broken.Length, 8192))] = (byte)random.Next(256);

      Try(broken);
    }
  }
}
