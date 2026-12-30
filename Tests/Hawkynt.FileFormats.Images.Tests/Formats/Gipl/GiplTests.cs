using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.ScientificVolume;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Gipl.Tests;

[TestFixture]
public sealed class GiplTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "GiplFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static GiplFile _Read(string name) => GiplReader.FromFile(new(_Fixture(name)));

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray(),
  };

  private static byte[] _Unpacked(byte[] data) => VolumeGzip.IsGzip(data) ? VolumeGzip.Unpack(data) : data;

  // ------------------------------------------------------------------------------------------
  // Against SimpleITK
  // ------------------------------------------------------------------------------------------

  /// <summary>One line of what SimpleITK 2.6 (ITK 5.4) reads.</summary>
  public sealed record Expected(string Name, int[] Size, string Type, string Voxels, double[] Spacing, double[] Origin) {

    public override string ToString() => this.Name;
  }

  private static double[] _Numbers(string text) => text.Split(' ').Select(static v => double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();

  private static IEnumerable<Expected> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static line => {
    var e = line.Split('\t');
    return new Expected(e[0], e[1..5].Select(int.Parse).ToArray(), e[5], e[6], _Numbers(e[7]), _Numbers(e[8]));
  });

  /// <summary>Volumes this package writes; SimpleITK has read each.</summary>
  private static readonly Dictionary<string, Func<GiplFile>> _written = new() {
    ["written-gray8.gipl"] = static () => GiplFile.FromRawImage(_Picture(13, 9, PixelFormat.Gray8, 1, static i => (byte)(i * 7))),
    ["written-gray16.gipl.gz"] = static () => _FromPicture(_Picture(5, 3, PixelFormat.Gray16, 2, static i => (byte)(i * 11)), ".gipl.gz"),
    ["written-floats.gipl"] = static () => GiplFile.FromRawImage(_Picture(6, 5, PixelFormat.GrayF32, 4, static i => (byte)(i % 4 == 3 ? 0x40 + i % 3 : i * 13))),
    ["written-shorts.gipl"] = static () => new() {
      Width = 5, Height = 4, Depth = 3, ImageType = GiplImageType.Short,
      Voxels = Enumerable.Range(0, 60).SelectMany(static i => new[] { (byte)((i * 541 - 16000) >> 8), (byte)(i * 541 - 16000) }).ToArray(),
      Spacing = [0.5f, 1.5f, 2, 1], Origin = [3, -4, 5.5, 0],
    },
    ["written-doubles4d.gipl"] = static () => new() {
      Width = 3, Height = 2, Depth = 2, Frames = 2, ImageType = GiplImageType.Double,
      Voxels = Enumerable.Range(0, 24).SelectMany(static i => {
        var bytes = new byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(bytes, i / 3.0 - 2);
        return bytes;
      }).ToArray(),
      Spacing = [1, 1, 1, 0.25f],
    },
  };

  private static GiplFile _FromPicture(RawImage picture, string extension) => _FromPicture<GiplFile>(picture, extension);

  private static T _FromPicture<T>(RawImage picture, string extension) where T : IImageFromRawImage<T> => T.FromRawImage(picture, extension);

  private static IEnumerable<TestCaseData> Volumes() => _Expected().Where(static e => !_written.ContainsKey(e.Name)).Select(static e => new TestCaseData(e).SetName($"{{m}}({e.Name})"));

  private static IEnumerable<TestCaseData> WrittenVolumes() => _written.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  private static void _Compare(GiplFile file, Expected expected) {
    Assert.That(new[] { file.Width, file.Height, file.Depth, file.Frames }, Is.EqualTo(expected.Size));
    Assert.That(file.SampleType, Is.EqualTo(expected.Type switch {
      "uint8" => VolumeSampleType.UInt8,
      "int8" => VolumeSampleType.Int8,
      "int16" => VolumeSampleType.Int16,
      "uint16" => VolumeSampleType.UInt16,
      "float32" => VolumeSampleType.Float32,
      _ => VolumeSampleType.Float64,
    }));
    Assert.That(Convert.ToHexString(SHA256.HashData(file.Voxels)).ToLowerInvariant(), Is.EqualTo(expected.Voxels));
    Assert.That(file.Spacing.Take(expected.Spacing.Length).Select(static v => (double)v), Is.EqualTo(expected.Spacing));
    Assert.That(file.Origin.Take(expected.Origin.Length), Is.EqualTo(expected.Origin));
  }

  [TestCaseSource(nameof(Volumes))]
  [Category("Unit")]
  public void EveryVoxel_AgreesWithSimpleItk(Expected expected) {
    var path = _Fixture(expected.Name);
    var file = GiplReader.FromFile(new(path));
    _Compare(file, expected);
    var data = File.ReadAllBytes(path);
    Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.EqualTo(ImageFormat.Gipl));
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Gipl));

    // And written again it is the same file, however gzip packs it.
    Assert.That(_Unpacked(GiplWriter.ToBytes(file)), Is.EqualTo(_Unpacked(data)));
  }

  [TestCaseSource(nameof(WrittenVolumes))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatSimpleItkRead(string name) {
    var bytes = GiplWriter.ToBytes(_written[name]());
    if (Environment.GetEnvironmentVariable("UPDATE_GIPL_VOLUMES") is { Length: > 0 } folder) {
      File.WriteAllBytes(Path.Combine(folder, name), bytes);
      Assert.Ignore("Written for capture_oracle.py.");
    }

    Assert.That(VolumeGzip.IsGzip(bytes), Is.EqualTo(name.EndsWith(".gz")));
    _Compare(GiplReader.FromBytes(bytes), _Expected().Single(e => e.Name == name));
  }

  // ------------------------------------------------------------------------------------------
  // What SimpleITK cannot check
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void WholeNumbersOf32Bits_AreRead() {
    // ITK 5.4 refuses these ("Pixel Type Unknown"); make_fixtures.py laid them out with numpy.
    var ints = _Read("int.gipl");
    Assert.That((ints.ImageType, ints.Width, ints.Height, ints.Depth), Is.EqualTo((GiplImageType.Int, 3, 3, 2)));
    Assert.That(Enumerable.Range(0, 18).Select(i => ints[i % 3, i / 3 % 3, i / 9]), Is.EqualTo(Enumerable.Range(0, 18).Select(static i => (double)(i * 123457 - 1000000))));

    var uints = _Read("uint.gipl");
    Assert.That((uints.ImageType, uints.Width, uints.Height), Is.EqualTo((GiplImageType.UInt, 4, 2)));
    Assert.That(Enumerable.Range(0, 8).Select(i => uints[i % 4, i / 4]), Is.EqualTo(Enumerable.Range(0, 8).Select(static i => (double)(uint)(i * 536870911L))));
  }

  [Test]
  [Category("Unit")]
  public void AMask_IsShownBlackAndWhite_AndComesBackAMask() {
    var mask = _Read("binary.gipl");
    Assert.That(mask.ImageType, Is.EqualTo(GiplImageType.Binary));
    var picture = GiplFile.ToRawImage(mask);
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.Gray16));
    for (var i = 0; i < 33; ++i)
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(picture.PixelData.AsSpan(i * 2)), Is.EqualTo(i % 3 == 0 ? 65535 : 0));

    var again = GiplFile.FromRawImage(FormatRegistry.Read(FormatRegistry.Write(picture, ImageFormat.Png)!)!);
    Assert.That((again.ImageType, again.Voxels), Is.EqualTo((GiplImageType.Binary, mask.Voxels)));
  }

  [Test]
  [Category("Unit")]
  public void TheHeader_IsKeptField_ByField() {
    var file = _Read("short.gipl");
    Assert.That(System.Text.Encoding.ASCII.GetString(file.PatientText).TrimEnd('\0'), Is.EqualTo("No Patient Information"));
    Assert.That(file.Magic, Is.EqualTo(GiplHeader.Magic));
    Assert.That(file.IsCompressed, Is.False);
    Assert.That(_Read("float.gipl.gz").IsCompressed, Is.True);

    var changed = new GiplFile {
      Width = 2, Height = 1, ImageType = GiplImageType.UChar, Voxels = [1, 2], PatientText = "someone"u8.ToArray(), Matrix = Enumerable.Range(1, 20).Select(static i => (float)i).ToArray(),
      Orientation = 9, Flag2 = 3, Minimum = 1, Maximum = 2, PixelValueOffset = 0.5f, PixelValueCalibration = 2, InterSliceGap = 0.25f, UserDefined = 7, Magic = GiplHeader.Magic2,
      TrailingData = [9, 9],
    };
    var back = GiplReader.FromBytes(GiplWriter.ToBytes(changed));
    Assert.That(System.Text.Encoding.ASCII.GetString(back.PatientText).TrimEnd('\0'), Is.EqualTo("someone"));
    Assert.That((back.Orientation, back.Flag2, back.Minimum, back.Maximum, back.PixelValueOffset, back.PixelValueCalibration, back.InterSliceGap, back.UserDefined, back.Magic),
      Is.EqualTo(((byte)9, (byte)3, 1.0, 2.0, 0.5f, 2f, 0.25f, 7f, GiplHeader.Magic2)));
    Assert.That(back.Matrix, Is.EqualTo(changed.Matrix));
    Assert.That(back.TrailingData, Is.EqualTo(new byte[] { 9, 9 }));
  }

  // ------------------------------------------------------------------------------------------
  // Pictures
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void EverySliceOfEveryFrame_IsAnImage() {
    var file = _Read("double4d.gipl");
    Assert.That(GiplFile.ImageCount(file), Is.EqualTo(4));
    var images = Enumerable.Range(0, 4).Select(i => GiplFile.ToRawImage(file, i)).ToList();
    Assert.That(images.Select(static i => (i.Width, i.Height)), Is.All.EqualTo((3, 2)));
    Assert.That(() => GiplFile.ToRawImage(file, 4), Throws.TypeOf<ArgumentOutOfRangeException>());

    // Spread over the whole volume, so the lowest is black in the first slice and the highest white in the last.
    Assert.That(BinaryPrimitives.ReadUInt16BigEndian(images[0].PixelData), Is.EqualTo(0));
    Assert.That(BinaryPrimitives.ReadUInt16BigEndian(images[3].PixelData.AsSpan(10)), Is.EqualTo(65535));
  }

  [TestCase("uchar.gipl", PixelFormat.Gray8)]
  [TestCase("ushort.gipl", PixelFormat.Gray16)]
  [TestCase("short.gipl", PixelFormat.Gray16)]
  [Category("Unit")]
  public void BytesAndWords_AreShownAsTheyAre(string name, PixelFormat format) {
    var file = _Read(name);
    var picture = GiplFile.ToRawImage(file);
    Assert.That(picture.Format, Is.EqualTo(format));
    if (file.ImageType is GiplImageType.UChar or GiplImageType.UShort)
      Assert.That(picture.PixelData, Is.EqualTo(file.Voxels[..picture.PixelData.Length]));
  }

  [Test]
  [Category("Unit")]
  public void ASlice_SurvivesBeingAPng() {
    foreach (var name in new[] { "uchar.gipl", "short.gipl", "ushort.gipl", "char.gipl", "int.gipl" }) {
      var file = _Read(name);
      var again = GiplFile.FromRawImage(FormatRegistry.Read(FormatRegistry.Write(GiplFile.ToRawImage(file), ImageFormat.Png)!)!);
      Assert.That(again.ImageType, Is.EqualTo(file.ImageType), name);
      Assert.That(again.Voxels, Is.EqualTo(file.Voxels[..again.Voxels.Length]), name);
    }

    var floats = _Read("float.gipl.gz");
    var close = GiplFile.FromRawImage(FormatRegistry.Read(FormatRegistry.Write(GiplFile.ToRawImage(floats), ImageFormat.Png)!)!);
    Assert.That(close.ImageType, Is.EqualTo(GiplImageType.Float));
    for (var i = 0; i < 35; ++i)
      Assert.That(close[i % 7, i / 7], Is.EqualTo(floats[i % 7, i / 7]).Within(0.05));
  }

  [TestCase(1, PixelFormat.Gray8, 1)]
  [TestCase(7, PixelFormat.Gray8, 1)]
  [TestCase(3, PixelFormat.Gray16, 2)]
  [TestCase(5, PixelFormat.GrayF32, 4)]
  [Category("Unit")]
  public void APicture_ComesBackAsItWent(int size, PixelFormat format, int bytes) {
    var picture = _Picture(size, size + 1, format, bytes, static i => (byte)(i * 37 + 1));
    foreach (var extension in new[] { ".gipl", ".gipl.gz" }) {
      var file = _FromPicture(picture, extension);
      var data = GiplWriter.ToBytes(file);
      Assert.That(VolumeGzip.IsGzip(data), Is.EqualTo(extension.EndsWith(".gz")));
      var back = GiplReader.FromBytes(data);
      if (format == PixelFormat.GrayF32)
        Assert.That(Enumerable.Range(0, size * (size + 1)).Select(i => (float)back[i % size, i / size]),
          Is.EqualTo(Enumerable.Range(0, size * (size + 1)).Select(i => BinaryPrimitives.ReadSingleLittleEndian(picture.PixelData.AsSpan(i * 4)))));
      else
        Assert.That(GiplFile.ToRawImage(back).PixelData, Is.EqualTo(picture.PixelData));
    }
  }

  [Test]
  [Category("Unit")]
  public void ColoursBecomeGrey() {
    var file = GiplFile.FromRawImage(_Picture(2, 1, PixelFormat.Rgb24, 3, static i => (byte)(i < 3 ? 255 : 0)));
    Assert.That((file.ImageType, file.Voxels[0], file.Voxels[1]), Is.EqualTo((GiplImageType.UChar, (byte)255, (byte)0)));
  }

  // ------------------------------------------------------------------------------------------
  // Refusals
  // ------------------------------------------------------------------------------------------

  private static byte[] _Changed(string fixture, Action<byte[]> change) {
    var data = _Unpacked(_Bytes(fixture));
    change(data);
    return data;
  }

  private static IEnumerable<TestCaseData> Broken() {
    static TestCaseData Case(string name, Func<byte[]> data) => new TestCaseData(data).SetName($"{{m}}({name})");

    yield return Case("empty", static () => []);
    yield return Case("half a header", static () => _Bytes("uchar.gipl")[..200]);
    yield return Case("the header alone", static () => _Bytes("uchar.gipl")[..256]);
    yield return Case("a voxel missing", static () => _Bytes("uchar.gipl")[..^1]);
    yield return Case("another magic", static () => _Changed("uchar.gipl", static d => d[255] ^= 1));
    yield return Case("the extended header", static () => _Changed("uchar.gipl", static d => BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(252), 815)));
    yield return Case("little-endian magic", static () => _Changed("uchar.gipl", static d => BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(252), GiplHeader.Magic)));
    yield return Case("complex floats", static () => _Changed("uchar.gipl", static d => BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(8), 192)));
    yield return Case("vectors", static () => _Changed("uchar.gipl", static d => BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(8), 68)));
    yield return Case("a type there is not", static () => _Changed("uchar.gipl", static d => BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(8), 2)));
    yield return Case("as large as can be stated", static () => _Changed("double4d.gipl", static d => d.AsSpan(0, 8).Fill(0xFF)));
    yield return Case("gzip that cannot hold what it states", static () => VolumeGzip.Pack(_Changed("uchar.gipl", static d => BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(4), 9000))));
    yield return Case("gzip cut off", static () => _Bytes("float.gipl.gz")[..200]);
    yield return Case("gzip damaged inside", static () => {
      var data = _Bytes("float.gipl.gz");
      data.AsSpan(60, 40).Fill(0xFF);
      return data;
    });
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenVolumes_AreRefused(Func<byte[]> data)
    => Assert.That(() => GiplReader.FromBytes(data()), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  [Test]
  [Category("Unit")]
  public void WhatCannotBeWritten_IsRefused() {
    static void Refuses(GiplFile file) => Assert.That(() => GiplWriter.ToBytes(file), Throws.ArgumentException);

    Refuses(new() { Width = 2, Height = 2, Voxels = [1] });
    Refuses(new() { Width = 0, Height = 2 });
    Refuses(new() { Width = 70000, Height = 1, Voxels = new byte[70000] });
    Refuses(new() { Width = 1, Height = 1, Voxels = [1], ImageType = (GiplImageType)192 });
  }

  // ------------------------------------------------------------------------------------------
  // Detection and header
  // ------------------------------------------------------------------------------------------

  [TestCase("uchar.gipl", 8, "None", 1)]
  [TestCase("float.gipl.gz", 16, "GZip", 3)]
  [TestCase("double4d.gipl", 16, "None", 4)]
  [TestCase("binary.gipl", 16, "None", 1)]
  [Category("Unit")]
  public void TheHeaderReader_AgreesWithTheDecode(string name, int bits, string compression, int frames) {
    var data = _Bytes(name);
    var image = GiplFile.ToRawImage(GiplReader.FromBytes(data));
    var info = new ImageInfo(image.Width, image.Height, bits, "Grayscale", compression, frames);
    Assert.That(GiplFile.ReadImageInfo(data), Is.EqualTo(info));
    Assert.That(image.PixelData.Length * 8, Is.EqualTo(image.Width * image.Height * bits));
    if (compression == "None")
      Assert.That(GiplFile.ReadImageInfo(data.AsSpan(0, 100)), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void ShortHeadersAndZeros_AreNoSignature() {
    Assert.That(GiplFile.MatchesSignature(_Bytes("uchar.gipl").AsSpan(0, 64)), Is.Null);
    Assert.That(GiplFile.MatchesSignature(new byte[256]), Is.Null);
    Assert.That(GiplFile.MatchesSignature(VolumeGzip.Pack(new byte[400])), Is.Null);
    Assert.That(GiplFile.MatchesSignature(_Bytes("float.gipl.gz")), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesUnderTheseNames_AreNotTaken() {
    var folder = Directory.CreateTempSubdirectory("gipl");
    try {
      var picture = _Picture(8, 8, PixelFormat.Rgb24, 3, static i => (byte)(i * 5));
      foreach (var extension in FormatRegistry.AllExtensions(ImageFormat.Gipl))
        foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
          var file = new FileInfo(Path.Combine(folder.FullName, format + extension));
          File.WriteAllBytes(file.FullName, FormatRegistry.Write(picture, format)!);
          Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
          Assert.That(() => GiplReader.FromFile(file), Throws.TypeOf<InvalidDataException>());
        }
    } finally {
      folder.Delete(true);
    }
  }
}
