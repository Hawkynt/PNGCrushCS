using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Ecat.Tests;

[TestFixture]
public sealed class EcatTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "EcatFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static EcatFile _Read(string name) => EcatReader.FromFile(new(_Fixture(name)));

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray(),
  };

  // ------------------------------------------------------------------------------------------
  // Against nibabel
  // ------------------------------------------------------------------------------------------

  /// <summary>One line of what nibabel 5.5 reads.</summary>
  public sealed record Expected(string Name, int[] Shape, int DataType, double Calibration, double[] Scales, double[] Zooms, string Voxels) {

    public override string ToString() => this.Name;
  }

  private static double[] _Numbers(string text) => text.Split(' ').Select(static v => double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();

  private static IEnumerable<Expected> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static line => {
    var e = line.Split('\t');
    return new Expected(e[0], e[1].Split(' ').Select(int.Parse).ToArray(), int.Parse(e[2]), double.Parse(e[3], CultureInfo.InvariantCulture), _Numbers(e[4]), _Numbers(e[5]), e[6]);
  });

  /// <summary>Files this package writes; nibabel has read each.</summary>
  private static readonly Dictionary<string, Func<EcatFile>> _written = new() {
    ["written-gray8.v"] = static () => EcatFile.FromRawImage(_Picture(13, 9, PixelFormat.Gray8, 1, static i => (byte)(i * 7))),
    ["written-gray16.v"] = static () => EcatFile.FromRawImage(_Picture(5, 3, PixelFormat.Gray16, 2, static i => (byte)(i * 11))),
    ["written-floats.v"] = static () => EcatFile.FromRawImage(_Picture(6, 5, PixelFormat.GrayF32, 4, static i => (byte)(i % 4 == 3 ? 0x40 + i % 3 : i * 13))),
    ["written-frames.v"] = static () => new() {
      CalibrationFactor = 2.5f, IsotopeName = "C-11", PatientId = "nobody",
      Frames = Enumerable.Range(0, 40).Select(static f => new EcatFrame {
        MatrixId = EcatFrame.EncodeMatrix(40 - f), DataType = EcatDataType.SunInt16, Width = 3, Height = 2, Depth = 2, ScaleFactor = 0.25f + f,
        PixelSize = [0.2f, 0.25f, 0.3f], FrameStartTime = (uint)(f * 1000), FrameDuration = 1000,
        Data = Enumerable.Range(0, 12).SelectMany(i => new[] { (byte)((f * 100 + i - 300) >> 8), (byte)(f * 100 + i - 300) }).ToArray(),
      }).ToArray(),
    },
  };

  private static IEnumerable<TestCaseData> Files() => _Expected().Where(static e => !_written.ContainsKey(e.Name)).Select(static e => new TestCaseData(e).SetName($"{{m}}({e.Name})"));

  private static IEnumerable<TestCaseData> WrittenFiles() => _written.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  private static void _Compare(EcatFile file, Expected expected) {
    var first = file.Frames[0];
    Assert.That(new[] { first.Width, first.Height, first.Depth, file.Frames.Count }, Is.EqualTo(expected.Shape), expected.Name);
    Assert.That((int)first.DataType, Is.EqualTo(expected.DataType), expected.Name);
    Assert.That((double)file.CalibrationFactor, Is.EqualTo(expected.Calibration), expected.Name);
    Assert.That(file.Frames.Select(static f => (double)f.ScaleFactor), Is.EqualTo(expected.Scales), expected.Name);
    Assert.That(first.PixelSize.Select(static s => (double)(s * 10f)), Is.EqualTo(expected.Zooms), expected.Name);

    var bytes = new MemoryStream();
    var number = new byte[8];
    foreach (var frame in file.Frames)
      for (long i = 0; i < frame.VoxelCount; ++i) {
        BinaryPrimitives.WriteDoubleLittleEndian(number, frame[i]);
        bytes.Write(number);
      }

    Assert.That(Convert.ToHexString(SHA256.HashData(bytes.ToArray())).ToLowerInvariant(), Is.EqualTo(expected.Voxels), expected.Name);
  }

  [TestCaseSource(nameof(Files))]
  [Category("Unit")]
  public void EveryVoxel_AgreesWithNibabel(Expected expected) {
    var file = _Read(expected.Name);
    _Compare(file, expected);
    _Compare(EcatReader.FromBytes(EcatWriter.ToBytes(file)), expected);
  }

  [TestCaseSource(nameof(WrittenFiles))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatNibabelRead(string name) {
    var bytes = EcatWriter.ToBytes(_written[name]());
    if (Environment.GetEnvironmentVariable("UPDATE_ECAT_FILES") is { Length: > 0 } folder) {
      File.WriteAllBytes(Path.Combine(folder, name), bytes);
      Assert.Ignore($"Wrote {name} for capture_oracle.py.");
    }

    _Compare(EcatReader.FromBytes(bytes), _Expected().Single(e => e.Name == name));
  }

  // ------------------------------------------------------------------------------------------
  // What the headers say
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void TheMainHeader_IsRead() {
    var file = _Read("tinypet.v");
    Assert.That((file.Magic, file.SoftwareVersion, file.SystemType, file.FileType), Is.EqualTo(("MATRIX72v", (ushort)74, (ushort)961, EcatFileType.Volume16)));
    Assert.That((file.IsotopeName, file.PatientOrientation), Is.EqualTo(("F-18", (ushort)8)));
    Assert.That(file.CalibrationFactor, Is.EqualTo(25007614f));
    var frame = file.Frames.Single();
    Assert.That((frame.MatrixId, frame.FrameNumber, frame.FrameStartTime, frame.FrameDuration), Is.EqualTo((16842758, 6, 1500016u, 300000u)));
    Assert.That(file.ValueAt(0, 0, 0, 0), Is.EqualTo(frame[0, 0, 0] * 25007614f));
  }

  [Test]
  [Category("Unit")]
  public void Frames_AreInTheOrderOfTheirNumbers_AndFollowTheDirectoryChain() {
    var frames = _Read("float-frames.v").Frames;
    Assert.That(frames.Select(static f => f.FrameNumber), Is.EqualTo(new[] { 1, 2, 3 }));
    Assert.That(frames.Select(static f => f.Annotation), Is.EqualTo(new[] { "frame 1", "frame 2", "frame 3" }));
    Assert.That(frames[1].Offset, Is.EqualTo(new[] { 1.5f, -2f, 0.25f }));

    var many = _Read("many-frames.v");
    Assert.That(many.Frames, Has.Count.EqualTo(33));
    Assert.That(many.Frames[32][1, 1, 0], Is.EqualTo(3200 + 7 + 3));
    Assert.That(EcatFile.ImageCount(many), Is.EqualTo(33));
  }

  [Test]
  [Category("Unit")]
  public void VaxNumbers_AreRead() {
    // 1.0 is 0x4080 0x0000 in VAX F; -0.75 is 0xC040 0x0000; bytes of each half little-endian.
    Assert.That(EcatFrame.FromVax([0x80, 0x40, 0, 0]), Is.EqualTo(1.0));
    Assert.That(EcatFrame.FromVax([0x40, 0xC0, 0, 0]), Is.EqualTo(-0.75));
    Assert.That(EcatFrame.FromVax([0, 0, 0, 0]), Is.EqualTo(0));
    var frame = new EcatFrame { DataType = EcatDataType.VaxInt16, Data = [0x34, 0x12] };
    Assert.That(frame[0], Is.EqualTo(0x1234));
  }

  // ------------------------------------------------------------------------------------------
  // Pictures
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void EverySliceOfEveryFrame_IsAPicture() {
    var file = _Read("short-neurological.v");
    Assert.That(EcatFile.ImageCount(file), Is.EqualTo(4));
    var picture = EcatFile.ToRawImage(file, 3);
    Assert.That((picture.Width, picture.Height, picture.Format), Is.EqualTo((4, 3, PixelFormat.Gray16)));

    var bytes = _Read("bytes.v");
    Assert.That(EcatFile.ToRawImage(bytes, 1).PixelData, Is.EqualTo(bytes.Frames[0].Data.Skip(12).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void ASlice_SurvivesBeingAPng() {
    foreach (var name in new[] { "bytes.v", "short-neurological.v", "many-frames.v" }) {
      var file = _Read(name);
      var again = EcatFile.FromRawImage(FormatRegistry.Read(FormatRegistry.Write(EcatFile.ToRawImage(file), ImageFormat.Png)!)!);
      var frame = file.Frames[0];
      for (var i = 0; i < frame.Width * frame.Height; ++i)
        Assert.That(again.Frames[0][i], Is.EqualTo(frame[i]), name);
    }
  }

  [TestCase(1, PixelFormat.Gray8, 1)]
  [TestCase(7, PixelFormat.Gray8, 1)]
  [TestCase(3, PixelFormat.Gray16, 2)]
  [TestCase(5, PixelFormat.GrayF32, 4)]
  [Category("Unit")]
  public void APicture_ComesBackAsItWent(int size, PixelFormat format, int bytes) {
    var picture = _Picture(size, size + 1, format, bytes, static i => (byte)(i * 37 + 1));
    var back = EcatReader.FromBytes(EcatWriter.ToBytes(EcatFile.FromRawImage(picture)));
    if (format == PixelFormat.GrayF32)
      Assert.That(Enumerable.Range(0, size * (size + 1)).Select(i => (float)back.Frames[0][i]),
        Is.EqualTo(Enumerable.Range(0, size * (size + 1)).Select(i => BinaryPrimitives.ReadSingleLittleEndian(picture.PixelData.AsSpan(i * 4)))));
    else
      Assert.That(EcatFile.ToRawImage(back).PixelData, Is.EqualTo(picture.PixelData));
  }

  // ------------------------------------------------------------------------------------------
  // Refusals and detection
  // ------------------------------------------------------------------------------------------

  private static byte[] _Patched(string name, int at, params byte[] bytes) {
    var data = _Bytes(name);
    bytes.CopyTo(data, at);
    return data;
  }

  private static IEnumerable<TestCaseData> Broken() {
    static TestCaseData Case(string name, Func<byte[]> data) => new TestCaseData(data).SetName($"{{m}}({name})");

    yield return Case("empty", static () => []);
    yield return Case("ECAT 6", static () => _Patched("tinypet.v", 0, "MATRIX6"u8.ToArray()));
    yield return Case("no magic", static () => new byte[1024]);
    yield return Case("a sinogram", static () => _Patched("tinypet.v", 50, 0, 11));
    yield return Case("no directory", static () => _Bytes("tinypet.v")[..512]);
    yield return Case("a directory that does not add up", static () => _Patched("tinypet.v", 512 + 12, 0, 0, 0, 40));
    yield return Case("a directory loop", static () => _Patched("many-frames.v", 1024 + 4, 0, 0, 0, 3));
    yield return Case("no matrices", static () => _Patched("tinypet.v", 512, 0, 0, 0, 31, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0));
    yield return Case("a subheader beyond the end", static () => _Patched("tinypet.v", 512 + 20, 0, 0, 1, 0));
    yield return Case("an unknown data type", static () => _Patched("tinypet.v", 1024, 0, 9));
    yield return Case("a dimension of 0", static () => _Patched("tinypet.v", 1024 + 4, 0, 0));
    yield return Case("voxels cut off", static () => _Bytes("tinypet.v")[..1600]);
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenFiles_AreRefused(Func<byte[]> data)
    => Assert.That(() => EcatReader.FromBytes(data()), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  [Test]
  [Category("Unit")]
  public void WhatCannotBeWritten_IsRefused() {
    static void Refuses(EcatFile file) => Assert.That(() => EcatWriter.ToBytes(file), Throws.ArgumentException);
    static EcatFrame Frame(int id = 1) => new() { MatrixId = id, DataType = EcatDataType.Byte, Data = [1] };

    Refuses(new());
    Refuses(new() { Frames = [Frame()], FileType = EcatFileType.Scan3D });
    Refuses(new() { Frames = [Frame()], Magic = "MATRIX6" });
    Refuses(new() { Frames = [Frame(), Frame()] });
    Refuses(new() { Frames = [Frame(0)] });
    Refuses(new() { Frames = [Frame() with { Data = [1, 2] }] });
    Refuses(new() { Frames = [Frame() with { DataType = (EcatDataType)9 }] });
    Refuses(new() { Frames = [Frame() with { Width = 70000 }] });
  }

  [Test]
  [Category("Unit")]
  public void TheHeaderReader_AgreesWithTheDecode() {
    var data = _Bytes("float-frames.v");
    var image = EcatFile.ToRawImage(EcatReader.FromBytes(data));
    Assert.That(EcatFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(image.Width, image.Height, 16, "Grayscale", "None", 6)));
    Assert.That(EcatFile.ReadImageInfo(_Bytes("bytes.v")), Is.EqualTo(new ImageInfo(4, 3, 8, "Grayscale", "None", 2)));
    Assert.That(EcatFile.ReadImageInfo(data.AsSpan(0, 100)), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void VipsFiles_KeepTheirName() {
    var folder = Directory.CreateTempSubdirectory("ecat");
    try {
      var vips = new FileInfo(Path.Combine(folder.FullName, "picture.v"));
      File.WriteAllBytes(vips.FullName, FormatRegistry.Write(_Picture(4, 4, PixelFormat.Rgb24, 3, static i => (byte)i), ImageFormat.Vips)!);
      Assert.That(FormatRegistry.DetectFromFile(vips), Is.EqualTo(ImageFormat.Vips));
      Assert.That(FormatRegistry.DetectFromFile(new(_Fixture("tinypet.v"))), Is.EqualTo(ImageFormat.Ecat));

      foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
        var file = new FileInfo(Path.Combine(folder.FullName, format + ".v"));
        File.WriteAllBytes(file.FullName, FormatRegistry.Write(_Picture(8, 8, PixelFormat.Rgb24, 3, static i => (byte)(i * 5)), format)!);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
        Assert.That(() => EcatReader.FromFile(file), Throws.TypeOf<InvalidDataException>());
      }
    } finally {
      folder.Delete(true);
    }
  }
}
