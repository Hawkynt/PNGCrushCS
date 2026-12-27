using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.MetaMorphStk.Tests;

[TestFixture]
public sealed class MetaMorphStkTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "MetaMorphStkFixtures", name);

  private static MetaMorphStkFile _Read(string name) => MetaMorphStkReader.FromFile(new(_Fixture(name)));

  private static Dictionary<string, JsonElement> _Expected()
    => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(_Fixture("expected.json")))!;

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, int seed) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(i => (byte)(i * 29 + seed * 71)).ToArray(),
  };

  /// <summary>Stacks this package writes; tifffile and Bio-Formats have read each (expected.json).</summary>
  private static readonly Dictionary<string, Func<MetaMorphStkFile>> _written = new() {
    ["written-gray16x3.stk"] = static () => {
      var stack = MetaMorphStkFile.FromRawImages([.. Enumerable.Range(0, 3).Select(static p => _Picture(6, 4, PixelFormat.Gray16, 2, p))]);
      return new() {
        Width = stack.Width, Height = stack.Height, BitsPerSample = 16, Planes = stack.Planes,
        PlaneInfos = [.. Enumerable.Range(0, 3).Select(static p => new MetaMorphStkPlane(3, 4, 2459000, (uint)p * 500, 2459001, 7, 500 + (uint)p * 50, 1))],
        Descriptions = ["first", "second", "third"],
        Tags = [
          MetaMorphStkTag.OfInteger(MetaMorphStkTag.AutoScale, 1), MetaMorphStkTag.OfInteger(MetaMorphStkTag.SpatialCalibration, 1),
          MetaMorphStkTag.OfFraction(MetaMorphStkTag.XCalibration, 1, 4), MetaMorphStkTag.OfFraction(MetaMorphStkTag.YCalibration, 1, 5),
          MetaMorphStkTag.OfText(MetaMorphStkTag.CalibrationUnits, "um"), MetaMorphStkTag.OfText(MetaMorphStkTag.Name, "written"),
        ],
        PlaneTags = [
          new(MetaMorphStkTag.StageLabel, [.. Enumerable.Range(0, 3).SelectMany(static p => MetaMorphStkTag.OfText(0, $"at {p}").Data)]),
          new(MetaMorphStkTag.AbsoluteZ, [.. Enumerable.Range(0, 3).SelectMany(static p => MetaMorphStkTag.OfFraction(0, (uint)p, 2).Data)]),
        ],
      };
    },
    ["written-rgb8.stk"] = static () => MetaMorphStkFile.FromRawImage(_Picture(5, 3, PixelFormat.Rgb24, 3, 1)),
    ["written-float.stk"] = static () => MetaMorphStkFile.FromRawImages([.. Enumerable.Range(0, 2).Select(static p => new RawImage {
      Width = 3, Height = 2, Format = PixelFormat.GrayF32,
      PixelData = Enumerable.Range(0, 6).SelectMany(i => BitConverter.GetBytes((p + 1) * (i - 2.5f))).ToArray(),
    })]),
  };

  private static IEnumerable<TestCaseData> Stacks() => _Expected().Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  private static IEnumerable<TestCaseData> WrittenStacks() => _written.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  private static double[]? _Numbers(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : e.EnumerateArray().Select(static v => v.GetDouble()).ToArray();

  private static void _Compare(MetaMorphStkFile file, JsonElement expected) {
    var shape = expected.GetProperty("shape").EnumerateArray().Select(static v => v.GetInt32()).ToArray();
    var planes = expected.GetProperty("planes").GetInt32();
    Assert.That(file.Planes, Has.Count.EqualTo(planes));
    Assert.That(shape[planes > 1 ? 1 : 0], Is.EqualTo(file.Height));
    Assert.That(shape[planes > 1 ? 2 : 1], Is.EqualTo(file.Width));
    var samples = file.Planes.SelectMany(static p => p).ToArray();
    Assert.That(Convert.ToHexString(SHA256.HashData(samples)).ToLowerInvariant(), Is.EqualTo(expected.GetProperty("sha256").GetString()));
    Assert.That(file.Name, Is.EqualTo(expected.GetProperty("name").GetString()));
    Assert.That(file.CalibrationUnits, Is.EqualTo(expected.GetProperty("units").GetString()));
    if (expected.GetProperty("xCalibration").ValueKind == JsonValueKind.Number)
      Assert.That(file.XCalibration, Is.EqualTo(expected.GetProperty("xCalibration").GetDouble()));
    if (expected.GetProperty("yCalibration").ValueKind == JsonValueKind.Number)
      Assert.That(file.YCalibration, Is.EqualTo(expected.GetProperty("yCalibration").GetDouble()));
    if (_Numbers(expected.GetProperty("zDistance")) is { } z)
      Assert.That(file.PlaneInfos.Select(static p => p.ZDistance), Is.EqualTo(z));
    if (_Numbers(expected.GetProperty("wavelengths")) is { } w)
      Assert.That(file.PlaneInfos.Select(static p => p.Wavelength), Is.EqualTo(w));
    else
      Assert.That(file.HasWavelengths, Is.False);

    // Every stack written here has UIC1, UIC3 and UIC4, so Bio-Formats sees all of its planes.
    if (expected.GetProperty("bioFormats") is { ValueKind: JsonValueKind.Object } seen && file.HasWavelengths)
      Assert.That(seen.GetProperty("imageCount").GetInt32(), Is.EqualTo(planes));

    Assert.That(file.Descriptions, Is.EqualTo(expected.GetProperty("descriptions").EnumerateArray().Select(static v => v.GetString())));
    if (expected.GetProperty("stageLabels").ValueKind != JsonValueKind.Null) {
      var tag = file.Tag(MetaMorphStkTag.StageLabel)!;
      var labels = new List<string>();
      for (int i = 0, at = 0; i < planes; ++i) {
        labels.Add(MetaMorphStkTag._Text(tag.Data, at, out var end));
        at = end;
      }

      Assert.That(labels, Is.EqualTo(expected.GetProperty("stageLabels").EnumerateArray().Select(static v => v.GetString())));
    }

    if (_Numbers(expected.GetProperty("stagePositions")) is { } positions) {
      var data = file.Tag(MetaMorphStkTag.StagePosition)!.Data;
      var fractions = Enumerable.Range(0, positions.Length).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i * 8)) / (double)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i * 8 + 4)));
      Assert.That(fractions, Is.EqualTo(positions));
    }

    if (_Numbers(expected.GetProperty("absoluteZ")) is { } absolute) {
      var data = file.Tag(MetaMorphStkTag.AbsoluteZ)!.Data;
      Assert.That(Enumerable.Range(0, planes).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i * 8)) / (double)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i * 8 + 4))), Is.EqualTo(absolute));
    }

    if (expected.GetProperty("created").ValueKind != JsonValueKind.Null)
      Assert.That(file.PlaneInfos.Select(static p => p.Created!.Value.ToString("yyyy-MM-ddTHH:mm:ss.fff000000")),
        Is.EqualTo(expected.GetProperty("created").EnumerateArray().Select(static v => v.GetString())));
    if (expected.GetProperty("createTime").GetString() is { } created)
      Assert.That(file.Tag(MetaMorphStkTag.CreateTime)!.Time, Is.EqualTo(DateTime.Parse(created, System.Globalization.CultureInfo.InvariantCulture)));
    if (expected.GetProperty("imageProperty").GetString() is { } property)
      Assert.That(System.Text.Encoding.Latin1.GetString(file.Tag(36)!.Data), Does.EndWith(property));

    // Bio-Formats counts planes only with a UIC4 tag; where it saw all of a grey stack, it saw the same samples.
    if (expected.GetProperty("bioFormats") is { ValueKind: JsonValueKind.Object } bf) {
      Assert.That((bf.GetProperty("width").GetInt32(), bf.GetProperty("height").GetInt32()), Is.EqualTo((file.Width, file.Height)));
      if (bf.GetProperty("imageCount").GetInt32() == planes && file.SamplesPerPixel == 1)
        Assert.That(bf.GetProperty("sha256").GetString(), Is.EqualTo(expected.GetProperty("sha256").GetString()));
    }
  }

  // ------------------------------------------------------------------------------------------
  // Against tifffile and Bio-Formats
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(Stacks))]
  [Category("Unit")]
  public void EveryPlaneAndTag_AgreesWithTifffile(string name) {
    // Given a stack tifffile has read, when it is read here, then planes, samples and tags are what tifffile read.
    var path = _Fixture(name);
    _Compare(MetaMorphStkReader.FromFile(new(path)), _Expected()[name]);
    Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.EqualTo(ImageFormat.MetaMorphStk));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(path)), Is.EqualTo(ImageFormat.MetaMorphStk));
  }

  [TestCaseSource(nameof(WrittenStacks))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatTifffileRead(string name) {
    // Given a stack made here, when it is written, then it is the file tifffile and Bio-Formats read.
    var bytes = MetaMorphStkWriter.ToBytes(_written[name]());
    if (Environment.GetEnvironmentVariable("STK_WRITE_FIXTURES") is { Length: > 0 } folder)
      File.WriteAllBytes(Path.Combine(folder, name), bytes);

    Assert.That(bytes, Is.EqualTo(File.ReadAllBytes(_Fixture(name))));
  }

  [TestCaseSource(nameof(Stacks))]
  [Category("Unit")]
  public void ReadAndWrittenAgain_KeepsPlanesAndTags(string name) {
    var file = _Read(name);
    var again = MetaMorphStkReader.FromBytes(MetaMorphStkWriter.ToBytes(file));
    Assert.That(again.Planes, Is.EqualTo(file.Planes));
    // A stack without wavelengths gets 0/1 for each plane.
    Assert.That(again.HasWavelengths, Is.True);
    Assert.That(again.PlaneInfos, Is.EqualTo(file.HasWavelengths ? file.PlaneInfos : file.PlaneInfos.Select(static p => p with { WavelengthDenominator = 1 })));
    Assert.That(again.Descriptions, Is.EqualTo(file.Descriptions));
    Assert.That(again.Tags.Select(static t => (t.Id, Convert.ToHexString(t.Data))), Is.EqualTo(file.Tags.Select(static t => (t.Id, Convert.ToHexString(t.Data)))));
    Assert.That(again.PlaneTags.Select(static t => (t.Id, Convert.ToHexString(t.Data))), Is.EqualTo(file.PlaneTags.Select(static t => (t.Id, Convert.ToHexString(t.Data)))));
    Assert.That((again.Width, again.Height, again.SamplesPerPixel, again.BitsPerSample, again.SampleFormat),
      Is.EqualTo((file.Width, file.Height, file.SamplesPerPixel, file.BitsPerSample, file.SampleFormat)));
  }

  // ------------------------------------------------------------------------------------------
  // Pictures
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void EveryPlane_IsAnImage() {
    var file = _Read("zseries16.stk");
    Assert.That(MetaMorphStkFile.ImageCount(file), Is.EqualTo(3));
    var third = MetaMorphStkFile.ToRawImage(file, 2);
    Assert.That((third.Width, third.Height, third.Format), Is.EqualTo((7, 5, PixelFormat.Gray16)));
    var words = third.PixelData.Chunk(2).Select(static w => w[0] << 8 | w[1]);
    Assert.That(words, Is.EqualTo(Enumerable.Range(0, 35).Select(static i => (2 * 20011 + i * 997) % 65536)));
  }

  [Test]
  [Category("Unit")]
  public void ColourAndFloatingPoint_AreShownAsTheyAre() {
    var rgb = _Read("rgb8.stk");
    Assert.That(MetaMorphStkFile.ToRawImage(rgb).Format, Is.EqualTo(PixelFormat.Rgb24));
    Assert.That(MetaMorphStkFile.ToRawImage(rgb).PixelData, Is.EqualTo(rgb.Planes[0]));
    var floats = _Read("timeseries-float.stk");
    Assert.That(MetaMorphStkFile.ToRawImage(floats, 1).Format, Is.EqualTo(PixelFormat.GrayF32));
    Assert.That(MetaMorphStkFile.ToRawImage(floats, 1).PixelData, Is.EqualTo(floats.Planes[1]));
  }

  [Test]
  [Category("Unit")]
  public void WholeNumbers_AreSpreadOverTheStack() {
    var file = _Read("uint32.stk");
    var words = Enumerable.Range(0, 2).SelectMany(p => MetaMorphStkFile.ToRawImage(file, p).PixelData.Chunk(2).Select(static w => w[0] << 8 | w[1])).ToArray();
    Assert.That((words.Min(), words.Max(), words[0]), Is.EqualTo((0, 65535, 0)));
  }

  [TestCase(PixelFormat.Gray8, 1, 8, 1)]
  [TestCase(PixelFormat.Gray16, 2, 16, 1)]
  [TestCase(PixelFormat.Rgb24, 3, 8, 3)]
  [TestCase(PixelFormat.Rgb48, 6, 16, 3)]
  [Category("Unit")]
  public void Pictures_ComeBackAsTheyWent(PixelFormat format, int bytesPerPixel, int bits, int samples) {
    var picture = _Picture(4, 3, format, bytesPerPixel, 5);
    var file = MetaMorphStkReader.FromBytes(MetaMorphStkWriter.ToBytes(MetaMorphStkFile.FromRawImage(picture)));
    Assert.That((file.BitsPerSample, file.SamplesPerPixel), Is.EqualTo((bits, samples)));
    var back = MetaMorphStkFile.ToRawImage(file);
    Assert.That(back.Format, Is.EqualTo(format));
    Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void PlainTiffs_AreNotClaimed() {
    var tiff = FileFormat.Tiff.TiffWriter.ToBytes(FileFormat.Tiff.TiffFile.FromRawImage(_Picture(4, 3, PixelFormat.Gray8, 1, 0)));
    Assert.That(FormatRegistry.DetectFromBytes(tiff), Is.EqualTo(ImageFormat.Tiff));
    Assert.Throws<InvalidDataException>(() => MetaMorphStkReader.FromBytes(tiff));
  }

  [Test]
  [Category("Unit")]
  public void JulianDays_AreCountedAsMetaMorphCountsThem() {
    Assert.That(MetaMorphStkTag.JulianDateTime(2451576, 54362783), Is.EqualTo(new DateTime(2000, 2, 2, 15, 6, 2, 783)));
    Assert.That(MetaMorphStkTag.JulianDateTime(MetaMorphStkWriter.Epoch, 0), Is.EqualTo(new DateTime(1970, 1, 1)));
    Assert.That(MetaMorphStkTag.JulianDateTime(1721423, 0), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void APlaneCutShort_IsRefused() {
    var bytes = File.ReadAllBytes(_Fixture("zseries16.stk"));
    Assert.Throws<InvalidDataException>(() => MetaMorphStkReader.FromBytes(bytes[..^10]));
  }
}
