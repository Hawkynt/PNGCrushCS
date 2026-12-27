using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Mrc;
using Hawkynt.FileFormats.Images;

namespace FileFormat.DeltaVision.Tests;

[TestFixture]
public sealed class DeltaVisionTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "DeltaVisionFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static DeltaVisionFile _Read(string name) => DeltaVisionReader.FromFile(new(_Fixture(name)));

  private static DeltaVisionFile _Again(DeltaVisionFile file) => DeltaVisionReader.FromBytes(DeltaVisionWriter.ToBytes(file));

  private static string _Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

  /// <summary>How many bytes one number of a sample has, the part that is turned round between byte orders.</summary>
  private static int _Component(DeltaVisionPixelType type) => type switch {
    DeltaVisionPixelType.Byte => 1,
    DeltaVisionPixelType.Short or DeltaVisionPixelType.EmTomography or DeltaVisionPixelType.UShort or DeltaVisionPixelType.ComplexShort => 2,
    _ => 4,
  };

  private static byte[] _Little(byte[] data, int component, bool isBigEndian) {
    var copy = data.ToArray();
    if (isBigEndian && component > 1)
      for (var at = 0; at + component <= copy.Length; at += component)
        Array.Reverse(copy, at, component);
    return copy;
  }

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray(),
  };

  // ------------------------------------------------------------------------------------------
  // Against mrc and Bio-Formats
  // ------------------------------------------------------------------------------------------

  /// <summary>One line of expected.tsv.</summary>
  public sealed record Expected(
    string Name, int Width, int Height, int Sections, int PixelType, int Z, int Waves, int Times, int Sequence, bool IsBigEndian,
    string Voxels, string Extended, string LastPlane, string Readers) {

    public override string ToString() => this.Name;
  }

  private static IEnumerable<Expected> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static line => {
    var e = line.Split('\t');
    return new Expected(e[0], int.Parse(e[1]), int.Parse(e[2]), int.Parse(e[3]), int.Parse(e[4]), int.Parse(e[5]), int.Parse(e[6]), int.Parse(e[7]),
      int.Parse(e[8]), e[9] == "big", e[10], e[11], e[12], e[13]);
  });

  private static string? _PathOf(string name)
    => new[] { _Fixture(name), Path.Combine(Environment.GetEnvironmentVariable("MEDICAL_CORPUS") ?? "", name) }.FirstOrDefault(File.Exists);

  /// <summary>Files this package writes; mrc and Bio-Formats have read each.</summary>
  private static readonly Dictionary<string, Func<DeltaVisionFile>> _written = new() {
    ["written-gray8.dv"] = static () => DeltaVisionFile.FromRawImage(_Picture(13, 9, PixelFormat.Gray8, 1, static i => (byte)(i * 7))),
    ["written-gray16.dv"] = static () => DeltaVisionFile.FromRawImage(_Picture(5, 6, PixelFormat.Gray16, 2, static i => (byte)(i * 37))),
    ["written-floats.dv"] = static () => DeltaVisionFile.FromRawImage(_Picture(6, 5, PixelFormat.GrayF32, 4, static i => (byte)(i % 4 == 3 ? 0x40 + i % 3 : i * 13))),
    ["written-wzt-be.dv"] = static () => new() {
      Width = 3, Height = 2, Sections = 12, Wavelengths = 2, Times = 3, Sequence = DeltaVisionSequence.Wzt, PixelType = DeltaVisionPixelType.Short,
      IsBigEndian = true, Voxels = Enumerable.Range(0, 72).SelectMany(static i => BitConverter.GetBytes((short)(i * 911 - 30000)).Reverse()).ToArray(),
      ExtendedIntegers = 1, ExtendedFloats = 2,
      ExtendedHeader = Enumerable.Range(0, 36).SelectMany(static i => BitConverter.GetBytes(i % 3 == 0 ? i : BitConverter.SingleToInt32Bits(i * 0.5f)).Reverse()).ToArray(),
    },
  };

  private static IEnumerable<TestCaseData> Files() => _Expected().Where(static e => !_written.ContainsKey(e.Name)).Select(static e => new TestCaseData(e).SetName($"{{m}}({e.Name})"));

  private static IEnumerable<TestCaseData> WrittenFiles() => _written.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  private static void _Compare(DeltaVisionFile file, Expected expected) {
    Assert.That((file.Width, file.Height, file.Sections, (int)file.PixelType, file.ZSections, file.Wavelengths, file.Times, (int)file.Sequence, file.IsBigEndian),
      Is.EqualTo((expected.Width, expected.Height, expected.Sections, expected.PixelType, expected.Z, expected.Waves, expected.Times, expected.Sequence, expected.IsBigEndian)));

    var component = _Component(file.PixelType);
    Assert.That(_Sha(_Little(file.Voxels, component, file.IsBigEndian)), Is.EqualTo(expected.Voxels));

    var perSection = (file.ExtendedIntegers + file.ExtendedFloats) * 4;
    if (expected.Extended == "-")
      Assert.That(perSection == 0 || file.ExtendedHeader.Length == 0, Is.True);
    else {
      var sections = Math.Min(file.Sections, file.ExtendedHeader.Length / perSection);
      Assert.That(_Sha(_Little(file.ExtendedHeader[..(sections * perSection)], 4, file.IsBigEndian)), Is.EqualTo(expected.Extended));
    }

    // Bio-Formats' plane of the last z, wavelength and time, its first row the section's last.
    if (!expected.Readers.Contains("bioformats"))
      return;

    var section = file.SectionOf(file.ZSections - 1, file.Wavelengths - 1, file.Times - 1);
    var row = file.Width * component * (file.PixelType is DeltaVisionPixelType.Complex or DeltaVisionPixelType.ComplexShort ? 2 : 1);
    var plane = file.Voxels[(section * row * file.Height)..((section + 1) * row * file.Height)];
    var flipped = Enumerable.Range(0, file.Height).SelectMany(y => plane[((file.Height - 1 - y) * row)..((file.Height - y) * row)]).ToArray();
    Assert.That(_Sha(_Little(flipped, component, file.IsBigEndian)), Is.EqualTo(expected.LastPlane));
  }

  [TestCaseSource(nameof(Files))]
  [Category("Unit")]
  public void EverySection_AgreesWithMrcAndBioFormats(Expected expected) {
    if (_PathOf(expected.Name) is not { } path) {
      Assert.Ignore($"MEDICAL_CORPUS does not point at a folder with {expected.Name}.");
      return;
    }

    var file = DeltaVisionReader.FromFile(new(path));
    _Compare(file, expected);
    var data = File.ReadAllBytes(path);
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.DeltaVision));
    Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.EqualTo(ImageFormat.DeltaVision));

    // Written again it is the same file.
    Assert.That(DeltaVisionWriter.ToBytes(file), Is.EqualTo(data));
  }

  [TestCaseSource(nameof(WrittenFiles))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatMrcAndBioFormatsRead(string name) {
    var bytes = DeltaVisionWriter.ToBytes(_written[name]());
    if (Environment.GetEnvironmentVariable("UPDATE_DV_FILES") is { Length: > 0 } folder) {
      File.WriteAllBytes(Path.Combine(folder, name), bytes);
      Assert.Ignore("Written for capture_oracle.py.");
    }

    var expected = _Expected().Single(e => e.Name == name);
    Assert.That(expected.Readers, Does.Contain("bioformats"));
    _Compare(DeltaVisionReader.FromBytes(bytes), expected);
  }

  // ------------------------------------------------------------------------------------------
  // The model
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void TheHeaderAndTheExtendedHeader_AreRead() {
    var file = _Read("ztw-uint16.dv");
    var header = file.Header!;
    Assert.That(header.Wavelengths, Is.EqualTo(new short[] { 525, 632 }));
    Assert.That(header.TitleLines, Is.EqualTo(new[] { "made-up ZTW" }));
    Assert.That(header.PixelSpacing.X, Is.EqualTo(0.1f));
    Assert.That(header.PixelSpacing.Z, Is.EqualTo(0.25f));
    Assert.That((file.ExtendedIntegers, file.ExtendedFloats, file.ExtendedHeader.Length), Is.EqualTo((8, 32, 2048)), "mrc rounds the extended header to 1 KiB");
    Assert.That(file.ExtendedInteger(3, 2), Is.EqualTo(302));
    Assert.That(file.ExtendedFloat(3, 4), Is.EqualTo(5f));
    Assert.That((file.ExtendedInteger(0, 8), file.ExtendedFloat(13, 0)), Is.EqualTo(((int?)null, (float?)null)));

    // The big-endian copy says the same.
    var big = _Read("ztw-uint16-be.dv");
    Assert.That((big.IsBigEndian, big.Header!.Wavelengths, big.ExtendedFloat(3, 4)), Is.EqualTo((true, header.Wavelengths, (float?)5f)));
    Assert.That(Enumerable.Range(0, 12).Select(i => DeltaVisionFile.ToRawImage(big, i).PixelData),
      Is.EqualTo(Enumerable.Range(0, 12).Select(i => DeltaVisionFile.ToRawImage(file, i).PixelData)));

    var five = _Read("five-waves.dv").Header!;
    Assert.That(five.Wavelengths, Is.EqualTo(new short[] { 400, 450, 500, 550, 600 }));
    Assert.That(five.IntensityRange(4).Max, Is.GreaterThan(five.IntensityRange(4).Min), "the fifth range is not beside the others");
  }

  [TestCase(DeltaVisionSequence.Ztw)]
  [TestCase(DeltaVisionSequence.Wzt)]
  [TestCase(DeltaVisionSequence.Zwt)]
  [Category("Unit")]
  public void EverySection_HasItsOwnZWavelengthAndTime(DeltaVisionSequence sequence) {
    var file = new DeltaVisionFile { Width = 1, Height = 1, Sections = 24, Wavelengths = 3, Times = 2, Sequence = sequence, PixelType = DeltaVisionPixelType.Byte, Voxels = new byte[24] };
    var seen = new HashSet<int>();
    for (var z = 0; z < 4; ++z)
      for (var w = 0; w < 3; ++w)
        for (var t = 0; t < 2; ++t) {
          var section = file.SectionOf(z, w, t);
          Assert.That(seen.Add(section), Is.True);
          Assert.That(file.CoordinatesOf(section), Is.EqualTo((z, w, t)));
        }

    // The IVE manual's first sections.
    Assert.That(file.CoordinatesOf(1), Is.EqualTo(sequence == DeltaVisionSequence.Wzt ? (0, 1, 0) : (1, 0, 0)));
    Assert.That(file.CoordinatesOf(4), Is.EqualTo(sequence switch {
      DeltaVisionSequence.Ztw => (0, 0, 1),
      DeltaVisionSequence.Wzt => (1, 1, 0),
      _ => (0, 1, 0),
    }));
  }

  [Test]
  [Category("Unit")]
  public void APage_HasItsFirstRowAtTheBottom() {
    var file = _Read("uint8.dv");
    var page = DeltaVisionFile.ToRawImage(file);
    Assert.That((page.Width, page.Height, page.Format), Is.EqualTo((9, 3, PixelFormat.Gray8)));
    Assert.That(page.PixelData[18..], Is.EqualTo(file.Voxels[..9]));
    Assert.That(page.PixelData[..9], Is.EqualTo(file.Voxels[18..]));
  }

  [Test]
  [Category("Unit")]
  public void SignedWordsAndFractions_AreSpread_UnsignedWordsShownAsTheyAre() {
    Assert.That(DeltaVisionFile.ToRawImage(_Read("ztw-uint16.dv")).Format, Is.EqualTo(PixelFormat.Gray16));
    var signed = DeltaVisionFile.ToRawImage(_Read("wzt-int16.dv"));
    Assert.That(signed.Metadata!.TextEntries!.Select(static e => e.Keyword), Is.EquivalentTo(new[] { "DV.DataType", "DV.Lowest", "DV.Highest" }));
    Assert.That(DeltaVisionFile.ImageCount(_Read("zwt-float.dv")), Is.EqualTo(8));
    var complex = DeltaVisionFile.ToRawImage(_Read("complex.dv"));
    Assert.That((complex.Width, complex.Height), Is.EqualTo((3, 4)));
  }

  [TestCase(PixelFormat.Gray8, 1, 1)]
  [TestCase(PixelFormat.Gray8, 1, 17)]
  [TestCase(PixelFormat.Gray16, 2, 1)]
  [TestCase(PixelFormat.Gray16, 2, 17)]
  [Category("Unit")]
  public void Pictures_ComeBackAsTheyWere(PixelFormat format, int bytes, int size) {
    var picture = _Picture(size, size + 2, format, bytes, static i => (byte)(i * 7 + 1));
    var file = DeltaVisionFile.FromRawImage(picture);
    Assert.That(file.PixelType, Is.EqualTo(format == PixelFormat.Gray8 ? DeltaVisionPixelType.Byte : DeltaVisionPixelType.UShort));
    var back = DeltaVisionFile.ToRawImage(_Again(file));
    Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void SignedWords_SurviveBeingAPng() {
    var file = _Read("wzt-int16.dv");
    for (var section = 0; section < file.Sections; ++section) {
      var png = FormatRegistry.Write(DeltaVisionFile.ToRawImage(file, section), ImageFormat.Png)!;
      var back = DeltaVisionFile.FromRawImage(FormatRegistry.Read(png)!);
      Assert.That(back.PixelType, Is.EqualTo(DeltaVisionPixelType.Short));
      var sectionBytes = file.Width * file.Height * 2;
      Assert.That(back.Voxels, Is.EqualTo(file.Voxels[(section * sectionBytes)..((section + 1) * sectionBytes)]));
    }
  }

  [Test]
  [Category("Unit")]
  public void ANewFile_GetsTheRangeOfEachWavelength() {
    var file = new DeltaVisionFile {
      Width = 2, Height = 1, Sections = 2, Wavelengths = 2, Sequence = DeltaVisionSequence.Wzt, PixelType = DeltaVisionPixelType.Byte, Voxels = [1, 9, 20, 30],
    };
    var header = _Again(file).Header!;
    Assert.That(header.IntensityRange(0), Is.EqualTo((1f, 9f)));
    Assert.That(header.IntensityRange(1), Is.EqualTo((20f, 30f)));
  }

  // ------------------------------------------------------------------------------------------
  // Refusals, header and detection
  // ------------------------------------------------------------------------------------------

  private static byte[] _Changed(string name, Action<byte[]> change) {
    var data = _Bytes(name);
    change(data);
    return data;
  }

  private static IEnumerable<TestCaseData> Broken() {
    yield return new TestCaseData(new Func<byte[]>(static () => _Bytes("uint8.dv")[..1000])).SetName("{m}(cut in the header)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Bytes("uint8.dv")[..^1])).SetName("{m}(cut in the samples)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Changed("uint8.dv", static d => BitConverter.GetBytes(1 << 30).CopyTo(d, 8)))).SetName("{m}(a billion sections)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Changed("uint8.dv", static d => BitConverter.GetBytes(int.MaxValue).CopyTo(d, 92)))).SetName("{m}(an endless extended header)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Changed("uint8.dv", static d => d[12] = 101))).SetName("{m}(4-bit samples)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Changed("uint8.dv", static d => d[12] = 9))).SetName("{m}(unknown pixel type)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Changed("uint8.dv", static d => d[182] = 3))).SetName("{m}(unknown sequence)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Changed("int32.dv", static d => d[196] = 3))).SetName("{m}(sections that are not z x waves)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Changed("uint8.dv", static d => d[96] = 0))).SetName("{m}(no dvid)");
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenFiles_AreRefused(Func<byte[]> data)
    => Assert.That(() => DeltaVisionReader.FromBytes(data()), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  [Test]
  [Category("Unit")]
  public void WhatCannotBeWritten_IsRefused() {
    static void Refuses(DeltaVisionFile file) => Assert.That(() => DeltaVisionWriter.ToBytes(file), Throws.TypeOf<InvalidDataException>());

    Refuses(new() { Width = 2, Height = 2, PixelType = DeltaVisionPixelType.Byte, Voxels = [1] });
    Refuses(new() { Width = 0, Height = 2 });
    Refuses(new() { Width = 1, Height = 1, PixelType = (DeltaVisionPixelType)9, Voxels = [1] });
    Refuses(new() { Width = 1, Height = 1, Sections = 3, Wavelengths = 2, PixelType = DeltaVisionPixelType.Byte, Voxels = [1, 2, 3] });
    Refuses(new() { Width = 1, Height = 1, PixelType = DeltaVisionPixelType.Byte, Sequence = (DeltaVisionSequence)5, Voxels = [1] });
    var big = _Read("ztw-uint16-be.dv");
    Refuses(new() { Width = big.Width, Height = big.Height, Sections = big.Sections, Wavelengths = 2, Times = 2, Header = big.Header, Voxels = big.Voxels });
  }

  [TestCase("ztw-uint16.dv", 7, 6, 16, 12)]
  [TestCase("uint8.dv", 9, 3, 8, 1)]
  [TestCase("zwt-float.dv", 5, 4, 16, 8)]
  [Category("Unit")]
  public void TheHeaderReader_AgreesWithTheDecode(string name, int width, int height, int bits, int frames) {
    var data = _Bytes(name);
    var file = DeltaVisionReader.FromBytes(data);
    var image = DeltaVisionFile.ToRawImage(file);
    Assert.That((image.Width, image.Height, image.PixelData.Length * 8 / (width * height), DeltaVisionFile.ImageCount(file)), Is.EqualTo((width, height, bits, frames)));
    Assert.That(DeltaVisionFile.ReadImageInfo(data.AsSpan(0, 1024)), Is.EqualTo(new ImageInfo(width, height, bits, "Grayscale", "None", frames)));
    Assert.That(DeltaVisionFile.ReadImageInfo(data.AsSpan(0, 64)), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void AnMrcFile_IsNotTakenForDeltaVision() {
    // MRC2014 with a dvid in its unused bytes is still MRC: it says MAP at 208.
    var mrc = MrcWriter.ToBytes(new MrcFile { Width = 4, Height = 3, Sections = 1, Mode = 0, ExtendedHeader = [], PixelData = new byte[12] });
    mrc[96] = 0xA0;
    mrc[97] = 0xC0;
    Assert.That(DeltaVisionFile.MatchesSignature(mrc), Is.Null);
    Assert.That(FormatRegistry.DetectFromBytes(mrc), Is.Not.EqualTo(ImageFormat.DeltaVision));
    var folder = Directory.CreateTempSubdirectory("mrc");
    try {
      var path = Path.Combine(folder.FullName, "map.mrc");
      File.WriteAllBytes(path, mrc);
      Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.EqualTo(ImageFormat.Mrc));
    } finally {
      folder.Delete(true);
    }

    // And a DeltaVision file is not MRC to the MRC reader's signature.
    Assert.That(FormatRegistry.DetectFromBytes(_Bytes("zwt-float.dv")), Is.EqualTo(ImageFormat.DeltaVision));
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesUnderTheseNames_AreNotTaken() {
    var folder = Directory.CreateTempSubdirectory("dv");
    try {
      var picture = _Picture(8, 8, PixelFormat.Rgb24, 3, static i => (byte)(i * 5));
      foreach (var extension in FormatRegistry.AllExtensions(ImageFormat.DeltaVision))
        foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
          var file = new FileInfo(Path.Combine(folder.FullName, format + extension));
          File.WriteAllBytes(file.FullName, FormatRegistry.Write(picture, format)!);
          Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
          Assert.That(() => DeltaVisionReader.FromFile(file), Throws.TypeOf<InvalidDataException>());
        }
    } finally {
      folder.Delete(true);
    }
  }
}
