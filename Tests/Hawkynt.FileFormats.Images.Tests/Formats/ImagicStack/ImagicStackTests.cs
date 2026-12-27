using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.ImagicStack.Tests;

[TestFixture]
public sealed class ImagicStackTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "ImagicStackFixtures", name);

  private static ImagicStackFile _Read(string name) => ImagicStackReader.FromFile(new(_Fixture(name + ".hed")));

  private static ImagicStackFile _Again(ImagicStackFile file) => ImagicStackReader.FromPair(ImagicStackWriter.HeaderBytes(file), ImagicStackWriter.ImageBytes(file));

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray(),
  };

  private static string _Little(ImagicStackFile file) {
    var component = file.DataType switch {
      ImagicStackDataType.Pack => 1,
      ImagicStackDataType.Intg => 2,
      ImagicStackDataType.Dble or ImagicStackDataType.Lrge => 8,
      _ => 4,
    };
    var copy = file.Voxels.ToArray();
    if (file.IsBigEndian && component > 1)
      for (var at = 0; at + component <= copy.Length; at += component)
        Array.Reverse(copy, at, component);
    return Convert.ToHexString(SHA256.HashData(copy)).ToLowerInvariant();
  }

  /// <summary>Writes a pair into a new folder and hands its .hed to <paramref name="check"/>.</summary>
  private static void _InFolder(Action<DirectoryInfo> check) {
    var folder = Directory.CreateTempSubdirectory("imagic");
    try {
      check(folder);
    } finally {
      folder.Delete(true);
    }
  }

  // ------------------------------------------------------------------------------------------
  // Against the layout of the IMAGIC pages and Bio-Formats
  // ------------------------------------------------------------------------------------------

  /// <summary>One line of expected.tsv.</summary>
  public sealed record Expected(string Name, int Width, int Height, int Sections, int Depth, string Type, bool IsBigEndian, string Voxels, string Readers) {
    public override string ToString() => this.Name;
  }

  private static IEnumerable<Expected> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static line => {
    var e = line.Split('\t');
    return new Expected(e[0], int.Parse(e[1]), int.Parse(e[2]), int.Parse(e[3]), int.Parse(e[4]), e[5], e[6] == "big", e[7], e[8]);
  });

  /// <summary>Pairs this package writes; Bio-Formats has read each.</summary>
  private static readonly Dictionary<string, Func<ImagicStackFile>> _written = new() {
    ["written-gray8"] = static () => ImagicStackFile.FromRawImage(_Picture(13, 9, PixelFormat.Gray8, 1, static i => (byte)(i * 7))),
    ["written-gray16"] = static () => ImagicStackFile.FromRawImage(_Picture(5, 6, PixelFormat.Gray16, 2, static i => (byte)(i * 37))),
    ["written-floats"] = static () => ImagicStackFile.FromRawImage(_Picture(6, 5, PixelFormat.GrayF32, 4, static i => (byte)(i % 4 == 3 ? 0x40 + i % 3 : i * 13))),
    ["written-volume"] = static () => new() {
      Width = 3, Height = 2, Sections = 6, Depth = 3, DataType = ImagicStackDataType.Real,
      Voxels = Enumerable.Range(0, 36).SelectMany(static i => BitConverter.GetBytes(i * 0.25f - 3)).ToArray(),
    },
  };

  private static IEnumerable<TestCaseData> Files() => _Expected().Where(static e => !_written.ContainsKey(e.Name)).Select(static e => new TestCaseData(e).SetName($"{{m}}({e.Name})"));

  private static IEnumerable<TestCaseData> WrittenFiles() => _written.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  private static void _Compare(ImagicStackFile file, Expected expected) {
    Assert.That((file.Width, file.Height, file.Sections, file.Depth, ImagicStackDataTypes.Code(file.DataType), file.IsBigEndian),
      Is.EqualTo((expected.Width, expected.Height, expected.Sections, expected.Depth, expected.Type, expected.IsBigEndian)));
    Assert.That(_Little(file), Is.EqualTo(expected.Voxels));
  }

  [TestCaseSource(nameof(Files))]
  [Category("Unit")]
  public void EverySection_IsWhereTheLayoutAndBioFormatsPutIt(Expected expected) {
    var hed = new FileInfo(_Fixture(expected.Name + ".hed"));
    var img = new FileInfo(_Fixture(expected.Name + ".img"));
    var file = ImagicStackReader.FromFile(hed);
    _Compare(file, expected);
    _Compare(ImagicStackReader.FromFile(img), expected);
    Assert.That(FormatRegistry.DetectFromFile(hed), Is.EqualTo(ImageFormat.ImagicStack));
    Assert.That(FormatRegistry.DetectFromFile(img), Is.EqualTo(ImageFormat.ImagicStack));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(hed.FullName)), Is.EqualTo(ImageFormat.ImagicStack));

    // Written again it is the same pair.
    Assert.That(ImagicStackWriter.HeaderBytes(file), Is.EqualTo(File.ReadAllBytes(hed.FullName)));
    Assert.That(ImagicStackWriter.ImageBytes(file), Is.EqualTo(File.ReadAllBytes(img.FullName)));
  }

  [TestCaseSource(nameof(WrittenFiles))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatBioFormatsReads(string name) {
    var file = _written[name]();
    if (Environment.GetEnvironmentVariable("UPDATE_IMAGIC_FILES") is { Length: > 0 } folder) {
      File.WriteAllBytes(Path.Combine(folder, name + ".hed"), ImagicStackWriter.HeaderBytes(file));
      File.WriteAllBytes(Path.Combine(folder, name + ".img"), ImagicStackWriter.ImageBytes(file));
      Assert.Ignore("Written for capture_oracle.py.");
    }

    var expected = _Expected().Single(e => e.Name == name);
    Assert.That(expected.Readers, Is.EqualTo("bioformats"));
    _Compare(_Again(file), expected);
  }

  // ------------------------------------------------------------------------------------------
  // The model
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void TheHeaderRecords_AreRead() {
    var file = _Read("stack-real");
    var first = file.Headers[0];
    Assert.That(first.Title, Is.EqualTo("four made-up particles"));
    Assert.That(first.Created, Is.EqualTo((2026, 12, 27, 13, 14, 15)));
    Assert.That(first.PixelSize, Is.EqualTo(1.5f));
    Assert.That(file.Headers[3].EulerAngles.Alpha, Is.EqualTo(13f));
    Assert.That(first.Word(ImagicStackHeader.RealType), Is.EqualTo(ImagicStackHeader.LinuxWindows));

    var big = _Read("stack-real-be");
    Assert.That((big.IsBigEndian, big.Headers[2].EulerAngles.Alpha, big.Headers[0].Word(ImagicStackHeader.RealType)), Is.EqualTo((true, 12f, ImagicStackHeader.SgiIbm)));

    var volume = _Read("volume-real");
    Assert.That((volume.Depth, volume.Objects, ImagicStackFile.ImageCount(volume)), Is.EqualTo((4, 2, 8)));

    var blocks = _Read("two-blocks");
    Assert.That((blocks.HeaderBlocks, blocks.Headers[1].Bytes.Length), Is.EqualTo((2, 2048)));
  }

  [Test]
  [Category("Unit")]
  public void ComplexDensities_AreShownByTheirMagnitude() {
    var file = _Read("stack-comp");
    var page = ImagicStackFile.ToRawImage(file, 1);
    Assert.That((page.Width, page.Height, page.Format), Is.EqualTo((4, 4, PixelFormat.Gray16)));
    Assert.That(page.Metadata!.TextEntries!.Single(static e => e.Keyword == "IMAGIC.DataType").Text, Is.EqualTo("ComplexFloat32"));
  }

  [Test]
  [Category("Unit")]
  public void BytesAreShownAsTheyAre_SignedNumbersSpread() {
    var pack = _Read("one-pixel");
    Assert.That(ImagicStackFile.ToRawImage(pack).PixelData, Is.EqualTo(new byte[] { 200 }));
    var intg = ImagicStackFile.ToRawImage(_Read("stack-intg"));
    Assert.That(intg.Metadata!.TextEntries!.Select(static e => e.Keyword), Is.EquivalentTo(new[] { "IMAGIC.DataType", "IMAGIC.Lowest", "IMAGIC.Highest" }));
  }

  [TestCase(PixelFormat.Gray8, 1, 1, ImagicStackDataType.Pack)]
  [TestCase(PixelFormat.Gray8, 1, 17, ImagicStackDataType.Pack)]
  [TestCase(PixelFormat.Gray16, 2, 1, ImagicStackDataType.Real)]
  [TestCase(PixelFormat.Gray16, 2, 17, ImagicStackDataType.Real)]
  [Category("Unit")]
  public void Pictures_ComeBackAsTheyWere(PixelFormat format, int bytes, int size, ImagicStackDataType type) {
    var picture = _Picture(size, size + 2, format, bytes, static i => (byte)(i * 7 + 1));
    var file = ImagicStackFile.FromRawImage(picture);
    Assert.That(file.DataType, Is.EqualTo(type));
    Assert.That(ImagicStackFile.ToRawImage(_Again(file)).PixelData, Is.EqualTo(picture.PixelData));
  }

  [TestCase("stack-intg", ImagicStackDataType.Intg)]
  [TestCase("stack-long", ImagicStackDataType.Long)]
  [TestCase("stack-intg-be", ImagicStackDataType.Intg)]
  [Category("Unit")]
  public void SignedNumbers_SurviveBeingAPng(string name, ImagicStackDataType type) {
    var file = _Read(name);
    var png = FormatRegistry.Write(ImagicStackFile.ToRawImage(file), ImageFormat.Png)!;
    var back = ImagicStackFile.FromRawImage(FormatRegistry.Read(png)!);
    Assert.That((back.DataType, back.IsBigEndian), Is.EqualTo((type, false)));
    var count = file.Width * file.Height;
    var size = type == ImagicStackDataType.Intg ? 2 : 4;
    for (var i = 0; i < count; ++i) {
      var original = file.Voxels.AsSpan(i * size, size).ToArray();
      if (file.IsBigEndian)
        Array.Reverse(original);
      Assert.That(back.Voxels.AsSpan(i * size, size).ToArray(), Is.EqualTo(original), $"density {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void APairWrittenByPath_HasBothHalves_WhicheverIsNamed() {
    var picture = _Picture(4, 3, PixelFormat.Gray8, 1, static i => (byte)(i * 20));
    foreach (var name in new[] { "byheader.hed", "byimage.img", "UPPER.IMG" })
      _InFolder(folder => {
        var target = new FileInfo(Path.Combine(folder.FullName, name));
        FormatIO.WriteToFile<ImagicStackFile>(picture, target);
        Assert.That(folder.GetFiles().Length, Is.EqualTo(2), name);
        Assert.That(FormatRegistry.DetectFromFile(target), Is.EqualTo(ImageFormat.ImagicStack), name);
        Assert.That(ImagicStackFile.ToRawImage(ImagicStackReader.FromFile(target)).PixelData, Is.EqualTo(picture.PixelData), name);
      });
  }

  [Test]
  [Category("Unit")]
  public void AHeaderAlone_CannotBeRead() {
    var hed = File.ReadAllBytes(_Fixture("stack-real.hed"));
    Assert.That(() => ImagicStackReader.FromSpan(hed), Throws.TypeOf<InvalidDataException>().With.Message.Contains("file path"));
    _InFolder(folder => {
      var lonely = new FileInfo(Path.Combine(folder.FullName, "lonely.hed"));
      File.WriteAllBytes(lonely.FullName, hed);
      Assert.That(() => ImagicStackReader.FromFile(lonely), Throws.TypeOf<FileNotFoundException>());
    });
  }

  // ------------------------------------------------------------------------------------------
  // Refusals, header and detection
  // ------------------------------------------------------------------------------------------

  private static (byte[] Hed, byte[] Img) _Pair(string name) => (File.ReadAllBytes(_Fixture(name + ".hed")), File.ReadAllBytes(_Fixture(name + ".img")));

  private static IEnumerable<TestCaseData> Broken() {
    TestCaseData Case(string label, Func<(byte[], byte[])> pair) => new TestCaseData(pair).SetName($"{{m}}({label})");
    yield return Case("cut .hed", static () => { var (h, i) = _Pair("stack-real"); return (h[..2000], i); });
    yield return Case("cut .img", static () => { var (h, i) = _Pair("stack-real"); return (h, i[..^1]); });
    yield return Case("a billion sections", static () => { var (h, i) = _Pair("stack-real"); BitConverter.GetBytes(1 << 30).CopyTo(h, 4); return (h, i); });
    yield return Case("unknown type", static () => { var (h, i) = _Pair("stack-real"); "FLOT"u8.CopyTo(h.AsSpan(56)); return (h, i); });
    yield return Case("sections of two sizes", static () => { var (h, i) = _Pair("stack-real"); BitConverter.GetBytes(3).CopyTo(h, 1024 + 52); return (h, i); });
    yield return Case("sections of two types", static () => { var (h, i) = _Pair("stack-real"); "INTG"u8.CopyTo(h.AsSpan(2048 + 56)); return (h, i); });
    yield return Case("not whole volumes", static () => { var (h, i) = _Pair("volume-real"); BitConverter.GetBytes(3).CopyTo(h, 240); return (h, i); });
    yield return Case("VAX floats", static () => { var (h, i) = _Pair("stack-real"); BitConverter.GetBytes(ImagicStackHeader.VaxVms).CopyTo(h, 272); return (h, i); });
    yield return Case("no width", static () => { var (h, i) = _Pair("stack-real"); BitConverter.GetBytes(0).CopyTo(h, 52); return (h, i); });
    yield return Case("a Hi-Eddi picture", static () => (new byte[9218], new byte[16]));
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenPairs_AreRefused(Func<(byte[] Hed, byte[] Img)> pair) {
    var (hed, img) = pair();
    Assert.That(() => ImagicStackReader.FromPair(hed, img), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);
  }

  [Test]
  [Category("Unit")]
  public void WhatCannotBeWritten_IsRefused() {
    static void Refuses(ImagicStackFile file) => Assert.That(() => ImagicStackWriter.HeaderBytes(file), Throws.TypeOf<InvalidDataException>());

    Refuses(new() { Width = 2, Height = 2, DataType = ImagicStackDataType.Pack, Voxels = [1] });
    Refuses(new() { Width = 0, Height = 2 });
    Refuses(new() { Width = 1, Height = 1, Sections = 3, Depth = 2, DataType = ImagicStackDataType.Pack, Voxels = [1, 2, 3] });
    Refuses(new() { Width = 1, Height = 1, DataType = (ImagicStackDataType)42, Voxels = [1] });
    Refuses(new() { Width = 1, Height = 1, DataType = ImagicStackDataType.Pack, HeaderBlocks = 0, Voxels = [1] });
    var big = _Read("stack-intg-be");
    Refuses(new() { Width = big.Width, Height = big.Height, Sections = big.Sections, DataType = big.DataType, Headers = big.Headers, Voxels = big.Voxels });
  }

  [TestCase("stack-real", 7, 5, 16, 4)]
  [TestCase("stack-pack", 12, 4, 8, 2)]
  [TestCase("stack-intg-be", 3, 8, 16, 2)]
  [Category("Unit")]
  public void TheHeaderReader_AgreesWithTheDecode(string name, int width, int height, int bits, int frames) {
    var file = _Read(name);
    var image = ImagicStackFile.ToRawImage(file);
    Assert.That((image.Width, image.Height, image.PixelData.Length * 8 / (width * height), ImagicStackFile.ImageCount(file)), Is.EqualTo((width, height, bits, frames)));
    var hed = File.ReadAllBytes(_Fixture(name + ".hed"));
    Assert.That(ImagicStackFile.ReadImageInfo(hed), Is.EqualTo(new ImageInfo(width, height, bits, "Grayscale", "None", frames)));
    Assert.That(ImagicStackFile.ReadImageInfo(hed.AsSpan(0, 32)), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesUnderTheseNames_AreNotTaken() {
    var picture = _Picture(8, 8, PixelFormat.Rgb24, 3, static i => (byte)(i * 5));
    _InFolder(folder => {
      foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp })
        foreach (var extension in new[] { ".hed", ".img" }) {
          var file = new FileInfo(Path.Combine(folder.FullName, format + extension));
          File.WriteAllBytes(file.FullName, FormatRegistry.Write(picture, format)!);
          Assert.That(FormatRegistry.DetectFromFile(file), Is.Not.EqualTo(ImageFormat.ImagicStack), file.Name);
          Assert.That(() => ImagicStackReader.FromFile(file), Throws.InstanceOf<IOException>().Or.InstanceOf<InvalidDataException>());
        }
    });
  }
}
