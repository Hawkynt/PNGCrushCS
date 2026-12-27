using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.PrincetonSpe.Tests;

[TestFixture]
public sealed class PrincetonSpeTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "PrincetonSpeFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static PrincetonSpeFile _Read(string name) => PrincetonSpeReader.FromFile(new(_Fixture(name)));

  private static PrincetonSpeFile _Again(PrincetonSpeFile file) => PrincetonSpeReader.FromBytes(PrincetonSpeWriter.ToBytes(file));

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray(),
  };

  /// <summary>The pixels of every region of every frame, frame after frame, without what follows them.</summary>
  private static string _Digest(PrincetonSpeFile file) {
    var item = file.DataType switch {
      PrincetonSpeDataType.Byte => 1,
      PrincetonSpeDataType.Int16 or PrincetonSpeDataType.UInt16 => 2,
      PrincetonSpeDataType.Double => 8,
      _ => 4,
    };
    using var all = new MemoryStream();
    for (var f = 0; f < file.Frames; ++f) {
      var at = f * file.FrameStride;
      foreach (var region in file.Regions) {
        all.Write(file.Data, at, region.Width * region.Height * item);
        at += region.Stride;
      }
    }

    return Convert.ToHexString(SHA256.HashData(all.ToArray())).ToLowerInvariant();
  }

  // ------------------------------------------------------------------------------------------
  // Against imageio, spexread and Bio-Formats
  // ------------------------------------------------------------------------------------------

  /// <summary>One line of expected.tsv.</summary>
  public sealed record Expected(string Name, string Version, int DataType, int Frames, string Regions, string Pixels, string Readers) {
    public override string ToString() => this.Name;
  }

  private static IEnumerable<Expected> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static line => {
    var e = line.Split('\t');
    return new Expected(e[0], e[1], int.Parse(e[2]), int.Parse(e[3]), e[4], e[5], e[6]);
  });

  private static string? _PathOf(string name)
    => new[] { _Fixture(name), Path.Combine(Environment.GetEnvironmentVariable("MEDICAL_CORPUS") ?? "", name) }.FirstOrDefault(File.Exists);

  /// <summary>Files this package writes; the readers named in expected.tsv have read each.</summary>
  private static readonly Dictionary<string, Func<PrincetonSpeFile>> _written = new() {
    ["written-gray8.spe"] = static () => PrincetonSpeFile.FromRawImage(_Picture(13, 9, PixelFormat.Gray8, 1, static i => (byte)(i * 7))),
    ["written-gray16.spe"] = static () => PrincetonSpeFile.FromRawImage(_Picture(5, 6, PixelFormat.Gray16, 2, static i => (byte)(i * 37))),
    ["written-floats.spe"] = static () => PrincetonSpeFile.FromRawImage(_Picture(6, 5, PixelFormat.GrayF32, 4, static i => (byte)(i % 4 == 3 ? 0x40 + i % 3 : i * 13))),
    ["written-int16.spe"] = static () => new() {
      Version = 2.5f, DataType = PrincetonSpeDataType.Int16, Frames = 3, Regions = [new(4, 3, 24)], FrameStride = 24,
      Data = Enumerable.Range(0, 36).SelectMany(static i => BitConverter.GetBytes((short)(i * 1789 - 30000))).ToArray(),
    },
    ["written-two-regions.spe"] = static () => new() {
      DataType = PrincetonSpeDataType.UInt32, Frames = 2, Regions = [new(3, 2, 24), new(2, 2, 16)], FrameStride = 48,
      Data = Enumerable.Range(0, 2).SelectMany(static f => Enumerable.Range(0, 10).SelectMany(i => BitConverter.GetBytes((uint)(f * 100000 + i * 3)))
        .Concat(BitConverter.GetBytes((long)f * 1000))).ToArray(),
    },
  };

  private static IEnumerable<TestCaseData> Files() => _Expected().Where(static e => !_written.ContainsKey(e.Name)).Select(static e => new TestCaseData(e).SetName($"{{m}}({e.Name})"));

  private static IEnumerable<TestCaseData> WrittenFiles() => _written.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  private static void _Compare(PrincetonSpeFile file, Expected expected) {
    Assert.That(((int)file.DataType, file.Frames, string.Join("+", file.Regions.Select(static r => $"{r.Width}x{r.Height}"))),
      Is.EqualTo((expected.DataType, expected.Frames, expected.Regions)));
    Assert.That(file.Version.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(expected.Version));
    Assert.That(_Digest(file), Is.EqualTo(expected.Pixels));
  }

  [TestCaseSource(nameof(Files))]
  [Category("Unit")]
  public void EveryFrame_AgreesWithTheReaders(Expected expected) {
    if (_PathOf(expected.Name) is not { } path) {
      Assert.Ignore($"MEDICAL_CORPUS does not point at a folder with {expected.Name}.");
      return;
    }

    var file = PrincetonSpeReader.FromFile(new(path));
    _Compare(file, expected);
    Assert.That(expected.Readers.Split(',').Count(static r => r != "generator"), Is.GreaterThan(0), "no reader of its own read it");
    var data = File.ReadAllBytes(path);
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.PrincetonSpe));
    Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.EqualTo(ImageFormat.PrincetonSpe));

    // Written again it is the same file, but for a NumFrames that claimed frames the file does not have.
    var again = PrincetonSpeWriter.ToBytes(file);
    if (BitConverter.ToInt32(data, 1446) == file.Frames || file.HasFooter)
      Assert.That(again, Is.EqualTo(data));
    else
      Assert.That(BitConverter.ToInt32(again, 1446), Is.EqualTo(file.Frames));
  }

  [TestCaseSource(nameof(WrittenFiles))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatTheReadersRead(string name) {
    var bytes = PrincetonSpeWriter.ToBytes(_written[name]());
    if (Environment.GetEnvironmentVariable("UPDATE_SPE_FILES") is { Length: > 0 } folder) {
      File.WriteAllBytes(Path.Combine(folder, name), bytes);
      Assert.Ignore("Written for capture_oracle.py.");
    }

    // Two readers agree; of several regions only spexread reads more than the first.
    var expected = _Expected().Single(e => e.Name == name);
    Assert.That(expected.Readers.Split(',').Length, Is.GreaterThanOrEqualTo(expected.Regions.Contains('+') ? 1 : 2));
    _Compare(PrincetonSpeReader.FromBytes(bytes), expected);
  }

  // ------------------------------------------------------------------------------------------
  // The model
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void TheHeaderAndTheFooter_AreRead() {
    var two = _Read("spe2-uint16.spe");
    Assert.That((two.HasFooter, two.Footer.Length, two.Experiment), Is.EqualTo((false, 0, ("27Dec2026", "120000"))));

    var three = _Read("spe3-two-regions.spe");
    Assert.That(three.Regions, Is.EqualTo(new PrincetonSpeRegion[] { new(10, 4, 160), new(3, 6, 72) }));
    Assert.That(three.FrameStride, Is.EqualTo(160 + 72 + 3 * 8), "three pieces of frame metadata");
    Assert.That(three.FooterXml, Does.Contain("<GeneralInformation>"));
    Assert.That(PrincetonSpeFile.ImageCount(three), Is.EqualTo(6));

    // The frame tracking number after the second frame.
    Assert.That(BitConverter.ToInt64(three.Data, three.FrameStride + 232 + 16), Is.EqualTo(1000 + 14));
  }

  [Test]
  [Category("Unit")]
  public void ThePages_AreTheRegionsFrameAfterFrame() {
    var file = _Read("spe3-two-regions.spe");
    var page = PrincetonSpeFile.ToRawImage(file, 3);
    Assert.That((page.Width, page.Height), Is.EqualTo((3, 6)));

    // Frame 1, region 1 starts after frame 0 and region 0 of frame 1; its counts fit in 16 bits and are shown as they are.
    var first = BitConverter.ToUInt32(file.Data, file.FrameStride + 160);
    Assert.That(page.Format, Is.EqualTo(PixelFormat.Gray16));
    Assert.That((uint)(page.PixelData[0] << 8 | page.PixelData[1]), Is.EqualTo(first));
  }

  [Test]
  [Category("Unit")]
  public void CountsAreShownAsTheyAre_OtherNumbersSpread() {
    Assert.That(PrincetonSpeFile.ToRawImage(_Read("spe2-uint16.spe")).Format, Is.EqualTo(PixelFormat.Gray16));
    Assert.That(PrincetonSpeFile.ToRawImage(_Read("spe2-uint8.spe")).Format, Is.EqualTo(PixelFormat.Gray8));
    var floats = PrincetonSpeFile.ToRawImage(_Read("spe2-float.spe"));
    Assert.That(floats.Metadata!.TextEntries!.Single(static e => e.Keyword == "SPE.DataType").Text, Is.EqualTo("Float32"));
  }

  [TestCase(PixelFormat.Gray8, 1, 1)]
  [TestCase(PixelFormat.Gray8, 1, 17)]
  [TestCase(PixelFormat.Gray16, 2, 1)]
  [TestCase(PixelFormat.Gray16, 2, 17)]
  [Category("Unit")]
  public void Pictures_ComeBackAsTheyWere(PixelFormat format, int bytes, int size) {
    var picture = _Picture(size, size + 2, format, bytes, static i => (byte)(i * 7 + 1));
    var file = PrincetonSpeFile.FromRawImage(picture);
    Assert.That((file.DataType, file.Version), Is.EqualTo((PrincetonSpeDataType.UInt16, 3f)));
    // An 8-bit picture becomes counts up to 65535, as bright as it was.
    var back = PrincetonSpeFile.ToRawImage(_Again(file));
    Assert.That(back.EnsureFormat(format).PixelData, Is.EqualTo(picture.PixelData));
  }

  [TestCase("spe2-int16.spe", PrincetonSpeDataType.Int16)]
  [TestCase("spe2-int32.spe", PrincetonSpeDataType.Int32)]
  [Category("Unit")]
  public void SignedNumbers_SurviveBeingAPng(string name, PrincetonSpeDataType type) {
    var file = _Read(name);
    var png = FormatRegistry.Write(PrincetonSpeFile.ToRawImage(file), ImageFormat.Png)!;
    var back = PrincetonSpeFile.FromRawImage(FormatRegistry.Read(png)!);
    Assert.That((back.DataType, back.Version, back.HasFooter), Is.EqualTo((type, 2.5f, false)));
    var item = type == PrincetonSpeDataType.Int16 ? 2 : 4;
    var original = file.Data.AsSpan(0, file.Width * file.Height * item).ToArray();
    if (type == PrincetonSpeDataType.Int16)
      Assert.That(back.Data, Is.EqualTo(original));
    else
      for (var i = 0; i < file.Width * file.Height; ++i)
        Assert.That(BitConverter.ToInt32(back.Data, i * 4), Is.EqualTo(BitConverter.ToInt32(original, i * 4)).Within(1 + Math.Abs(BitConverter.ToInt32(original, i * 4)) / 30000));
  }

  [Test]
  [Category("Unit")]
  public void AFooterThatNoLongerFits_GetsANewDataFormat_AndKeepsTheRest() {
    var file = _Read("spe3-two-regions.spe");
    var shorter = new PrincetonSpeFile {
      Version = file.Version, DataType = file.DataType, Regions = file.Regions, Frames = 1, FrameStride = file.FrameStride,
      Data = file.Data[..file.FrameStride], Header = file.Header, Footer = file.Footer,
    };
    var again = _Again(shorter);
    Assert.That((again.Frames, again.Regions), Is.EqualTo((1, file.Regions)));
    Assert.That(again.FooterXml, Does.Contain("GeneralInformation").And.Contain("MetaBlock"));
    Assert.That(_Digest(again), Is.Not.EqualTo(_Digest(file)));
    Assert.That(again.Data, Is.EqualTo(file.Data[..file.FrameStride]));
  }

  // ------------------------------------------------------------------------------------------
  // Refusals, header and detection
  // ------------------------------------------------------------------------------------------

  private static byte[] _Changed(string name, Action<byte[]> change) {
    var data = _Bytes(name);
    change(data);
    return data;
  }

  private static byte[] _WithFooter(string name, Func<string, string> change) {
    var data = _Bytes(name);
    var at = (int)BitConverter.ToUInt64(data, 678);
    var xml = change(System.Text.Encoding.UTF8.GetString(data, at, data.Length - at));
    return data[..at].Concat(System.Text.Encoding.UTF8.GetBytes(xml)).ToArray();
  }

  private static IEnumerable<TestCaseData> Broken() {
    yield return new TestCaseData(new Func<byte[]>(static () => _Bytes("spe2-uint16.spe")[..4000])).SetName("{m}(cut in the header)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Bytes("spe2-uint16.spe")[..4200])).SetName("{m}(not one whole frame)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Changed("spe2-uint16.spe", static d => d[108] = 4))).SetName("{m}(unknown datatype)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Changed("spe2-uint16.spe", static d => d[42] = d[43] = 0))).SetName("{m}(no width)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Changed("spe3-uint16.spe", static d => BitConverter.GetBytes(1UL << 40).CopyTo(d, 678)))).SetName("{m}(footer past the end)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Changed("spe3-uint16.spe", static d => BitConverter.GetBytes(100UL).CopyTo(d, 678)))).SetName("{m}(footer in the header)");
    yield return new TestCaseData(new Func<byte[]>(static () => _WithFooter("spe3-uint16.spe", static x => x[..^20]))).SetName("{m}(footer cut)");
    yield return new TestCaseData(new Func<byte[]>(static () => _WithFooter("spe3-uint16.spe", static x => x.Replace("count=\"2\"", "count=\"2000000000\"")))).SetName("{m}(two billion frames)");
    yield return new TestCaseData(new Func<byte[]>(static () => _WithFooter("spe3-uint16.spe", static x => x.Replace("width=\"16\"", "width=\"17\"")))).SetName("{m}(region size wrong)");
    yield return new TestCaseData(new Func<byte[]>(static () => _WithFooter("spe3-uint16.spe", static x => x.Replace("MonochromeUnsigned16", "MonochromeSigned8")))).SetName("{m}(unknown pixel format)");
    yield return new TestCaseData(new Func<byte[]>(static () => _WithFooter("spe3-uint16.spe", static x => "<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]>" + x[x.IndexOf("<SpeFormat")..]))).SetName("{m}(a DTD)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Changed("spe2-uint16.spe", static d => BitConverter.GetBytes(float.NaN).CopyTo(d, 1992)))).SetName("{m}(no version)");
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenFiles_AreRefused(Func<byte[]> data)
    => Assert.That(() => PrincetonSpeReader.FromBytes(data()), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  [Test]
  [Category("Unit")]
  public void WhatCannotBeWritten_IsRefused() {
    static void Refuses(PrincetonSpeFile file) => Assert.That(() => PrincetonSpeWriter.ToBytes(file), Throws.TypeOf<InvalidDataException>());

    Refuses(new() { Regions = [new(2, 2, 8)], FrameStride = 8, Data = [1] });
    Refuses(new() { Regions = [], FrameStride = 0 });
    Refuses(new() { DataType = (PrincetonSpeDataType)4, Regions = [new(1, 1, 2)], FrameStride = 2, Data = [1, 2] });
    Refuses(new() { DataType = PrincetonSpeDataType.Int16, Regions = [new(1, 1, 2)], FrameStride = 2, Data = [1, 2] });
    Refuses(new() { Version = 2.5f, Regions = [new(1, 1, 2), new(1, 1, 2)], FrameStride = 4, Data = [1, 2, 3, 4] });
    Refuses(new() { Version = 2.5f, Regions = [new(1, 1, 2)], FrameStride = 10, Data = new byte[10] });
    Refuses(new() { Regions = [new(2, 2, 4)], FrameStride = 4, Data = new byte[4] });
  }

  [TestCase("spe2-uint16.spe", 32, 24, 16, 3)]
  [TestCase("spe2-uint8.spe", 11, 3, 8, 2)]
  [TestCase("spe3-two-regions.spe", 10, 4, 16, 6)]
  [Category("Unit")]
  public void TheHeaderReader_AgreesWithTheDecode(string name, int width, int height, int bits, int pages) {
    var data = _Bytes(name);
    var file = PrincetonSpeReader.FromBytes(data);
    var image = PrincetonSpeFile.ToRawImage(file);
    Assert.That((image.Width, image.Height, image.PixelData.Length * 8 / (width * height), PrincetonSpeFile.ImageCount(file)), Is.EqualTo((width, height, bits, pages)));
    Assert.That(PrincetonSpeFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(width, height, bits, "Grayscale", "None", pages)));
    Assert.That(PrincetonSpeFile.ReadImageInfo(data.AsSpan(0, 64)), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesUnderThisName_AreNotTaken() {
    var folder = Directory.CreateTempSubdirectory("spe");
    try {
      var picture = _Picture(8, 8, PixelFormat.Rgb24, 3, static i => (byte)(i * 5));
      foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
        var file = new FileInfo(Path.Combine(folder.FullName, format + ".spe"));
        File.WriteAllBytes(file.FullName, FormatRegistry.Write(picture, format)!);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
        Assert.That(() => PrincetonSpeReader.FromFile(file), Throws.TypeOf<InvalidDataException>());
      }
    } finally {
      folder.Delete(true);
    }
  }
}
