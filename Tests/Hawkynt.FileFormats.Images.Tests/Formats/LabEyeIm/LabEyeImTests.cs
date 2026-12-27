using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.LabEyeIm.Tests;

[TestFixture]
public sealed class LabEyeImTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "LabEyeImFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static LabEyeImFile _Read(string name) => LabEyeImReader.FromBytes(_Bytes(name));

  private static string _Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

  private static RawImage _Picture(PixelFormat format, int bytesPerPixel, int width = 7, int height = 5, Func<int, byte>? sample = null) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample ?? (static i => (byte)(i * 37 + 11))).ToArray(),
  };

  /// <summary>Every pixel as red, green, blue and alpha, so that pictures of different layouts can be compared.</summary>
  private static byte[] _Rgba(RawImage image) => image.EnsureFormat(PixelFormat.Rgba32).PixelData[..(image.Width * image.Height * 4)];

  // ------------------------------------------------------------------------------------------
  // Against Pillow
  // ------------------------------------------------------------------------------------------

  /// <summary>One line of what Pillow 13.0.0 reads: a frame of a file.</summary>
  public sealed record Expected(string Name, int Frame, string Mode, int Width, int Height, int Frames, string Samples, string Rgba) {

    public override string ToString() => $"{this.Name}#{this.Frame}";
  }

  private static IEnumerable<Expected> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static line => {
    var e = line.Split('\t');
    return new Expected(e[0], int.Parse(e[1]), e[2], int.Parse(e[3]), int.Parse(e[4]), int.Parse(e[5]), e[6], e[7]);
  });

  /// <summary>Index images without a palette, which Pillow draws black and this package draws in the greys of their indices.</summary>
  private static readonly HashSet<string> _drawnOtherwise = ["b2.im"];

  private static IEnumerable<TestCaseData> Frames() => _Expected().Select(static e => new TestCaseData(e).SetName($"{{m}}({e})"));

  [TestCaseSource(nameof(Frames))]
  [Category("Unit")]
  public void EveryFrame_AgreesWithPillow(Expected expected) {
    var path = _Fixture(expected.Name);
    var file = LabEyeImReader.FromFile(new(path));
    Assert.That((file.Mode, file.Width, file.Height, file.FrameCount), Is.EqualTo((expected.Mode, expected.Width, expected.Height, expected.Frames)));
    Assert.That(_Sha(LabEyeImFile.Samples(file, expected.Frame)), Is.EqualTo(expected.Samples));

    var picture = LabEyeImFile.ToRawImage(file, expected.Frame);
    Assert.That((picture.Width, picture.Height), Is.EqualTo((expected.Width, expected.Height)));
    if (expected.Rgba != "-" && !_drawnOtherwise.Contains(expected.Name))
      Assert.That(_Sha(_Rgba(picture)), Is.EqualTo(expected.Rgba));

    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(path)), Is.EqualTo(ImageFormat.LabEyeIm));
    Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.EqualTo(ImageFormat.LabEyeIm));
  }

  [Test]
  [Category("Unit")]
  public void FourBitIndicesWithAColouredTable_KeepTheirFourBits() {
    // Pillow turns the raw mode into one byte a pixel as soon as the table has colour, and then finds the file too
    // short; the samples are four bits a pixel all the same.
    var file = _Read("b4.im");
    Assert.That(file.Mode, Is.EqualTo("P"));
    var data = file.Data.AsSpan(16, 4).ToArray();
    var samples = LabEyeImFile.Samples(file, 0);
    // The top row is the last of the file's four-byte rows.
    Assert.That(samples[..4], Is.EqualTo(new[] { (byte)(data[0] >> 4), (byte)(data[0] & 15), (byte)(data[1] >> 4), (byte)(data[1] & 15) }));
    var picture = LabEyeImFile.ToRawImage(file);
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.Indexed8));
    Assert.That(picture.Palette![(samples[0] * 3)..(samples[0] * 3 + 3)], Is.EqualTo(new[] { file.Lut![samples[0]], file.Lut[samples[0] + 256], file.Lut[samples[0] + 512] }));
  }

  [Test]
  [Category("Unit")]
  public void PillowsOwnFile_IsReadWithItsHeader() {
    var file = _Read("hopper.im");
    Assert.That(file.ImageType, Is.EqualTo("RGB image"));
    Assert.That(file[LabEyeImFile.NameKey], Is.EqualTo("/Users/andrewmurray/Desktop/hopper.im"));
    Assert.That(LabEyeImFile.ToRawImage(file).Format, Is.EqualTo(PixelFormat.Rgb24));
  }

  [Test]
  [Category("Unit")]
  public void EveryFrame_IsAnImage() {
    var file = _Read("frames.im");
    Assert.That(LabEyeImFile.ImageCount(file), Is.EqualTo(3));
    var frames = Enumerable.Range(0, 3).Select(i => LabEyeImFile.ToRawImage(file, i).PixelData).ToList();
    Assert.That(frames.Distinct(new ByteArrayComparer()).Count(), Is.EqualTo(3));
    // Rows are stored bottom row first.
    Assert.That(frames[2][..7], Is.EqualTo(file.Data[98..105]));
    Assert.That(file[LabEyeImFile.ScaleKey], Is.EqualTo("2,3"));
    Assert.That(() => LabEyeImFile.ToRawImage(file, 3), Throws.InstanceOf<ArgumentOutOfRangeException>());
  }

  [Test]
  [Category("Unit")]
  public void Comments_AreKeptInOrder() => Assert.That(_Read("l5.im").Comments, Is.EqualTo(new[] { "five bits", "bottom row first" }));

  [Test]
  [Category("Unit")]
  public void NumbersAreSpread_AndTheirRangeTravelsWithThePicture() {
    var picture = LabEyeImFile.ToRawImage(_Read("pil-f.im"));
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.Gray16));
    var words = picture.PixelData.Chunk(2).Select(static w => w[0] << 8 | w[1]).ToArray();
    Assert.That((words.Min(), words.Max()), Is.EqualTo((0, 65535)));
    var entries = picture.Metadata!.TextEntries!.ToDictionary(static e => e.Keyword, static e => e.Text);
    Assert.That((entries["IM.Lowest"], entries["IM.Highest"]), Is.EqualTo(("-9.5", "16")));
  }

  private sealed class ByteArrayComparer : IEqualityComparer<byte[]> {
    public bool Equals(byte[]? x, byte[]? y) => x.AsSpan().SequenceEqual(y);
    public int GetHashCode(byte[] obj) => obj.Length;
  }

  // ------------------------------------------------------------------------------------------
  // Writing
  // ------------------------------------------------------------------------------------------

  private static IEnumerable<TestCaseData> PillowFiles()
    => Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "LabEyeImFixtures"), "pil-*.im").Select(static p => Path.GetFileName(p))
      .Append("hopper.im").Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  [TestCaseSource(nameof(PillowFiles))]
  [Category("Unit")]
  public void WhatPillowWrote_IsWrittenBackByteForByte(string name)
    => Assert.That(LabEyeImWriter.ToBytes(_Read(name)), Is.EqualTo(_Bytes(name)));

  [TestCase("frames.im")]
  [TestCase("l5.im")]
  [TestCase("b4.im")]
  [TestCase("short-header.im")]
  [Category("Unit")]
  public void WhatWasRead_SurvivesBeingWritten(string name) {
    var file = _Read(name);
    var again = LabEyeImReader.FromBytes(LabEyeImWriter.ToBytes(file));
    Assert.That((again.ImageType, again.Width, again.Height, again.FrameCount), Is.EqualTo((file.ImageType, file.Width, file.Height, file.FrameCount)));
    Assert.That(again.Data, Is.EqualTo(file.Data));
    Assert.That(again.Lut, Is.EqualTo(file.Lut));
    Assert.That(again.HeaderLines, Is.EqualTo(file.HeaderLines));
  }

  /// <summary>Pictures the writer is given; Pillow read what it made of each (expected.tsv, written-*.im).</summary>
  private static readonly Dictionary<string, Func<RawImage>> _written = new() {
    ["written-gray8.im"] = static () => _Picture(PixelFormat.Gray8, 1),
    ["written-gray16.im"] = static () => _Picture(PixelFormat.Gray16, 2),
    ["written-float.im"] = static () => _Picture(PixelFormat.GrayF32, 4, sample: static i => (byte)(i % 4 == 3 ? 0x41 : i * 13)),
    ["written-graya.im"] = static () => _Picture(PixelFormat.GrayAlpha16, 2),
    ["written-rgb.im"] = static () => _Picture(PixelFormat.Rgb24, 3),
    ["written-rgba.im"] = static () => _Picture(PixelFormat.Rgba32, 4),
    ["written-bilevel.im"] = static () => new() {
      Width = 9, Height = 3, Format = PixelFormat.Indexed8, PixelData = Enumerable.Range(0, 27).Select(static i => (byte)(i % 3 == 0 ? 1 : 0)).ToArray(),
      Palette = [0, 0, 0, 255, 255, 255], PaletteCount = 2,
    },
    ["written-indexed.im"] = static () => new() {
      Width = 7, Height = 5, Format = PixelFormat.Indexed8, PixelData = Enumerable.Range(0, 35).Select(static i => (byte)(i % 5)).ToArray(),
      Palette = [10, 20, 30, 200, 0, 0, 0, 200, 0, 0, 0, 200, 255, 255, 0], PaletteCount = 5,
    },
    ["written-indexed-alpha.im"] = static () => new() {
      Width = 7, Height = 5, Format = PixelFormat.Indexed8, PixelData = Enumerable.Range(0, 35).Select(static i => (byte)(i % 3)).ToArray(),
      Palette = [10, 20, 30, 200, 0, 0, 0, 200, 0], PaletteCount = 3, AlphaTable = [255, 128, 0],
    },
    ["written-1x1.im"] = static () => _Picture(PixelFormat.Rgb24, 3, 1, 1),
  };

  private static IEnumerable<TestCaseData> Written() => _written.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  [TestCaseSource(nameof(Written))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatPillowRead(string name) {
    var picture = _written[name]();
    var bytes = LabEyeImWriter.ToBytes(LabEyeImFile.FromRawImage(picture));
    if (Environment.GetEnvironmentVariable("UPDATE_IM_WRITTEN") is { Length: > 0 } folder)
      File.WriteAllBytes(Path.Combine(folder, name), bytes);

    Assert.That(bytes, Is.EqualTo(_Bytes(name)), "expected.tsv holds what Pillow read from the committed file; capture it anew if the writer changed on purpose.");

    // And what is read back is the picture that was written.
    var back = LabEyeImFile.ToRawImage(LabEyeImReader.FromBytes(bytes));
    if (picture.Format == PixelFormat.GrayF32)
      Assert.That(LabEyeImFile.Samples(LabEyeImReader.FromBytes(bytes), 0), Is.EqualTo(picture.PixelData));
    else if (picture.Format == PixelFormat.Gray16)
      Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
    else
      Assert.That(_Rgba(back), Is.EqualTo(_Rgba(picture)));
  }

  /// <summary>A Python that can import Pillow, or null.</summary>
  private static string? _Pillow() {
    var python = Environment.GetEnvironmentVariable("PILLOW_PYTHON") is { Length: > 0 } configured && File.Exists(configured) ? configured
      : OperatingSystem.IsWindows() ? "python" : "python3";
    try {
      using var process = Process.Start(new ProcessStartInfo(python, ["-I", "-W", "ignore", "-c", "import PIL.ImImagePlugin"]) { RedirectStandardError = true, RedirectStandardOutput = true });
      if (process == null)
        return null;

      process.WaitForExit(20_000);
      return process.ExitCode == 0 ? python : null;
    } catch (Exception) {
      return null;
    }
  }

  [Test]
  [Category("Integration")]
  public void Pillow_ReadsWhatTheWriterWrites() {
    if (_Pillow() is not { } python) {
      Assert.Inconclusive("No Python with Pillow below 15 here; PILLOW_PYTHON can name one. expected.tsv holds what it read.");
      return;
    }

    var folder = Directory.CreateTempSubdirectory("im-pillow");
    try {
      var expected = _Expected().Where(static e => e.Frame == 0).ToDictionary(static e => e.Name);
      foreach (var (name, picture) in _written) {
        var path = Path.Combine(folder.FullName, name);
        File.WriteAllBytes(path, LabEyeImWriter.ToBytes(LabEyeImFile.FromRawImage(picture())));
        using var process = Process.Start(new ProcessStartInfo(python, ["-I", _Fixture("capture_oracle.py"), path]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(20_000);
        Assert.That(process.ExitCode, Is.Zero, name + ": " + process.StandardError.ReadToEnd());
        var e = output.Trim().Split('\t');
        Assert.That(e[6], Is.EqualTo(expected[name].Samples), name);
        Assert.That(e[7], Is.EqualTo(expected[name].Rgba), name);
      }
    } finally {
      folder.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void WhatCannotBeWritten_IsRefused() {
    var good = LabEyeImFile.FromRawImage(_Picture(PixelFormat.Gray8, 1));
    static void Refuses(LabEyeImFile file) => Assert.That(() => LabEyeImWriter.ToBytes(file), Throws.ArgumentException);

    Refuses(new() { Width = 2, Height = 2, Data = [1] });
    Refuses(new() { Width = 0, Height = 2 });
    Refuses(new() { ImageType = "RLB image", Width = 1, Height = 1, Data = [1, 2, 3] });
    Refuses(new() { ImageType = "Sepia image", Width = 1, Height = 1, Data = [1] });
    Refuses(new() { Width = 1, Height = 1, Data = [1], Lut = new byte[700] });
    Refuses(new() { Width = 7, Height = 5, Data = good.Data, HeaderLines = [new(LabEyeImFile.CommentKey, new string('x', 95))] });
    Refuses(new() { Width = 7, Height = 5, Data = good.Data, HeaderLines = [new("Bad:key", "x")] });
    Refuses(new() { Width = 7, Height = 5, Data = good.Data, HeaderLines = [new(LabEyeImFile.CommentKey, "two\nlines")] });
  }

  // ------------------------------------------------------------------------------------------
  // Refusals
  // ------------------------------------------------------------------------------------------

  private static byte[] _Header(string text) => Encoding.ASCII.GetBytes(text);

  private static IEnumerable<TestCaseData> Broken() {
    static TestCaseData Case(string name, Func<byte[]> data) => new TestCaseData(data).SetName($"{{m}}({name})");

    yield return Case("empty", static () => []);
    yield return Case("no line end in the first 100 bytes", static () => new byte[600]);
    yield return Case("no key IM knows", static () => _Header("Colour: blue\r\n\x1a").Concat(new byte[512 * 512]).ToArray());
    yield return Case("a line too long", static () => _Header("Image type: Greyscale image\r\nComment: " + new string('x', 100) + "\r\n\x1a"));
    yield return Case("a line that is no key and value", static () => _Header("Image type: Greyscale image\r\n...\r\n\x1a"));
    yield return Case("a type IM does not define", static () => _Header("Image type: Sepia image\r\nImage size (x*y): 1*1\r\n\x1a\x01"));
    yield return Case("a type nothing can unpack", static () => _Header("Image type: RLB image\r\nImage size (x*y): 1*1\r\n\x1a\x01\x02\x03"));
    yield return Case("a size that is not two numbers", static () => _Header("Image type: Greyscale image\r\nImage size (x*y): 7.5*5\r\n\x1a"));
    yield return Case("no frames", static () => _Header("Image size (x*y): 1*1\r\nFile size (no of images): 0\r\n\x1a\x01"));
    yield return Case("as large as can be stated", static () => _Header("Image size (x*y): 2147483647*2147483647\r\nFile size (no of images): 2147483647\r\n\x1a\x01"));
    yield return Case("the header never ends", static () => _Header("Image type: Greyscale image\r\nImage size (x*y): 1*1\r\n\0\0\0"));
    yield return Case("the header cut off", static () => _Header("Image type: Greyscale image\r\nImage size (x*y): 1*1\r\n"));
    yield return Case("the table cut off", static () => _Bytes("pil-p.im")[..900]);
    yield return Case("a sample missing", static () => _Bytes("pil-rgb.im")[..^1]);
    yield return Case("a frame missing", static () => _Bytes("frames.im")[..^35]);
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenFiles_AreRefused(Func<byte[]> data)
    => Assert.That(() => LabEyeImReader.FromBytes(data()), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  // ------------------------------------------------------------------------------------------
  // Detection and header
  // ------------------------------------------------------------------------------------------

  [TestCase("pil-l.im", 8, "Grayscale", 1)]
  [TestCase("pil-1.im", 1, "Grayscale", 1)]
  [TestCase("pil-p.im", 8, "Indexed", 1)]
  [TestCase("pil-rgba.im", 32, "RGBA", 1)]
  [TestCase("pil-f.im", 16, "Grayscale", 1)]
  [TestCase("frames.im", 8, "Grayscale", 3)]
  [TestCase("b2.im", 2, "Indexed", 1)]
  [Category("Unit")]
  public void TheHeaderReader_AgreesWithTheDecode(string name, int bits, string colorMode, int frames) {
    var data = _Bytes(name);
    var file = LabEyeImReader.FromBytes(data);
    var info = new ImageInfo(file.Width, file.Height, bits, colorMode, "None", frames);
    Assert.That(LabEyeImFile.ReadImageInfo(data), Is.EqualTo(info));
    Assert.That(LabEyeImFile.ImageCount(file), Is.EqualTo(frames));
    Assert.That(LabEyeImFile.ReadImageInfo(data.AsSpan(0, 10)), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void OnlyAKnownKey_IsASignature() {
    Assert.That(LabEyeImFile.MatchesSignature("Image type: RGB image\r\nName: x"u8), Is.True);
    Assert.That(LabEyeImFile.MatchesSignature("Image siz"u8), Is.Null);
    Assert.That(LabEyeImFile.MatchesSignature("Colour: blue\r\n"u8), Is.Null);
    Assert.That(LabEyeImFile.MatchesSignature(new byte[64]), Is.Null);
    Assert.That(LabEyeImFile.MatchesSignature(_Bytes("frames.im").AsSpan(0, 64)), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesUnderThisName_AreNotTaken() {
    var folder = Directory.CreateTempSubdirectory("im");
    try {
      var picture = _Picture(PixelFormat.Rgb24, 3, 8, 8);
      foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
        var file = new FileInfo(Path.Combine(folder.FullName, format + ".im"));
        File.WriteAllBytes(file.FullName, FormatRegistry.Write(picture, format)!);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
        Assert.That(() => LabEyeImReader.FromFile(file), Throws.TypeOf<InvalidDataException>());
      }

      // An Atari Image Manager picture under the same name stays one.
      var atari = new FileInfo(Path.Combine(folder.FullName, "atari.im"));
      File.WriteAllBytes(atari.FullName, FormatRegistry.Write(_Picture(PixelFormat.Gray8, 1, 128, 128), ImageFormat.AtariImageManager)!);
      Assert.That(FormatRegistry.DetectFromFile(atari), Is.EqualTo(ImageFormat.AtariImageManager));
    } finally {
      folder.Delete(true);
    }
  }
}
