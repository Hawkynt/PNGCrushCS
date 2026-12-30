using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.WinMips.Tests;

[TestFixture]
public sealed class WinMipsTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "WinMipsFixtures", name);

  private static WinMipsFile _Read(string name) => WinMipsReader.FromFile(new(_Fixture(name)));

  /// <summary>What NConvert shows: <c>(v - low) * 255 / (high - low)</c>, truncated and clamped, the file's first row first.</summary>
  private static byte[] _AsNConvertShows(WinMipsFile file) {
    var result = new byte[file.Width * file.Height];
    for (var i = 0; i < result.Length; ++i) {
      int value = BinaryPrimitives.ReadUInt16LittleEndian(file.Samples.AsSpan(i * 2));
      result[i] = (byte)Math.Clamp((value - file.Low) * 255 / (file.High - file.Low), 0, 255);
    }

    return result;
  }

  private static IEnumerable<string[]> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static l => l.Split('\t'));

  /// <summary>Pictures this package writes; NConvert has read each (expected.tsv).</summary>
  private static readonly Dictionary<string, Func<WinMipsFile>> _written = new() {
    ["written-gray8.pic"] = static () => WinMipsFile.FromRawImage(new() {
      Width = 6, Height = 4, Format = PixelFormat.Gray8, PixelData = Enumerable.Range(0, 24).Select(static i => (byte)(i * 11)).ToArray(),
    }),
    ["written-gray16.pic"] = static () => WinMipsFile.FromRawImage(new() {
      Width = 5, Height = 3, Format = PixelFormat.Gray16, PixelData = Enumerable.Range(0, 30).Select(static i => (byte)(i * 53 + 7)).ToArray(),
    }) is var file ? new() {
      Width = file.Width, Height = file.Height, Samples = file.Samples, High = 40000, Low = 1000, BinningX = 3, BinningY = 3,
      Window = (4, 5, 19, 13), Date = "01/02/2003", Time = "04:05:06",
    } : null!,
  };

  private static IEnumerable<TestCaseData> Decoded() => _Expected().Select(static e => new TestCaseData(e[0], int.Parse(e[1]), int.Parse(e[2]), e[3]).SetName($"{{m}}({e[0]})"));

  private static IEnumerable<TestCaseData> Written() => _written.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  [TestCaseSource(nameof(Decoded))]
  [Category("Unit")]
  public void EverySample_AgreesWithNConvert(string name, int width, int height, string pixels) {
    // Given a picture NConvert has read, when it is read here, then its samples mapped as NConvert maps them are NConvert's.
    var file = _Read(name);
    Assert.That((file.Width, file.Height), Is.EqualTo((width, height)));
    Assert.That(Convert.ToHexString(_AsNConvertShows(file)), Is.EqualTo(pixels).IgnoreCase);
    Assert.That(FormatRegistry.DetectFromFile(new(_Fixture(name))), Is.EqualTo(ImageFormat.WinMips));
  }

  [TestCaseSource(nameof(Written))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatNConvertRead(string name) {
    var bytes = WinMipsWriter.ToBytes(_written[name]());
    if (Environment.GetEnvironmentVariable("WINMIPS_WRITE_FIXTURES") is { Length: > 0 } folder)
      File.WriteAllBytes(Path.Combine(folder, name), bytes);

    Assert.That(bytes, Is.EqualTo(File.ReadAllBytes(_Fixture(name))));
  }

  [Test]
  [Category("Unit")]
  public void TheIrisSample_AgreesWithNConvert() {
    // m51.pic from the IRIS distribution: its licence is not stated, so it is not committed.
    var path = Path.Combine(Environment.GetEnvironmentVariable("WINMIPS_CORPUS") ?? "", "m51 (1).pic");
    if (!File.Exists(path)) {
      Assert.Ignore("WINMIPS_CORPUS does not point at a folder with \"m51 (1).pic\".");
      return;
    }

    var data = File.ReadAllBytes(path);
    Assert.That(Convert.ToHexString(SHA256.HashData(data)), Is.EqualTo("608A0CC4DBC5BB10017BCE5531FDB2E09BA27A6F402568271E26380EBB604CEF"));
    var file = WinMipsReader.FromBytes(data);
    Assert.That((file.Width, file.Height, file.Planes, file.BinningX, file.BinningY, file.High, file.Low), Is.EqualTo((379, 466, 1, (ushort)2, (ushort)2, (ushort)1800, (ushort)0)));
    Assert.That(Convert.ToHexString(SHA256.HashData(_AsNConvertShows(file))), Is.EqualTo("E0842ACD08208783675B8F6E67096E0275D7C3817AF6D9B346DB050BB8ABD622"));
    Assert.That(WinMipsWriter.ToBytes(file), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void Header_IsRead() {
    var file = _Read("grey.pic");
    Assert.That((file.Window, file.BinningX, file.BinningY, file.Date, file.Time, file.High, file.Low),
      Is.EqualTo((((ushort)1, (ushort)2, (ushort)10, (ushort)6), (ushort)2, (ushort)2, "12/03/2001", "21:04:33.5", (ushort)3000, (ushort)200)));
  }

  [TestCase("grey.pic")]
  [TestCase("rgb.pic")]
  [TestCase("unspread.pic")]
  [Category("Unit")]
  public void ReadAndWrittenAgain_IsTheSameFile(string name)
    => Assert.That(WinMipsWriter.ToBytes(_Read(name)), Is.EqualTo(File.ReadAllBytes(_Fixture(name))));

  [Test]
  [Category("Unit")]
  public void ThePicture_HasTheFirstRowAtTheBottom_AndIsSpreadBetweenTheThresholds() {
    var file = _Read("grey.pic");
    var picture = WinMipsFile.ToRawImage(file);
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.Gray16));
    var words = picture.PixelData.Chunk(2).Select(static w => w[0] << 8 | w[1]).ToArray();

    // The file's first row (65236, 65499, 226, 489, 752) is the picture's last.
    Assert.That(words[10..], Is.EqualTo(new[] { 65535, 65535, (int)Math.Round(26 * 65535.0 / 2800), (int)Math.Round(289 * 65535.0 / 2800), (int)Math.Round(552 * 65535.0 / 2800) }));
    Assert.That(file.Sample(0, 2, 0), Is.EqualTo(65236));
  }

  [Test]
  [Category("Unit")]
  public void ThreePlanes_AreRedGreenAndBlue() {
    var file = _Read("rgb.pic");
    var picture = WinMipsFile.ToRawImage(file);
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.Rgb48));

    // Top-left pixel: the first sample of the last row of each plane, as the file stores the bottom row first.
    var expected = Enumerable.Range(0, 3).Select(p => (int)Math.Round((p * 4000 + 8 * 731) % 32768 * 65535.0 / 32767)).ToArray();
    Assert.That(picture.PixelData[..6].Chunk(2).Select(static w => w[0] << 8 | w[1]), Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void EqualThresholds_ShowTheSamplesAsTheyAre() {
    var words = WinMipsFile.ToRawImage(_Read("unspread.pic")).PixelData.Chunk(2).Select(static w => w[0] << 8 | w[1]);
    Assert.That(words, Is.EqualTo(new[] { 1000, 32767, 7, 0, 5, 65531 }));
  }

  [TestCase(PixelFormat.Gray8, 1)]
  [TestCase(PixelFormat.Gray16, 2)]
  [TestCase(PixelFormat.Rgb48, 6)]
  [Category("Unit")]
  public void Pictures_ComeBackUnchanged(PixelFormat format, int bytesPerPixel) {
    var picture = new RawImage {
      Width = 4, Height = 3, Format = format, PixelData = Enumerable.Range(0, 12 * bytesPerPixel).Select(static i => (byte)(i * 37 + 1)).ToArray(),
    };
    var back = WinMipsFile.ToRawImage(WinMipsReader.FromBytes(WinMipsWriter.ToBytes(WinMipsFile.FromRawImage(picture))));
    var expected = format == PixelFormat.Gray8 ? picture.EnsureFormat(PixelFormat.Gray16) : picture;
    Assert.That(back.Format, Is.EqualTo(expected.Format));
    Assert.That(back.PixelData, Is.EqualTo(expected.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void BrokenFiles_AreRefused() {
    var data = File.ReadAllBytes(_Fixture("grey.pic"));
    Assert.Throws<InvalidDataException>(() => WinMipsReader.FromBytes(data[..^1]));
    var planes = data.ToArray();
    planes[92] = 2;
    Assert.Throws<InvalidDataException>(() => WinMipsReader.FromBytes(planes));
    Assert.Throws<InvalidDataException>(() => WinMipsReader.FromBytes(data[..100]));
  }
}
