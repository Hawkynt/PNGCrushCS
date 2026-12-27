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

namespace FileFormat.MrTrix.Tests;

[TestFixture]
public sealed class MrTrixTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "MrTrixFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static MrTrixFile _Read(string name) => MrTrixReader.FromFile(new(_Fixture(name)));

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray(),
  };

  // ------------------------------------------------------------------------------------------
  // Against MRtrix3
  // ------------------------------------------------------------------------------------------

  /// <summary>One line of what MRtrix3 3.0.8 reads.</summary>
  public sealed record Expected(string Name, int[] Size, string DataType, int[] Strides, double[] Spacing, double Offset, double Scale, string Voxels, string Scheme) {

    public override string ToString() => this.Name;
  }

  private static double[] _Numbers(string text) => text.Split(' ').Select(static v => double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();

  private static IEnumerable<Expected> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static line => {
    var e = line.Split('\t');
    return new Expected(e[0], e[1].Split(' ').Select(int.Parse).ToArray(), e[2], e[3].Split(' ').Select(int.Parse).ToArray(), _Numbers(e[4]),
      double.Parse(e[5], CultureInfo.InvariantCulture), double.Parse(e[6], CultureInfo.InvariantCulture), e[7], e.Length > 8 ? e[8] : "");
  });

  /// <summary>Images this package writes; MRtrix3 has read each.</summary>
  private static readonly Dictionary<string, Func<MrTrixFile>> _written = new() {
    ["written-gray8.mif"] = static () => MrTrixFile.FromRawImage(_Picture(13, 9, PixelFormat.Gray8, 1, static i => (byte)(i * 7))),
    ["written-gray16.mif.gz"] = static () => _FromPicture(_Picture(5, 3, PixelFormat.Gray16, 2, static i => (byte)(i * 11)), ".mif.gz"),
    ["written-floats.mif"] = static () => MrTrixFile.FromRawImage(_Picture(6, 5, PixelFormat.GrayF32, 4, static i => (byte)(i % 4 == 3 ? 0x40 + i % 3 : i * 13))),
    ["written-detached.mih"] = static () => new() {
      Dimensions = [3, 4, 2], VoxelSizes = [0.5, 1, 2], Layout = [-2, 3, 1], DataType = new(VolumeSampleType.Int16, true),
      Data = Enumerable.Range(0, 24).SelectMany(static i => new[] { (byte)((i * 2741 - 30000) >> 8), (byte)(i * 2741 - 30000) }).ToArray(),
      Transform = new double[,] { { 1, 0, 0, -10 }, { 0, 1, 0, 5 }, { 0, 0, 1, 2.5 } }, DataFileName = "written-detached.dat",
    },
    ["written-dwi.mif"] = static () => new() {
      Dimensions = [2, 2, 1, 3], VoxelSizes = [2, 2, 2, 1], Layout = [1, 2, 3, 4], DataType = new(VolumeSampleType.Float64, true),
      Data = Enumerable.Range(0, 12).SelectMany(static i => {
        var bytes = new byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(bytes, i * 1.5 - 4);
        return bytes;
      }).ToArray(),
      Scaling = (1, 2), Transform = new double[,] { { 1, 0, 0, 0 }, { 0, 1, 0, 0 }, { 0, 0, 1, 0 } },
      Properties = [new("comments", "made up"), new("dw_scheme", "0,0,0,0"), new("dw_scheme", "1,0,0,1000"), new("dw_scheme", "0,1,0,1000")],
    },
    ["written-bits.mif"] = static () => new() {
      Dimensions = [11, 3], VoxelSizes = [1, 1], Layout = [1, 2], DataType = new(VolumeSampleType.Bit, false),
      Data = [0b1001_0010, 0b0100_1001, 0b0010_0100, 0b1001_0010, 0b0000_0000],
      Transform = new double[,] { { 1, 0, 0, 0 }, { 0, 1, 0, 0 }, { 0, 0, 1, 0 } },
    },
  };

  private static MrTrixFile _FromPicture(RawImage picture, string extension) => _FromPicture<MrTrixFile>(picture, extension);

  private static T _FromPicture<T>(RawImage picture, string extension) where T : IImageFromRawImage<T> => T.FromRawImage(picture, extension);

  private static IEnumerable<TestCaseData> Images() => _Expected().Where(static e => !_written.ContainsKey(e.Name)).Select(static e => new TestCaseData(e).SetName($"{{m}}({e.Name})"));

  private static IEnumerable<TestCaseData> WrittenImages() => _written.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  /// <summary>The stored numbers, x fastest, as little-endian doubles; a complex number its two parts; −0 as 0, which mrconvert writes.</summary>
  private static string _Digest(MrTrixFile file) {
    var type = file.DataType.Type;
    var position = new int[file.Dimensions.Length];
    using var bytes = new MemoryStream();
    Span<byte> number = stackalloc byte[8];
    for (long i = 0; i < file.VoxelCount; ++i) {
      var rest = i;
      for (var axis = 0; axis < position.Length; ++axis) {
        position[axis] = (int)(rest % file.Dimensions[axis]);
        rest /= file.Dimensions[axis];
      }

      if (VolumeSamples.IsComplex(type)) {
        var (real, imaginary) = file.ComplexAt(position);
        BinaryPrimitives.WriteDoubleLittleEndian(number, real + 0.0);
        bytes.Write(number);
        BinaryPrimitives.WriteDoubleLittleEndian(number, imaginary + 0.0);
        bytes.Write(number);
      } else {
        BinaryPrimitives.WriteDoubleLittleEndian(number, file[position] + 0.0);
        bytes.Write(number);
      }
    }

    return Convert.ToHexString(SHA256.HashData(bytes.ToArray())).ToLowerInvariant();
  }

  private static void _Compare(MrTrixFile file, Expected expected) {
    // MRtrix gives every image three axes at least, and says nothing about how an axis of one voxel is laid out.
    Assert.That(file.Dimensions.Concat(Enumerable.Repeat(1, Math.Max(0, expected.Size.Length - file.Dimensions.Length))), Is.EqualTo(expected.Size));
    Assert.That(file.DataType.ToString(), Is.EqualTo(expected.DataType));
    var spread = Enumerable.Range(0, file.Dimensions.Length).Where(a => file.Dimensions[a] > 1).ToArray();
    static int[] Ranks(int[] strides, int[] axes) => axes.Select(a => Math.Sign(strides[a]) * (1 + axes.Count(b => Math.Abs(strides[b]) < Math.Abs(strides[a])))).ToArray();
    Assert.That(Ranks(file.Layout, spread), Is.EqualTo(Ranks(expected.Strides, spread)));
    // MRtrix leaves a transform whose columns are within a rounding of unit length as it is.
    Assert.That(file.SpatialVoxelSizes, Is.EqualTo(expected.Spacing.Take(file.VoxelSizes.Length)).Within(1e-4).Percent);
    Assert.That(file.Scaling ?? (0, 1), Is.EqualTo((expected.Offset, expected.Scale)));
    Assert.That(_Digest(file), Is.EqualTo(expected.Voxels));
    var scheme = expected.Scheme.Length == 0 ? [] : expected.Scheme.Split(';').Select(static r => r.Split(',').Select(static v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray()).ToArray();
    Assert.That(file.DiffusionScheme, Is.EqualTo(scheme));
  }

  [TestCaseSource(nameof(Images))]
  [Category("Unit")]
  public void EveryVoxel_AgreesWithMrTrix(Expected expected) {
    var path = _Fixture(expected.Name);
    var file = MrTrixReader.FromFile(new(path));
    _Compare(file, expected);
    Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.EqualTo(ImageFormat.MrTrix));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(path)), Is.EqualTo(ImageFormat.MrTrix));

    // And written again it reads the same.
    var again = file.DataFileName == null ? MrTrixReader.FromBytes(MrTrixWriter.ToBytes(file)) : file;
    _Compare(again, expected);
    Assert.That(again.Properties, Is.EqualTo(file.Properties));
  }

  [TestCaseSource(nameof(WrittenImages))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatMrTrixRead(string name) {
    var file = _written[name]();
    var bytes = MrTrixWriter.ToBytes(file);
    if (Environment.GetEnvironmentVariable("UPDATE_MRTRIX_VOLUMES") is { Length: > 0 } folder) {
      var target = new FileInfo(Path.Combine(folder, name));
      File.WriteAllBytes(target.FullName, bytes);
      MrTrixWriter.WriteCompanions(file, target);
      Assert.Ignore("Written for capture_oracle.py.");
    }

    Assert.That(VolumeGzip.IsGzip(bytes), Is.EqualTo(name.EndsWith(".gz")));
    var scratch = Directory.CreateTempSubdirectory("mrtrix");
    try {
      var written = new FileInfo(Path.Combine(scratch.FullName, name));
      File.WriteAllBytes(written.FullName, bytes);
      MrTrixWriter.WriteCompanions(file, written);
      _Compare(MrTrixReader.FromFile(written), _Expected().Single(e => e.Name == name));
    } finally {
      scratch.Delete(true);
    }
  }

  /// <summary>
  /// The 455 images of MRtrix3's own test corpus (https://github.com/MRtrix3/test_data), which carries no licence and
  /// is not committed: point <c>MRTRIX_CORPUS</c> at a clone with the <c>expected.tsv</c> capture_oracle.py wrote for it.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void TheMrTrixCorpus_AgreesWithMrTrix() {
    if (Environment.GetEnvironmentVariable("MRTRIX_CORPUS") is not { Length: > 0 } corpus || !File.Exists(Path.Combine(corpus, "expected.tsv"))) {
      Assert.Ignore("MRTRIX_CORPUS does not point at a clone of MRtrix3/test_data with its expected.tsv.");
      return;
    }

    var failures = new List<string>();
    var lines = File.ReadAllLines(Path.Combine(corpus, "expected.tsv"));
    foreach (var line in lines) {
      var e = line.Split('\t');
      var expected = new Expected(e[0], e[1].Split(' ').Select(int.Parse).ToArray(), e[2], e[3].Split(' ').Select(int.Parse).ToArray(),
        e[4].Split(' ').Select(static v => double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray(),
        double.Parse(e[5], CultureInfo.InvariantCulture), double.Parse(e[6], CultureInfo.InvariantCulture), e[7], e.Length > 8 ? e[8] : "");
      try {
        _Compare(MrTrixReader.FromFile(new(Path.Combine(corpus, expected.Name))), expected);
      } catch (Exception failure) {
        failures.Add($"{expected.Name}: {failure.Message.Split('\n')[0]}");
      }
    }

    Assert.That(failures, Is.Empty, $"{failures.Count} of {lines.Length}");
  }

  // ------------------------------------------------------------------------------------------
  // What the header says
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void ANegativeLayout_PutsVoxelZeroAtTheFarEnd() {
    // uint16le-negative.mif holds x * 619 + ... as words, both x and y running backwards in the file.
    var file = _Read("uint16le-negative.mif");
    Assert.That(file.Layout, Is.EqualTo(new[] { -1, -2, 3 }));
    for (var z = 0; z < 3; ++z)
      for (var y = 0; y < 5; ++y)
        for (var x = 0; x < 7; ++x)
          Assert.That(file[x, y, z], Is.EqualTo((x + 7 * y + 35 * z) * 619));

    // The first stored word is the last voxel of the first row of the first slice, counted backwards.
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(file.Data), Is.EqualTo((6 + 7 * 4) * 619));

    // And it looks the same as the image laid out plainly.
    Assert.That(MrTrixFile.ToRawImage(file, 2).PixelData, Is.EqualTo(MrTrixFile.ToRawImage(_Read("uint16be-permuted.mif"), 2).PixelData));
  }

  [Test]
  [Category("Unit")]
  public void TheScaling_IsAppliedToThePicture_NotToTheNumbers() {
    var file = _Read("scaled.mif");
    Assert.That(file.Scaling, Is.EqualTo((2.5, 0.5)));
    Assert.That(file[0, 0, 0], Is.EqualTo(5531));
    Assert.That(file.ValueAt(0, 0, 0), Is.EqualTo(2.5 + 0.5 * 5531));
    var picture = MrTrixFile.ToRawImage(file);
    Assert.That(picture.Metadata!.TextEntries.Select(static e => e.Keyword), Does.Contain("MRtrix.Lowest"));
  }

  [Test]
  [Category("Unit")]
  public void TheGradientTable_AndOtherLines_AreKept() {
    var file = _Read("dwi.mif");
    Assert.That(file.DiffusionScheme, Has.Count.EqualTo(5));
    Assert.That(file.DiffusionScheme[4], Is.EqualTo(new[] { 0.7071067812, 0.7071067812, 0, 2000 }));
    Assert.That(file.Properties.Select(static p => p.Key).Distinct(), Is.EqualTo(new[] { "command_history", "dw_scheme", "mrtrix_version" }));
    Assert.That(MrTrixFile.ImageCount(file), Is.EqualTo(10));

    // A plane at the third slice of the fourth volume.
    var plane = MrTrixFile.ToRawImage(file, 1 + 2 * 3);
    Assert.That((plane.Width, plane.Height), Is.EqualTo((4, 3)));
  }

  [Test]
  [Category("Unit")]
  public void CommentsAndBlanks_AreSkipped_KeysOfAnyCase_AndNoEnd_InADetachedHeader() {
    var text = "mrtrix image\n# a comment\nDIM: 2,1\n\nVox: 1,1 # trailing\nlayout: +0,+1\ndatatype: uint8\ncomments: kept\nfile: . 128\nEND\n";
    var data = Encoding.ASCII.GetBytes(text).Concat(new byte[128 - text.Length]).Concat(new byte[] { 7, 9 }).ToArray();
    var file = MrTrixReader.FromBytes(data);
    Assert.That((file.Dimensions, file.DataType.ToString(), file[1, 0]), Is.EqualTo((new[] { 2, 1 }, "UInt8", 9.0)));
    Assert.That(file.Comments, Is.EqualTo(new[] { "kept" }));
    Assert.That(file.Transform, Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void ADetachedHeader_ReadsItsDataFile_AndIsWrittenWithOne() {
    var file = _Read("detached.mih");
    Assert.That(file.DataFileName, Is.EqualTo("detached.dat"));
    Assert.That(file.Data, Is.EqualTo(_Bytes("detached.dat")));
    Assert.That(() => MrTrixReader.FromBytes(_Bytes("detached.mih")), Throws.TypeOf<InvalidDataException>().With.Message.Contains("detached.dat"));

    var scratch = Directory.CreateTempSubdirectory("mrtrix");
    try {
      var target = new FileInfo(Path.Combine(scratch.FullName, "copy.mih"));
      FormatIO.WriteToFile<MrTrixFile>(MrTrixFile.ToRawImage(file, 1), target);
      Assert.That(File.Exists(Path.Combine(scratch.FullName, "copy.dat")), Is.True);
      var back = MrTrixReader.FromFile(target);
      Assert.That(MrTrixFile.ToRawImage(back).PixelData, Is.EqualTo(MrTrixFile.ToRawImage(file, 1).PixelData));
    } finally {
      scratch.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void BitsAreMostSignificantFirst() {
    var file = _Read("bit.mif");
    for (var i = 0; i < 105; ++i)
      Assert.That(file[i % 7, i / 7 % 5, i / 35], Is.EqualTo(i % 3 == 0 ? 1 : 0));
    Assert.That(file.Data[0], Is.EqualTo(0b1001_0010));
  }

  // ------------------------------------------------------------------------------------------
  // Pictures
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void ASlice_SurvivesBeingAPng() {
    foreach (var name in new[] { "uint8.mif.gz", "int16be.mif", "uint16le-negative.mif", "int8.mif", "bit.mif" }) {
      var file = _Read(name);
      var again = MrTrixFile.FromRawImage(FormatRegistry.Read(FormatRegistry.Write(MrTrixFile.ToRawImage(file), ImageFormat.Png)!)!);
      Assert.That(again.DataType.Type, Is.EqualTo(file.DataType.Type), name);
      for (var i = 0; i < 35; ++i)
        Assert.That(again[i % 7, i / 7], Is.EqualTo(file[i % 7, i / 7, 0]), name);
    }
  }

  [TestCase(1, PixelFormat.Gray8, 1)]
  [TestCase(7, PixelFormat.Gray8, 1)]
  [TestCase(3, PixelFormat.Gray16, 2)]
  [TestCase(5, PixelFormat.GrayF32, 4)]
  [Category("Unit")]
  public void APicture_ComesBackAsItWent(int size, PixelFormat format, int bytes) {
    var picture = _Picture(size, size + 1, format, bytes, static i => (byte)(i * 37 + 1));
    foreach (var extension in new[] { ".mif", ".mif.gz" }) {
      var data = MrTrixWriter.ToBytes(_FromPicture(picture, extension));
      Assert.That(VolumeGzip.IsGzip(data), Is.EqualTo(extension.EndsWith(".gz")));
      var back = MrTrixReader.FromBytes(data);
      if (format == PixelFormat.GrayF32)
        Assert.That(Enumerable.Range(0, size * (size + 1)).Select(i => (float)back[i % size, i / size]),
          Is.EqualTo(Enumerable.Range(0, size * (size + 1)).Select(i => BinaryPrimitives.ReadSingleLittleEndian(picture.PixelData.AsSpan(i * 4)))));
      else
        Assert.That(MrTrixFile.ToRawImage(back).PixelData, Is.EqualTo(picture.PixelData));
    }
  }

  // ------------------------------------------------------------------------------------------
  // Refusals and detection
  // ------------------------------------------------------------------------------------------

  private static byte[] _Header(string body, int dataBytes = 4) {
    var text = "mrtrix image\n" + body + "file: . 256\nEND\n";
    return Encoding.ASCII.GetBytes(text).Concat(new byte[256 - text.Length + dataBytes]).ToArray();
  }

  private static IEnumerable<TestCaseData> Broken() {
    static TestCaseData Case(string name, Func<byte[]> data) => new TestCaseData(data).SetName($"{{m}}({name})");
    const string good = "dim: 2,2\nvox: 1,1\nlayout: +0,+1\ndatatype: UInt8\n";

    yield return Case("empty", static () => []);
    yield return Case("another first line", static () => "mrtrix imagine\n"u8.ToArray());
    yield return Case("no dim", static () => _Header("vox: 1,1\nlayout: +0,+1\ndatatype: UInt8\n"));
    yield return Case("no vox", static () => _Header("dim: 2,2\nlayout: +0,+1\ndatatype: UInt8\n"));
    yield return Case("no layout", static () => _Header("dim: 2,2\nvox: 1,1\ndatatype: UInt8\n"));
    yield return Case("no datatype", static () => _Header("dim: 2,2\nvox: 1,1\nlayout: +0,+1\n"));
    yield return Case("a datatype there is not", static () => _Header("dim: 2,2\nvox: 1,1\nlayout: +0,+1\ndatatype: UInt12\n"));
    yield return Case("bytes with a byte order", static () => _Header("dim: 2,2\nvox: 1,1\nlayout: +0,+1\ndatatype: UInt8LE\n"));
    yield return Case("a rank twice", static () => _Header("dim: 2,2\nvox: 1,1\nlayout: +0,-0\ndatatype: UInt8\n"));
    yield return Case("a rank too high", static () => _Header("dim: 2,2\nvox: 1,1\nlayout: +0,+2\ndatatype: UInt8\n"));
    yield return Case("a size of 0", static () => _Header("dim: 2,0\nvox: 1,1\nlayout: +0,+1\ndatatype: UInt8\n"));
    yield return Case("as large as can be stated", static () => _Header("dim: 2147483647,2147483647\nvox: 1,1\nlayout: +0,+1\ndatatype: Float64LE\n"));
    yield return Case("a transform of two rows", static () => _Header(good + "transform: 1,0,0,0\ntransform: 0,1,0,0\n"));
    yield return Case("scaling with one number", static () => _Header(good + "scaling: 2\n"));
    yield return Case("a voxel missing", static () => _Header(good, 3));
    yield return Case("data inside the header", static () => Encoding.ASCII.GetBytes("mrtrix image\n" + good + "file: . 20\nEND\n\0\0\0\0"));
    yield return Case("no file line", static () => Encoding.ASCII.GetBytes("mrtrix image\n" + good + "END\n\0\0\0\0"));
    yield return Case("no END", static () => Encoding.ASCII.GetBytes("mrtrix image\n" + good + "file: . 100\n"));
    yield return Case("gzip cut off", static () => _Bytes("uint8.mif.gz")[..120]);
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenImages_AreRefused(Func<byte[]> data)
    => Assert.That(() => MrTrixReader.FromBytes(data()), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  [Test]
  [Category("Unit")]
  public void WhatCannotBeWritten_IsRefused() {
    static void Refuses(MrTrixFile file) => Assert.That(() => MrTrixWriter.ToBytes(file), Throws.ArgumentException);

    Refuses(new() { Dimensions = [2, 2], Data = [1] });
    Refuses(new() { Dimensions = [0, 2], VoxelSizes = [1, 1], Layout = [1, 2] });
    Refuses(new() { Dimensions = [1, 1], VoxelSizes = [1], Layout = [1, 2], Data = [1] });
    Refuses(new() { Dimensions = [1, 1], Layout = [1, 1], Data = [1] });
    Refuses(new() { Dimensions = [1, 1], Data = [1], Properties = [new("dim", "3")] });
    Refuses(new() { Dimensions = [1, 1], Data = [1], Properties = [new("a", "b\nEND")] });
    Refuses(new() { Dimensions = [1, 1], Data = [1], DataFileName = "two words.dat" });
  }

  [TestCase("uint8.mif.gz", 8, "GZip", 3)]
  [TestCase("dwi.mif", 16, "None", 10)]
  [TestCase("scaled.mif", 16, "None", 3)]
  [Category("Unit")]
  public void TheHeaderReader_AgreesWithTheDecode(string name, int bits, string compression, int frames) {
    var data = _Bytes(name);
    var image = MrTrixFile.ToRawImage(MrTrixReader.FromBytes(data));
    var info = new ImageInfo(image.Width, image.Height, bits, "Grayscale", compression, frames);
    Assert.That(MrTrixFile.ReadImageInfo(data), Is.EqualTo(info));
    Assert.That(image.PixelData.Length * 8, Is.EqualTo(image.Width * image.Height * bits));
    Assert.That(MrTrixFile.ReadImageInfo(data.AsSpan(0, 20)), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void ImageMagickMiff_KeepsItsName() {
    var folder = Directory.CreateTempSubdirectory("mrtrix");
    try {
      var miff = new FileInfo(Path.Combine(folder.FullName, "picture.mif"));
      File.WriteAllBytes(miff.FullName, FormatRegistry.Write(_Picture(4, 4, PixelFormat.Rgb24, 3, static i => (byte)i), ImageFormat.Miff)!);
      Assert.That(FormatRegistry.DetectFromFile(miff), Is.EqualTo(ImageFormat.Miff));
      Assert.That(FormatRegistry.DetectFromFile(new(_Fixture("float32le.mif"))), Is.EqualTo(ImageFormat.MrTrix));
    } finally {
      folder.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesUnderTheseNames_AreNotTaken() {
    var folder = Directory.CreateTempSubdirectory("mrtrix");
    try {
      var picture = _Picture(8, 8, PixelFormat.Rgb24, 3, static i => (byte)(i * 5));
      foreach (var extension in FormatRegistry.AllExtensions(ImageFormat.MrTrix))
        foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
          var file = new FileInfo(Path.Combine(folder.FullName, format + extension));
          File.WriteAllBytes(file.FullName, FormatRegistry.Write(picture, format)!);
          Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
          Assert.That(() => MrTrixReader.FromFile(file), Throws.TypeOf<InvalidDataException>());
        }
    } finally {
      folder.Delete(true);
    }
  }
}
