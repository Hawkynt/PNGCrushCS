using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Hips.Tests;

[TestFixture]
public sealed class HipsTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "HipsFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static HipsFile _Read(string name) => HipsReader.FromBytes(_Bytes(name));

  private static string _Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

  private static RawImage _Picture(PixelFormat format, int bytesPerPixel, int width = 7, int height = 5) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(static i => (byte)(i * 37 + 11)).ToArray(),
  };

  /// <summary>Every frame's greys one below the other, as hipstopgm draws a sequence.</summary>
  private static byte[] _Stacked(HipsFile file)
    => Enumerable.Range(0, file.FrameCount).SelectMany(i => HipsFile.ToRawImage(file, i).PixelData).ToArray();

  private static IEnumerable<string[]> _Rows(string table) => File.ReadLines(_Fixture(table)).Select(static l => l.Split('\t'));

  // ------------------------------------------------------------------------------------------
  // Against hipstopgm and against what the files hold by construction
  // ------------------------------------------------------------------------------------------

  private static IEnumerable<TestCaseData> OracleRows() => _Rows("expected.tsv").Select(static e => new TestCaseData(e[0], int.Parse(e[1]), int.Parse(e[2]), e[3]).SetName($"{{m}}({e[0]})"));

  [TestCaseSource(nameof(OracleRows))]
  [Category("Unit")]
  public void ByteSequences_AgreeWithHipstopgm(string name, int width, int height, string samples) {
    var file = _Read(name);
    if (samples == "refused") {
      // hipstopgm reads HIPS-1 bytes, one field a line, only; the rest is read here all the same.
      Assert.That(file.PixelFormat != HipsPixelFormat.Byte || file.IsHips2 || name == "one-line.hips", Is.True);
      return;
    }

    Assert.That((file.Width, file.Height * file.FrameCount), Is.EqualTo((width, height)));
    Assert.That(_Sha(_Stacked(file)), Is.EqualTo(samples));
  }

  private static IEnumerable<TestCaseData> SpecRows() => _Rows("spec-expected.tsv").Select(static e => new TestCaseData(e[0], int.Parse(e[1]), int.Parse(e[2]), int.Parse(e[3]), e[4]).SetName($"{{m}}({e[0]})"));

  [TestCaseSource(nameof(SpecRows))]
  [Category("Unit")]
  public void EverySample_IsWhatWasLaidOut(string name, int frames, int width, int height, string digest) {
    var file = _Read(name);
    Assert.That((file.FrameCount, file.Width, file.Height), Is.EqualTo((frames, width, height)));
    byte[] actual;
    if (file.PixelFormat is HipsPixelFormat.Rgb or HipsPixelFormat.Bgr or HipsPixelFormat.Zrgb)
      actual = HipsFile.ToRawImage(file).PixelData;
    else {
      var numbers = new List<double>();
      var size = (int)HipsFile.FrameBytes(file.PixelFormat, width, height);
      for (var frame = 0; frame < frames; ++frame)
        if (file.PixelFormat is HipsPixelFormat.PackedMsbFirst or HipsPixelFormat.PackedLsbFirst)
          numbers.AddRange(HipsFile.ToRawImage(file, frame).PixelData.Select(static b => (double)b));
        else
          for (var i = 0; i < width * height; ++i)
            numbers.Add(HipsFile.Value(file, file.Data.AsSpan(frame * size, size), i));

      actual = numbers.SelectMany(BitConverter.GetBytes).ToArray();
    }

    Assert.That(_Sha(actual), Is.EqualTo(digest));
    Assert.That(HipsFile.ReadImageInfo(_Bytes(name))?.FrameCount, Is.EqualTo(frames));

    // And written again it reads the same.
    var again = HipsReader.FromBytes(HipsWriter.ToBytes(file));
    Assert.That((again.PixelFormat, again.FrameCount, again.IsHips2, again.IsBigEndian), Is.EqualTo((file.PixelFormat, file.FrameCount, file.IsHips2, file.IsBigEndian)));
    Assert.That(again.Data, Is.EqualTo(file.Data));
    Assert.That((again.History, again.Description), Is.EqualTo((file.History, file.Description)));
    Assert.That(again.Parameters.Select(static p => (p.Name, p.Type, p.Count, p.Value, Convert.ToHexString(p.Data))),
      Is.EqualTo(file.Parameters.Select(static p => (p.Name, p.Type, p.Count, p.Value, Convert.ToHexString(p.Data)))));
  }

  [TestCase("byte.hips")]
  [TestCase("byte-one.hips")]
  [TestCase("packed.hips")]
  [TestCase("byte2.hips2")]
  [TestCase("rgb.hips2")]
  [Category("Unit")]
  public void WhatHipsWrote_IsWrittenBackByteForByte(string name) => Assert.That(HipsWriter.ToBytes(_Read(name)), Is.EqualTo(_Bytes(name)));

  [Test]
  [Category("Unit")]
  public void TheHeader_IsTakenApart() {
    var file = _Read("byte2.hips2");
    Assert.That((file.OriginalName, file.SequenceName, file.OriginalDate), Is.EqualTo(("maker", "seq", "1994-05-06")));
    Assert.That(file.Region, Is.EqualTo((4, 5, 1, 2)));
    Assert.That(file.Parameters.Select(static p => p.Name), Is.EqualTo(new[] { "ratio", "depth", "lut", "label" }));
    Assert.That(file.Parameters[3].Data, Is.EqualTo("seven"u8.ToArray()));
    Assert.That(file.Parameters[0].Value, Is.EqualTo("0.5"));
    Assert.That(_Read("byte.hips").History, Is.EqualTo("made|\\\nby hand\n"));
    Assert.That(_Read("byte.hips").Description, Is.EqualTo("three frames\nof bytes\n"));
  }

  [Test]
  [Category("Unit")]
  public void FloatsThatOnlyMakeSenseBigEndian_AreReadSo() {
    Assert.That(_Read("float-big.hips").IsBigEndian, Is.True);
    Assert.That(_Read("float.hips").IsBigEndian, Is.False);
    Assert.That(_Read("short.hips").IsBigEndian, Is.False);
  }

  [Test]
  [Category("Unit")]
  public void EveryFrame_IsAnImage() {
    var file = _Read("byte.hips");
    Assert.That(HipsFile.ImageCount(file), Is.EqualTo(3));
    Assert.That(HipsFile.ToRawImage(file, 2).PixelData, Is.EqualTo(file.Data[70..105]));
    Assert.That(() => HipsFile.ToRawImage(file, 3), Throws.InstanceOf<ArgumentOutOfRangeException>());
  }

  // ------------------------------------------------------------------------------------------
  // Writing
  // ------------------------------------------------------------------------------------------

  private static readonly Dictionary<string, Func<RawImage>> _written = new() {
    ["written-gray8.hips"] = static () => _Picture(PixelFormat.Gray8, 1),
    ["written-1x1.hips"] = static () => _Picture(PixelFormat.Gray8, 1, 1, 1),
    ["written-bilevel.hips"] = static () => new() {
      Width = 9, Height = 3, Format = PixelFormat.Indexed8, PixelData = Enumerable.Range(0, 27).Select(static i => (byte)(i % 3 == 0 ? 1 : 0)).ToArray(),
      Palette = [0, 0, 0, 255, 255, 255], PaletteCount = 2,
    },
    ["written-float.hips"] = static () => new() { Width = 3, Height = 2, Format = PixelFormat.GrayF32, PixelData = new float[] { 0, 0.5f, 1, -2, 3.25f, 100 }.SelectMany(BitConverter.GetBytes).ToArray() },
    ["written-gray16.hips"] = static () => _Picture(PixelFormat.Gray16, 2),
    ["written-rgb.hips"] = static () => _Picture(PixelFormat.Rgb24, 3),
  };

  private static IEnumerable<TestCaseData> Written() => _written.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  [TestCaseSource(nameof(Written))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatWasChecked(string name) {
    var picture = _written[name]();
    var bytes = HipsWriter.ToBytes(HipsFile.FromRawImage(picture));
    if (Environment.GetEnvironmentVariable("UPDATE_HIPS_WRITTEN") is { Length: > 0 } folder)
      File.WriteAllBytes(Path.Combine(folder, name), bytes);

    Assert.That(bytes, Is.EqualTo(_Bytes(name)), "expected.tsv holds what hipstopgm read from the committed byte files; capture anew if the writer changed on purpose.");
    var back = HipsReader.FromBytes(bytes);
    if (picture.Format == PixelFormat.GrayF32)
      Assert.That(back.Data, Is.EqualTo(picture.PixelData));
    else
      Assert.That(HipsFile.ToRawImage(back).EnsureFormat(PixelFormat.Rgba32).PixelData, Is.EqualTo(picture.EnsureFormat(PixelFormat.Rgba32).PixelData));
  }

  [Test]
  [Category("Integration")]
  public void Hipstopgm_ReadsWhatTheWriterWrites() {
    var folder = Directory.CreateTempSubdirectory("hips");
    try {
      foreach (var name in new[] { "written-gray8.hips", "written-1x1.hips" }) {
        var picture = _written[name]();
        var path = Path.Combine(folder.FullName, name);
        File.WriteAllBytes(path, HipsWriter.ToBytes(HipsFile.FromRawImage(picture)));
        Process? process;
        try {
          process = Process.Start(new ProcessStartInfo("hipstopgm", [path]) { RedirectStandardOutput = true, RedirectStandardError = true });
        } catch (System.ComponentModel.Win32Exception) {
          process = null;
        }

        if (process == null) {
          Assert.Inconclusive("Netpbm's hipstopgm is not on PATH here; expected.tsv holds what it read.");
          return;
        }

        using var pgm = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(pgm);
        process.WaitForExit(20_000);
        Assert.That(process.ExitCode, Is.Zero, name);
        Assert.That(pgm.ToArray()[^picture.PixelData.Length..], Is.EqualTo(picture.PixelData), name);
      }
    } finally {
      folder.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void WhatCannotBeWritten_IsRefused() {
    static void Refuses(HipsFile file) => Assert.That(() => HipsWriter.ToBytes(file), Throws.ArgumentException);

    Refuses(new() { Width = 2, Height = 2, Data = [1] });
    Refuses(new() { Width = 0, Height = 1 });
    Refuses(new() { Width = 1, Height = 1, Data = [1], PixelFormat = (HipsPixelFormat)5 });
    Refuses(new() { Width = 1, Height = 1, Data = [1], OriginalName = "two\nlines" });
    Refuses(new() { Width = 1, Height = 1, Data = [1], History = "two\nlines\n" });
    Refuses(new() { Width = 1, Height = 1, Data = [1], Description = "a\n.\nb\n" });
    Refuses(new() { Width = 1, Height = 1, Data = [1], IsHips2 = true, Parameters = [new("bad name", 'i', 1, "1", [])] });
    Refuses(new() { Width = 1, Height = 1, Data = [1], IsHips2 = true, Parameters = [new("lut", 's', 3, "", [1, 2])] });
  }

  // ------------------------------------------------------------------------------------------
  // Refusals
  // ------------------------------------------------------------------------------------------

  private static byte[] _Text(string text) => System.Text.Encoding.Latin1.GetBytes(text);

  private static IEnumerable<TestCaseData> Broken() {
    static TestCaseData Case(string name, Func<byte[]> data) => new TestCaseData(data).SetName($"{{m}}({name})");

    yield return Case("empty", static () => []);
    yield return Case("no line end", static () => new byte[64]);
    yield return Case("no frame count", static () => _Text("a\nb\nmany\n"));
    yield return Case("cut off in the sizes", static () => _Text("a\nb\n1\nd\n5\n7\n"));
    yield return Case("no dot", static () => _Text("a\nb\n1\nd\n5\n7\n8\n0\n0\nhistory\ndescription\n"));
    yield return Case("ASCII pixels", static () => _Text("a\nb\n1\nd\n1\n1\n8\n0\n5\n\n.\n1"));
    yield return Case("a histogram", static () => _Text("a\nb\n1\nd\n1\n1\n8\n0\n12\n\n.\n1234"));
    yield return Case("a pyramid", static () => _Bytes("byte2.hips2").Select(static b => b).ToArray()[..0].Concat(_Text("HIPS\na\nb\n1\nd\n1\n1\n1\n1\n0\n0\n50\n1\n0\n0\n0\n0\n")).ToArray());
    yield return Case("no rows", static () => _Text("a\nb\n1\nd\n0\n7\n8\n0\n0\n\n.\n"));
    yield return Case("as large as can be stated", static () => _Text("a\nb\n2147483647\nd\n2147483647\n2147483647\n8\n0\n0\n\n.\n"));
    yield return Case("a sample missing", static () => _Bytes("byte.hips")[..^1]);
    yield return Case("HIPS-2 history cut off", static () => _Text("HIPS\na\nb\n1\nd\n1\n1\n1\n1\n0\n0\n0\n1\n50\nshort"));
    yield return Case("HIPS-2 parameter of no type", static () => _Text("HIPS\na\nb\n1\nd\n1\n1\n1\n1\n0\n0\n0\n1\n0\n0\n1\nx q 1 5\n0\n\x01"));
    yield return Case("HIPS-2 binary area out of step", static () => _Text("HIPS\na\nb\n1\nd\n1\n1\n1\n1\n0\n0\n0\n1\n0\n0\n1\nx i 2 4\n8\n12345678\x01"));
    yield return Case("HIPS-2 binary area of the wrong size", static () => _Text("HIPS\na\nb\n1\nd\n1\n1\n1\n1\n0\n0\n0\n1\n0\n0\n1\nx i 2 0\n12\n123456789012\x01"));
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenFiles_AreRefused(Func<byte[]> data)
    => Assert.That(() => HipsReader.FromBytes(data()), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  // ------------------------------------------------------------------------------------------
  // Detection and header
  // ------------------------------------------------------------------------------------------

  [TestCase("byte.hips", 8, "Grayscale", 3)]
  [TestCase("float.hips", 16, "Grayscale", 1)]
  [TestCase("rgb.hips2", 24, "RGB", 1)]
  [TestCase("byte2.hips2", 8, "Grayscale", 2)]
  [Category("Unit")]
  public void TheHeaderReader_AgreesWithTheDecode(string name, int bits, string mode, int frames) {
    var data = _Bytes(name);
    var file = HipsReader.FromBytes(data);
    Assert.That(HipsFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(file.Width, file.Height, bits, mode, "None", frames)));
    Assert.That(HipsFile.ReadImageInfo(data.AsSpan(0, 10)), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void Hips2_IsKnownByItsFirstLine() {
    Assert.That(FormatRegistry.DetectFromBytes(_Bytes("rgb.hips2")), Is.EqualTo(ImageFormat.Hips));
    Assert.That(HipsFile.MatchesSignature(_Bytes("byte.hips")), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesUnderTheseNames_AreNotTaken() {
    var folder = Directory.CreateTempSubdirectory("hips");
    try {
      foreach (var extension in FormatRegistry.AllExtensions(ImageFormat.Hips))
        foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
          var file = new FileInfo(Path.Combine(folder.FullName, format + extension));
          File.WriteAllBytes(file.FullName, FormatRegistry.Write(_Picture(PixelFormat.Rgb24, 3, 8, 8), format)!);
          Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
          Assert.That(() => HipsReader.FromFile(file), Throws.TypeOf<InvalidDataException>());
        }

      var hips = new FileInfo(Path.Combine(folder.FullName, "seq.hips"));
      File.WriteAllBytes(hips.FullName, _Bytes("byte.hips"));
      Assert.That(FormatRegistry.DetectFromFile(hips), Is.EqualTo(ImageFormat.Hips));
    } finally {
      folder.Delete(true);
    }
  }
}
