using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using FileFormat.ScientificVolume;
using Hawkynt.FileFormats.Images;

namespace FileFormat.VtkImage.Tests;

[TestFixture]
public sealed class VtkImageTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "VtkImageFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static VtkImageFile _Read(string name) => VtkImageReader.FromFile(new(_Fixture(name)));

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray(),
  };

  // ------------------------------------------------------------------------------------------
  // Against VTK
  // ------------------------------------------------------------------------------------------

  /// <summary>One line of what VTK 9.7 reads.</summary>
  public sealed record Expected(string Name, int[] Size, double[] Spacing, double[] Origin, string Arrays) {

    public override string ToString() => this.Name;
  }

  private static double[] _Numbers(string text) => text.Split(' ').Select(static v => double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();

  private static IEnumerable<Expected> _Expected(string path) => File.ReadLines(path).Select(static line => {
    var e = line.Split('\t');
    return new Expected(e[0], e[1].Split(' ').Select(int.Parse).ToArray(), _Numbers(e[2]), _Numbers(e[3]), e[4]);
  });

  private static IEnumerable<Expected> _Expected() => _Expected(_Fixture("expected.tsv"));

  /// <summary>What VTK calls a type, as the type it stands for.</summary>
  private static VolumeSampleType _TypeOf(string vtkName) => vtkName switch {
    "bit" => VolumeSampleType.Bit,
    "char" or "signed char" => VolumeSampleType.Int8,
    "unsigned char" => VolumeSampleType.UInt8,
    "short" => VolumeSampleType.Int16,
    "unsigned short" => VolumeSampleType.UInt16,
    "int" => VolumeSampleType.Int32,
    "unsigned int" => VolumeSampleType.UInt32,
    "long" or "long long" or "idtype" => VolumeSampleType.Int64,
    "unsigned long" or "unsigned long long" => VolumeSampleType.UInt64,
    "float" => VolumeSampleType.Float32,
    "double" => VolumeSampleType.Float64,
    _ => throw new ArgumentException(vtkName),
  };

  /// <summary>An array's numbers, tuple after tuple, as little-endian doubles.</summary>
  private static string _Digest(VtkDataArray array, long tuples) {
    var bytes = new byte[tuples * array.Components * 8];
    for (long i = 0; i < tuples * array.Components; ++i)
      BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan((int)(i * 8)), array[i / array.Components, (int)(i % array.Components)]);
    return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
  }

  private static void _Compare(VtkImageFile file, Expected expected) {
    Assert.That(new[] { file.Width, file.Height, file.Depth }, Is.EqualTo(expected.Size), expected.Name);
    Assert.That(file.Spacing, Is.EqualTo(expected.Spacing), expected.Name);
    Assert.That(file.Origin, Is.EqualTo(expected.Origin), expected.Name);

    var wanted = expected.Arrays.Split(';').Select(static a => a.Split(':')).OrderBy(static a => a[0], StringComparer.Ordinal).ToArray();
    var arrays = file.PointArrays.OrderBy(static a => a.Name, StringComparer.Ordinal).ToArray();
    Assert.That(arrays.Select(static a => a.Name), Is.EqualTo(wanted.Select(static a => a[0])), expected.Name);
    for (var i = 0; i < arrays.Length; ++i) {
      Assert.That(arrays[i].Type, Is.EqualTo(_TypeOf(wanted[i][1])), $"{expected.Name} {arrays[i].Name}");
      Assert.That(arrays[i].Components, Is.EqualTo(int.Parse(wanted[i][2])), $"{expected.Name} {arrays[i].Name}");
      Assert.That(_Digest(arrays[i], file.PointCount), Is.EqualTo(wanted[i][3]), $"{expected.Name} {arrays[i].Name}");
    }
  }

  private static byte[] _Words<T>(IEnumerable<T> values, int size, Action<byte[], int, T> write) {
    var list = values.ToList();
    var bytes = new byte[list.Count * size];
    for (var i = 0; i < list.Count; ++i)
      write(bytes, i * size, list[i]);
    return bytes;
  }

  /// <summary>Images this package writes; VTK has read each.</summary>
  private static readonly Dictionary<string, Func<VtkImageFile>> _written = new() {
    ["written-gray8.vti"] = static () => VtkImageFile.FromRawImage(_Picture(13, 9, PixelFormat.Gray8, 1, static i => (byte)(i * 7))),
    ["written-gray16.vtk"] = static () => _FromPicture(_Picture(5, 3, PixelFormat.Gray16, 2, static i => (byte)(i * 11)), ".vtk"),
    ["written-rgb.vtk"] = static () => _FromPicture(_Picture(4, 3, PixelFormat.Rgb24, 3, static i => (byte)(i * 19)), ".vtk"),
    ["written-rgba.vti"] = static () => _FromPicture(_Picture(3, 5, PixelFormat.Rgba32, 4, static i => (byte)(i * 23)), ".vti"),
    ["written-floats-ascii.vtk"] = static () => new() {
      Width = 3, Height = 2, Depth = 2, Spacing = [0.25, 0.5, 4], Origin = [1, -2, 3.5], Encoding = VtkEncoding.LegacyAscii, Title = "floats",
      PointArrays = [new("heat", VolumeSampleType.Float32, 1, _Words(Enumerable.Range(0, 12).Select(static i => i * 1.25f - 3), 4, static (b, at, v) => BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(at), v)))],
    },
    ["written-many-zlib.vti"] = static () => new() {
      Width = 4, Height = 3, Depth = 2, Spacing = [2, 2, 2], Encoding = VtkEncoding.XmlBinary, Compressor = VtkCompressor.ZLib,
      ExtentStart = [10, -3, 5], Direction = [0, 1, 0, -1, 0, 0, 0, 0, 1],
      PointArrays = [
        new("words", VolumeSampleType.UInt16, 1, _Words(Enumerable.Range(0, 24).Select(static i => (ushort)(i * 2741)), 2, static (b, at, v) => BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(at), v))),
        new("flow", VolumeSampleType.Float64, 3, _Words(Enumerable.Range(0, 72).Select(static i => i / 8.0 - 3), 8, static (b, at, v) => BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(at), v))),
        new("labels", VolumeSampleType.Int32, 1, _Words(Enumerable.Range(0, 24).Select(static i => i * 123457 - 1000000), 4, static (b, at, v) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(at), v))),
      ],
      CellArrays = [new("cells", VolumeSampleType.Int8, 1, [1, 2, 3, 4, 5, 6])],
      ActiveScalars = "labels",
    },
    ["written-many-base64.vti"] = static () => new() {
      Width = 2, Height = 2, Depth = 3, Encoding = VtkEncoding.XmlAppendedBase64,
      PointArrays = [
        new("big", VolumeSampleType.UInt64, 1, _Words(Enumerable.Range(0, 12).Select(static i => (ulong)i * 99999999UL), 8, static (b, at, v) => BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(at), v))),
        new("signed", VolumeSampleType.Int64, 2, _Words(Enumerable.Range(0, 24).Select(static i => i * -7654321L), 8, static (b, at, v) => BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(at), v))),
      ],
    },
    ["written-ascii.vti"] = static () => new() {
      Width = 3, Height = 1, Depth = 1, Encoding = VtkEncoding.XmlAscii,
      PointArrays = [new("odd name & more", VolumeSampleType.Int16, 1, _Words(new short[] { -32768, 0, 32767 }, 2, static (b, at, v) => BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(at), v)))],
    },
    ["written-bits.vtk"] = static () => new() {
      Width = 11, Height = 3, Encoding = VtkEncoding.LegacyBinary,
      PointArrays = [new("mask with blanks", VolumeSampleType.Bit, 1, [0b1001_0010, 0b0100_1001, 0b0010_0100, 0b1001_0010, 0b0000_0000])],
    },
  };

  private static VtkImageFile _FromPicture(RawImage picture, string extension) => _FromPicture<VtkImageFile>(picture, extension);

  private static T _FromPicture<T>(RawImage picture, string extension) where T : IImageFromRawImage<T> => T.FromRawImage(picture, extension);

  private static IEnumerable<TestCaseData> Images() => _Expected().Where(static e => !_written.ContainsKey(e.Name)).Select(static e => new TestCaseData(e).SetName($"{{m}}({e.Name})"));

  private static IEnumerable<TestCaseData> WrittenImages() => _written.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  [TestCaseSource(nameof(Images))]
  [Category("Unit")]
  public void EveryArray_AgreesWithVtk(Expected expected) {
    var file = _Read(expected.Name);
    _Compare(file, expected);

    // Written again, as legacy and as XML, it still holds the same numbers.
    foreach (var encoding in new[] { file.Encoding, VtkEncoding.LegacyBinary, VtkEncoding.XmlAppendedRaw }) {
      var fit = encoding is VtkEncoding.LegacyBinary or VtkEncoding.LegacyAscii || file.PointArrays.All(static a => a.Type != VolumeSampleType.Bit);
      if (!fit)
        continue;

      var compressor = encoding is VtkEncoding.LegacyBinary or VtkEncoding.LegacyAscii || file.Compressor is not (VtkCompressor.None or VtkCompressor.ZLib) ? VtkCompressor.None : file.Compressor;
      _Compare(VtkImageReader.FromBytes(VtkImageWriter.ToBytes(_With(file, encoding, compressor))), expected);
    }
  }

  private static VtkImageFile _With(VtkImageFile file, VtkEncoding encoding, VtkCompressor compressor) => new() {
    Width = file.Width, Height = file.Height, Depth = file.Depth, ExtentStart = file.ExtentStart, Spacing = file.Spacing, Origin = file.Origin,
    Direction = file.Direction, Title = file.Title, PointArrays = file.PointArrays, CellArrays = file.CellArrays, ActiveScalars = file.ActiveScalars,
    Encoding = encoding, Compressor = compressor,
  };

  [TestCaseSource(nameof(WrittenImages))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatVtkRead(string name) {
    var file = _written[name]();
    var bytes = VtkImageWriter.ToBytes(file);
    if (Environment.GetEnvironmentVariable("UPDATE_VTK_IMAGES") is { Length: > 0 } folder) {
      File.WriteAllBytes(Path.Combine(folder, name), bytes);
      Assert.Ignore($"Wrote {name} for capture_oracle.py.");
    }

    _Compare(VtkImageReader.FromBytes(bytes), _Expected().Single(e => e.Name == name));
  }

  /// <summary>
  /// Real images from PyVista's vtk-data collection (https://github.com/pyvista/vtk-data, Apache-2.0), too large to
  /// commit: point <c>VTK_CORPUS</c> at a folder of them with the <c>expected.tsv</c> capture_oracle.py wrote for it.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void RealImages_AgreeWithVtk() {
    if (Environment.GetEnvironmentVariable("VTK_CORPUS") is not { Length: > 0 } corpus || !File.Exists(Path.Combine(corpus, "expected.tsv"))) {
      Assert.Ignore("VTK_CORPUS does not point at a folder of VTK images with their expected.tsv.");
      return;
    }

    var all = _Expected(Path.Combine(corpus, "expected.tsv")).ToList();
    foreach (var expected in all)
      _Compare(VtkImageReader.FromFile(new(Path.Combine(corpus, expected.Name))), expected);
  }

  // ------------------------------------------------------------------------------------------
  // What the files say
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void EveryEncoding_HoldsTheSameNumbers() {
    var reference = _Read("short-binary.vtk").PointArrays[0];
    foreach (var name in new[] { "short-appended-raw.vti", "short-appended-base64.vti", "short-binary-zlib.vti", "short-binary-zlib-uint64.vti", "short-appended-lz4-bigendian.vti", "short-binary-lzma.vti", "short-ascii.vti", "legacy-v1.vtk" }) {
      var file = _Read(name);
      Assert.That(file.PointArrays.Single().Data, Is.EqualTo(reference.Data), name);
    }

    Assert.That(_Read("short-binary-lzma.vti").Compressor, Is.EqualTo(VtkCompressor.Lzma));
    Assert.That(_Read("short-appended-lz4-bigendian.vti").Compressor, Is.EqualTo(VtkCompressor.Lz4));
    Assert.That(_Read("short-appended-base64.vti").Encoding, Is.EqualTo(VtkEncoding.XmlAppendedBase64));
    Assert.That(reference[0], Is.EqualTo(-15000));
    Assert.That(reference[104], Is.EqualTo(unchecked((short)(104 * 977 - 15000))));
  }

  [Test]
  [Category("Unit")]
  public void TheLegacyHeader_IsRead() {
    var file = _Read("short-binary.vtk");
    Assert.That((file.Title, file.Version, file.Encoding), Is.EqualTo(("made for PNGCrushCS", "5.1", VtkEncoding.LegacyBinary)));
    Assert.That(file.Spacing, Is.EqualTo(new[] { 0.5, 0.75, 2 }));
    Assert.That(file.Origin, Is.EqualTo(new[] { -10, 20.5, 3.25 }));
    Assert.That((file.PointArrays[0].Name, file.PointArrays[0].Kind, file.PointArrays[0].LookupTable), Is.EqualTo(("density", VtkArrayKind.Scalars, "default")));
    Assert.That(_Read("float-binary.vti").Direction, Is.Null.Or.EqualTo(new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 }));
  }

  [Test]
  [Category("Unit")]
  public void ExtentAndLookupTable_AndNamesWithEscapes_AreRead() {
    var text = "# vtk DataFile Version 3.0\nhand made\nASCII\nDATASET STRUCTURED_POINTS\nEXTENT 2 3 -1 -1 0 0\nASPECT_RATIO 1 1 1\nORIGIN 0 0 0\n"
               + "POINT_DATA 2\nSCALARS my%20values float 1\nLOOKUP_TABLE ramp\n0.5 nan\nLOOKUP_TABLE ramp 2\n0 0 0 1 1 1 1 1\n";
    var file = VtkImageReader.FromBytes(Encoding.ASCII.GetBytes(text));
    Assert.That((file.Width, file.Height, file.Depth), Is.EqualTo((2, 1, 1)));
    Assert.That(file.ExtentStart, Is.EqualTo(new[] { 2, -1, 0 }));
    Assert.That(file.PointArrays[0].Name, Is.EqualTo("my values"));
    Assert.That(file.PointArrays[0].LookupTable, Is.EqualTo("ramp"));
    Assert.That(file[0, 0, 0], Is.EqualTo(0.5));
    Assert.That(double.IsNaN(file[1, 0, 0]));
    Assert.That(file.LookupTables.Single().Colors, Is.EqualTo(new double[] { 0, 0, 0, 1, 1, 1, 1, 1 }));

    // Written again, the extent stays and the name is escaped again.
    var again = Encoding.ASCII.GetString(VtkImageWriter.ToBytes(_With(file, VtkEncoding.LegacyAscii, VtkCompressor.None)));
    Assert.That(again, Does.Contain("EXTENT 2 3 -1 -1 0 0").And.Contain("SCALARS my%20values float 1\nLOOKUP_TABLE ramp"));
  }

  [Test]
  [Category("Unit")]
  public void ManyArrays_AreAllKept_AndTheScalarsShown() {
    var file = _Read("many-binary.vtk");
    Assert.That(file.PointArrays.Select(static a => a.Name), Is.EqualTo(new[] { "words", "flow", "labels", "classes", "big" }));
    Assert.That(file.PointArrays.Select(static a => a.Kind), Is.EqualTo(new[] { VtkArrayKind.Scalars, VtkArrayKind.Field, VtkArrayKind.Field, VtkArrayKind.Field, VtkArrayKind.Field }));
    Assert.That(file.ActiveArray!.Name, Is.EqualTo("words"));
    Assert.That(file.PointArrays[1][5, 2], Is.EqualTo(17 / 8.0 - 3));
    Assert.That(file.PointArrays[4][23], Is.EqualTo(23 * 99999999.0));

    var xml = _Read("many-appended-base64.vti");
    Assert.That(xml.ActiveArray!.Name, Is.EqualTo("words"));
    Assert.That(VtkImageFile.ImageCount(xml), Is.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void AsciiColours_AreFractions_ReadAsBytes() {
    var binary = _Read("rgb-binary.vtk").PointArrays[0];
    var ascii = _Read("rgb-ascii.vtk").PointArrays[0];
    Assert.That((ascii.Kind, ascii.Type, ascii.Components), Is.EqualTo((VtkArrayKind.ColorScalars, VolumeSampleType.UInt8, 3)));
    Assert.That(ascii.Data, Is.EqualTo(binary.Data));
  }

  [Test]
  [Category("Unit")]
  public void Bits_AreMostSignificantFirst_AndShownBlackAndWhite() {
    var file = _Read("bit-binary.vtk");
    Assert.That(Enumerable.Range(0, 33).Select(i => file[i % 11, i / 11, 0]), Is.EqualTo(Enumerable.Range(0, 33).Select(static i => i % 3 == 0 ? 1.0 : 0)));
    Assert.That(_Read("bit-ascii.vtk").PointArrays[0].Data, Is.EqualTo(file.PointArrays[0].Data));
    var picture = VtkImageFile.ToRawImage(file);
    Assert.That(picture.PixelData.Take(4), Is.EqualTo(new byte[] { 0xFF, 0xFF, 0, 0 }));
  }

  // ------------------------------------------------------------------------------------------
  // Pictures
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void EverySlice_IsAPicture_FirstRowAtYZero() {
    var file = _Read("short-binary.vtk");
    Assert.That(VtkImageFile.ImageCount(file), Is.EqualTo(3));
    var slice = VtkImageFile.ToRawImage(file, 2);
    Assert.That((slice.Width, slice.Height, slice.Format), Is.EqualTo((7, 5, PixelFormat.Gray16)));
    Assert.That(slice.Metadata!.TextEntries.Select(static e => e.Keyword), Does.Contain("VTK.Lowest"));

    // Sample (x, y) of the picture is point (x, y) of the slice; the lowest number of the volume is black, the highest white.
    var values = Enumerable.Range(0, 105).Select(i => file[i % 7, i / 7 % 5, i / 35]).ToArray();
    for (var i = 0; i < 35; ++i) {
      var expected = (int)Math.Round((values[70 + i] - values.Min()) / (values.Max() - values.Min()) * 65535);
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(slice.PixelData.AsSpan(i * 2)), Is.EqualTo(expected));
    }

    var rgba = _Read("rgba-binary.vtk");
    Assert.That(VtkImageFile.ToRawImage(rgba, 1).PixelData, Is.EqualTo(rgba.PointArrays[0].Data.Skip(24).ToArray()));
    Assert.That(VtkImageFile.ToRawImage(_Read("one.vtk")).Format, Is.EqualTo(PixelFormat.Gray8));
  }

  [Test]
  [Category("Unit")]
  public void ASlice_SurvivesBeingAPng() {
    foreach (var name in new[] { "short-binary.vtk", "float-binary.vti", "rgb-binary.vtk", "rgba-binary-zlib.vti", "one.vtk", "bit-binary.vtk" }) {
      var file = _Read(name);
      var picture = VtkImageFile.ToRawImage(file);
      var again = VtkImageFile.FromRawImage(FormatRegistry.Read(FormatRegistry.Write(picture, ImageFormat.Png)!)!);
      var first = file.ActiveArray!;
      var back = again.ActiveArray!;
      var count = file.Width * file.Height * first.Components;
      if (first.Type is VolumeSampleType.Int16 or VolumeSampleType.UInt8) {
        Assert.That(back.Type, Is.EqualTo(first.Type), name);
        Assert.That(Enumerable.Range(0, count).Select(i => back[i / first.Components, i % first.Components]),
          Is.EqualTo(Enumerable.Range(0, count).Select(i => first[i / first.Components, i % first.Components])), name);
      } else {
        // The numbers come back to within a step of the sixteen bits they were spread over.
        var all = Enumerable.Range(0, (int)file.PointCount).Select(i => first[i]).ToArray();
        var step = (all.Max() - all.Min()) / 65535;
        for (var i = 0; i < count; ++i)
          Assert.That(back[i], Is.EqualTo(first[i]).Within(step), name);
      }
    }
  }

  [TestCase(1, PixelFormat.Gray8, 1)]
  [TestCase(7, PixelFormat.Gray8, 1)]
  [TestCase(3, PixelFormat.Gray16, 2)]
  [TestCase(4, PixelFormat.Rgb24, 3)]
  [TestCase(2, PixelFormat.Rgba32, 4)]
  [TestCase(5, PixelFormat.GrayF32, 4)]
  [Category("Unit")]
  public void APicture_ComesBackAsItWent(int size, PixelFormat format, int bytes) {
    var picture = _Picture(size, size + 1, format, bytes, static i => (byte)(i * 37 + 1));
    foreach (var extension in new[] { ".vti", ".vtk" }) {
      var back = VtkImageReader.FromBytes(VtkImageWriter.ToBytes(_FromPicture(picture, extension)));
      if (format == PixelFormat.GrayF32)
        Assert.That(Enumerable.Range(0, size * (size + 1)).Select(i => (float)back[i % size, i / size, 0]),
          Is.EqualTo(Enumerable.Range(0, size * (size + 1)).Select(i => BinaryPrimitives.ReadSingleLittleEndian(picture.PixelData.AsSpan(i * 4)))), extension);
      else
        Assert.That(VtkImageFile.ToRawImage(back).PixelData, Is.EqualTo(picture.PixelData), extension);
    }
  }

  [Test]
  [Category("Unit")]
  public void APicture_ThroughTheRegistry_KeepsItsLayout() {
    var folder = Directory.CreateTempSubdirectory("vtk");
    try {
      var picture = _Picture(6, 4, PixelFormat.Rgb24, 3, static i => (byte)(i * 3));
      foreach (var name in new[] { "picture.vtk", "picture.vti" }) {
        var target = new FileInfo(Path.Combine(folder.FullName, name));
        FormatIO.WriteToFile<VtkImageFile>(picture, target);
        Assert.That(FormatRegistry.DetectFromFile(target), Is.EqualTo(ImageFormat.VtkImage), name);
        var file = VtkImageReader.FromFile(target);
        Assert.That(file.Encoding, Is.EqualTo(name.EndsWith(".vtk") ? VtkEncoding.LegacyBinary : VtkEncoding.XmlAppendedRaw));
        Assert.That(VtkImageFile.ToRawImage(file).PixelData, Is.EqualTo(picture.PixelData), name);
      }
    } finally {
      folder.Delete(true);
    }
  }

  // ------------------------------------------------------------------------------------------
  // Refusals and detection
  // ------------------------------------------------------------------------------------------

  private const string _LEGACY = "# vtk DataFile Version 3.0\nx\n";

  private static byte[] _Ascii(string text) => Encoding.ASCII.GetBytes(text);

  private static byte[] _Xml(string body, string attributes = "") => _Ascii(
    $"<?xml version=\"1.0\"?>\n<VTKFile type=\"ImageData\" version=\"1.0\" byte_order=\"LittleEndian\"{attributes}>\n{body}\n</VTKFile>\n");

  private static IEnumerable<TestCaseData> Broken() {
    static TestCaseData Case(string name, Func<byte[]> data) => new TestCaseData(data).SetName($"{{m}}({name})");
    const string image = "<ImageData WholeExtent=\"0 1 0 0 0 0\" Origin=\"0 0 0\" Spacing=\"1 1 1\"><Piece Extent=\"0 1 0 0 0 0\"><PointData>";

    yield return Case("empty", static () => []);
    yield return Case("no file type", static () => _Ascii(_LEGACY));
    yield return Case("another file type", static () => _Ascii(_LEGACY + "TEXT\nDATASET STRUCTURED_POINTS\n"));
    yield return Case("a mesh", static () => _Ascii(_LEGACY + "ASCII\nDATASET POLYDATA\nPOINTS 0 float\n"));
    yield return Case("no dimensions", static () => _Ascii(_LEGACY + "ASCII\nDATASET STRUCTURED_POINTS\nSPACING 1 1 1\n"));
    yield return Case("a dimension of 0", static () => _Ascii(_LEGACY + "ASCII\nDATASET STRUCTURED_POINTS\nDIMENSIONS 2 0 1\n"));
    yield return Case("an unknown keyword", static () => _Ascii(_LEGACY + "ASCII\nDATASET STRUCTURED_POINTS\nDIMENSIONS 1 1 1\nCOLOURS 3\n"));
    yield return Case("an unknown type", static () => _Ascii(_LEGACY + "ASCII\nDATASET STRUCTURED_POINTS\nDIMENSIONS 1 1 1\nPOINT_DATA 1\nSCALARS a quad\nLOOKUP_TABLE default\n1\n"));
    yield return Case("scalars before point data", static () => _Ascii(_LEGACY + "ASCII\nDATASET STRUCTURED_POINTS\nDIMENSIONS 1 1 1\nSCALARS a float\nLOOKUP_TABLE default\n1\n"));
    yield return Case("too few numbers", static () => _Ascii(_LEGACY + "ASCII\nDATASET STRUCTURED_POINTS\nDIMENSIONS 3 1 1\nPOINT_DATA 3\nSCALARS a float\nLOOKUP_TABLE default\n1 2\n"));
    yield return Case("too few tuples", static () => _Ascii(_LEGACY + "ASCII\nDATASET STRUCTURED_POINTS\nDIMENSIONS 3 1 1\nPOINT_DATA 2\nSCALARS a float\nLOOKUP_TABLE default\n1 2\n"));
    yield return Case("binary cut off", static () => _Bytes("short-binary.vtk")[..300]);
    yield return Case("vast binary", static () => _Ascii(_LEGACY + "BINARY\nDATASET STRUCTURED_POINTS\nDIMENSIONS 1 1 1\nPOINT_DATA 2000000000\nSCALARS a double\nLOOKUP_TABLE default\n\0\0\0\0"));
    yield return Case("no scalars lookup table", static () => _Ascii(_LEGACY + "ASCII\nDATASET STRUCTURED_POINTS\nDIMENSIONS 1 1 1\nPOINT_DATA 1\nSCALARS a float 1 1\n"));
    yield return Case("XML broken", static () => _Bytes("short-ascii.vti")[..400]);
    yield return Case("XML of polygons", static () => _Ascii("<VTKFile type=\"PolyData\" version=\"1.0\"><PolyData/></VTKFile>"));
    yield return Case("XML without ImageData", static () => _Xml(""));
    yield return Case("XML without WholeExtent", static () => _Xml("<ImageData/>"));
    yield return Case("XML piece outside", static () => _Xml("<ImageData WholeExtent=\"0 1 0 0 0 0\"><Piece Extent=\"0 2 0 0 0 0\"/></ImageData>"));
    yield return Case("XML unknown type", static () => _Xml(image + "<DataArray type=\"Int12\" Name=\"a\" format=\"ascii\">1 2</DataArray></PointData></Piece></ImageData>"));
    yield return Case("XML too few numbers", static () => _Xml(image + "<DataArray type=\"Int16\" Name=\"a\" format=\"ascii\">1</DataArray></PointData></Piece></ImageData>"));
    yield return Case("XML short count", static () => _Xml(image + "<DataArray type=\"Int16\" Name=\"a\" format=\"binary\">AgAAAAEA</DataArray></PointData></Piece></ImageData>"));
    yield return Case("XML bad base64", static () => _Xml(image + "<DataArray type=\"Int16\" Name=\"a\" format=\"binary\">!!!!!!!!!!!!</DataArray></PointData></Piece></ImageData>"));
    yield return Case("XML no appended data", static () => _Xml(image + "<DataArray type=\"Int16\" Name=\"a\" format=\"appended\" offset=\"0\"/></PointData></Piece></ImageData>"));
    yield return Case("XML offset beyond", static () => _Xml(image + "<DataArray type=\"Int16\" Name=\"a\" format=\"appended\" offset=\"99\"/></PointData></Piece></ImageData><AppendedData encoding=\"raw\">_\u0004\0\0\0\u0001\0\u0002\0</AppendedData>"));
    yield return Case("XML unknown compressor", static () => _Xml("<ImageData WholeExtent=\"0 0 0 0 0 0\"/>", " compressor=\"vtkZstdDataCompressor\""));
    yield return Case("XML broken zlib", static () => _Xml(image + "<DataArray type=\"Int16\" Name=\"a\" format=\"appended\" offset=\"0\"/></PointData></Piece></ImageData><AppendedData encoding=\"raw\">_\u0001\0\0\0\u0004\0\0\0\0\0\0\0\u0004\0\0\0abcd</AppendedData>", " compressor=\"vtkZLibDataCompressor\""));
    yield return Case("XML vast block count", static () => _Xml(image + "<DataArray type=\"Int16\" Name=\"a\" format=\"appended\" offset=\"0\"/></PointData></Piece></ImageData><AppendedData encoding=\"raw\">_\u00FF\u00FF\u00FF\u007F\u0004\0\0\0\0\0\0\0</AppendedData>", " compressor=\"vtkZLibDataCompressor\""));
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenFiles_AreRefused(Func<byte[]> data)
    => Assert.That(() => VtkImageReader.FromBytes(data()), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  [Test]
  [Category("Unit")]
  public void WhatCannotBeWritten_IsRefused() {
    static void Refuses(VtkImageFile file) => Assert.That(() => VtkImageWriter.ToBytes(file), Throws.ArgumentException);
    static VtkDataArray Bytes(int count, string name = "a") => new(name, VolumeSampleType.UInt8, 1, new byte[count]);

    Refuses(new() { Width = 0 });
    Refuses(new() { Width = 2, PointArrays = [Bytes(3)] });
    Refuses(new() { Width = 1, PointArrays = [Bytes(1), Bytes(1)] });
    Refuses(new() { Width = 1, PointArrays = [Bytes(1, "")] });
    Refuses(new() { Width = 1, PointArrays = [new("a", VolumeSampleType.ComplexFloat32, 1, new byte[8])] });
    Refuses(new() { Width = 8, PointArrays = [new("a", VolumeSampleType.Bit, 1, new byte[1])], Encoding = VtkEncoding.XmlAppendedRaw });
    Refuses(new() { Width = 1, Compressor = VtkCompressor.Lz4 });
    Refuses(new() { Width = 1, Compressor = VtkCompressor.ZLib, Encoding = VtkEncoding.LegacyBinary });
    Refuses(new() { Width = 1, Title = "two\nlines", Encoding = VtkEncoding.LegacyBinary });
    Refuses(new() { Width = 1, Spacing = [1, 1] });
    Refuses(new() { Width = 1, Direction = [1, 0, 0] });
  }

  [TestCase("short-binary.vtk", 16, "Grayscale", "None", 3)]
  [TestCase("rgb-appended-raw.vti", 24, "RGB", "None", 1)]
  [TestCase("rgba-binary-zlib.vti", 32, "RGBA", "ZLib", 2)]
  [TestCase("one.vtk", 8, "Grayscale", "None", 1)]
  [Category("Unit")]
  public void TheHeaderReader_AgreesWithTheDecode(string name, int bits, string mode, string compression, int frames) {
    var data = _Bytes(name);
    var image = VtkImageFile.ToRawImage(VtkImageReader.FromBytes(data));
    Assert.That(VtkImageFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(image.Width, image.Height, bits, mode, compression, frames)));
    Assert.That(image.PixelData.Length * 8, Is.EqualTo(image.Width * image.Height * bits));
    Assert.That(VtkImageFile.ReadImageInfo(data.AsSpan(0, 30)), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void TheSignature_TakesImages_AndLeavesMeshesAndOtherXml() {
    Assert.That(VtkImageFile.MatchesSignature(_Bytes("short-binary.vtk")), Is.True);
    Assert.That(VtkImageFile.MatchesSignature(_Bytes("float-binary.vti")), Is.True);
    Assert.That(VtkImageFile.MatchesSignature(_Ascii(_LEGACY + "ASCII\nDATASET POLYDATA\nPOINTS 0 float\n")), Is.False);
    Assert.That(VtkImageFile.MatchesSignature(_Ascii("<VTKFile type=\"PolyData\" version=\"1.0\">")), Is.False);
    Assert.That(VtkImageFile.MatchesSignature(_Ascii("<?xml version=\"1.0\"?><svg xmlns=\"http://www.w3.org/2000/svg\"/>")), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesUnderTheseNames_AreNotTaken() {
    var folder = Directory.CreateTempSubdirectory("vtk");
    try {
      var picture = _Picture(8, 8, PixelFormat.Rgb24, 3, static i => (byte)(i * 5));
      foreach (var extension in FormatRegistry.AllExtensions(ImageFormat.VtkImage))
        foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
          var file = new FileInfo(Path.Combine(folder.FullName, format + extension));
          File.WriteAllBytes(file.FullName, FormatRegistry.Write(picture, format)!);
          Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
          Assert.That(() => VtkImageReader.FromFile(file), Throws.TypeOf<InvalidDataException>());
        }
    } finally {
      folder.Delete(true);
    }
  }
}
