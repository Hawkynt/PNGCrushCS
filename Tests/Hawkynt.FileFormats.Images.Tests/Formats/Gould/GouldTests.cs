using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Gould.Tests;

[TestFixture]
public sealed class GouldTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "GouldFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static string _Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

  private static RawImage _Grey(int width, int height, int step = 37) => new() {
    Width = width, Height = height, Format = PixelFormat.Gray8,
    PixelData = Enumerable.Range(0, width * height).Select(i => (byte)(i * step + 11)).ToArray(),
  };

  /// <summary>The picture as gouldtoppm draws it: every grey three times.</summary>
  private static byte[] _AsPpm(RawImage image) => image.EnsureFormat(PixelFormat.Rgb24).PixelData[..(image.Width * image.Height * 3)];

  public sealed record Expected(string Name, int Width, int Height, string Samples) {

    public override string ToString() => this.Name;
  }

  private static IEnumerable<Expected> _Expected()
    => File.ReadLines(_Fixture("expected.tsv")).Select(static l => l.Split('\t')).Select(static e => new Expected(e[0], int.Parse(e[1]), int.Parse(e[2]), e[3]));

  private static IEnumerable<TestCaseData> Files() => _Expected().Select(static e => new TestCaseData(e).SetName($"{{m}}({e})"));

  [TestCaseSource(nameof(Files))]
  [Category("Unit")]
  public void EveryFile_AgreesWithGouldtoppm(Expected expected) {
    var data = _Bytes(expected.Name);
    if (expected.Samples == "refused") {
      Assert.That(() => GouldFile.FromBytes(data), Throws.TypeOf<InvalidDataException>().With.Message.Contains("colour type 0"));
      return;
    }

    var file = GouldFile.FromBytes(data);
    var picture = GouldFile.ToRawImage(file);
    Assert.That((picture.Width, picture.Height), Is.EqualTo((expected.Width, expected.Height)));
    Assert.That(_Sha(_AsPpm(picture)), Is.EqualTo(expected.Samples));
    Assert.That(GouldFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(expected.Width, expected.Height, 8, "Grayscale", "None")));

    // Written again, it is the same file, header records and all.
    Assert.That(GouldFile.ToBytes(file), Is.EqualTo(data));
  }

  /// <summary>Pictures the writer is given; gouldtoppm read what it made of each (expected.tsv, written-*.gould).</summary>
  private static readonly Dictionary<string, Func<RawImage>> _written = new() {
    ["written-gray.gould"] = static () => _Grey(13, 9),
    ["written-1x1.gould"] = static () => _Grey(1, 1),
    ["written-rgb.gould"] = static () => new() { Width = 5, Height = 4, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 60).Select(static i => (byte)(i * 29)).ToArray() },
  };

  private static IEnumerable<TestCaseData> Written() => _written.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  [TestCaseSource(nameof(Written))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatGouldtoppmRead(string name) {
    var picture = _written[name]();
    var bytes = GouldFile.ToBytes(GouldFile.FromRawImage(picture));
    if (Environment.GetEnvironmentVariable("UPDATE_GOULD_WRITTEN") is { Length: > 0 } folder)
      File.WriteAllBytes(Path.Combine(folder, name), bytes);

    Assert.That(bytes, Is.EqualTo(_Bytes(name)), "expected.tsv holds what gouldtoppm read from the committed file; capture it anew if the writer changed on purpose.");
    Assert.That(GouldFile.ToRawImage(GouldFile.FromBytes(bytes)).PixelData, Is.EqualTo(picture.EnsureFormat(PixelFormat.Gray8).PixelData));
  }

  [Test]
  [Category("Unit")]
  public void AFileTooWideForTheShortFields_UsesTheLongOnes() {
    var bytes = GouldFile.ToBytes(GouldFile.FromRawImage(_Grey(70000, 2, 3)));
    Assert.That(bytes[2..6], Is.EqualTo(new byte[4]));
    Assert.That(BitConverter.ToUInt32(bytes, 16), Is.EqualTo(70000));
    var again = GouldFile.FromBytes(bytes);
    Assert.That((again.Width, again.Height), Is.EqualTo((70000, 2)));
  }

  [Test]
  [Category("Integration")]
  public void Gouldtoppm_ReadsWhatTheWriterWrites() {
    var folder = Directory.CreateTempSubdirectory("gould");
    try {
      foreach (var (name, make) in _written) {
        var picture = make();
        var path = Path.Combine(folder.FullName, name);
        File.WriteAllBytes(path, GouldFile.ToBytes(GouldFile.FromRawImage(picture)));
        Process? process;
        try {
          process = Process.Start(new ProcessStartInfo("gouldtoppm", [path]) { RedirectStandardOutput = true, RedirectStandardError = true });
        } catch (System.ComponentModel.Win32Exception) {
          process = null;
        }

        if (process == null) {
          Assert.Inconclusive("Netpbm's gouldtoppm is not on PATH here; expected.tsv holds what it read.");
          return;
        }

        using var ppm = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(ppm);
        process.WaitForExit(20_000);
        Assert.That(process.ExitCode, Is.Zero, name);
        var expected = _AsPpm(GouldFile.ToRawImage(GouldFile.FromRawImage(picture)));
        Assert.That(ppm.ToArray()[^expected.Length..], Is.EqualTo(expected), name);
      }
    } finally {
      folder.Delete(true);
    }
  }

  // ------------------------------------------------------------------------------------------
  // Refusals
  // ------------------------------------------------------------------------------------------

  private static byte[] _Changed(Action<byte[]> change) {
    var data = _Bytes("short-fields.gould");
    change(data);
    return data;
  }

  private static IEnumerable<TestCaseData> Broken() {
    static TestCaseData Case(string name, Func<byte[]> data) => new TestCaseData(data).SetName($"{{m}}({name})");

    yield return Case("empty", static () => []);
    yield return Case("half a header", static () => _Bytes("short-fields.gould")[..300]);
    yield return Case("16 bits a pixel", static () => _Changed(static d => d[6] = 16));
    yield return Case("24 bits a pixel", static () => _Changed(static d => d[6] = 24));
    yield return Case("2 bits a pixel", static () => _Changed(static d => d[6] = 2));
    yield return Case("no lines", static () => _Changed(static d => d[2] = 0));
    yield return Case("no columns", static () => _Changed(static d => d[4] = 0));
    yield return Case("header records past the end", static () => _Changed(static d => d[8] = 9));
    yield return Case("as large as can be stated", static () => _Changed(static d => {
      d[2] = d[3] = d[4] = d[5] = 0;
      d.AsSpan(12, 8).Fill(0xFF);
    }));
    yield return Case("a sample missing", static () => _Bytes("short-fields.gould")[..^1]);
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenFiles_AreRefused(Func<byte[]> data)
    => Assert.That(() => GouldFile.FromBytes(data()), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  [Test]
  [Category("Unit")]
  public void WhatCannotBeWritten_IsRefused() {
    Assert.That(() => GouldFile.ToBytes(new() { Width = 2, Height = 2, PixelData = [1] }), Throws.ArgumentException);
    Assert.That(() => GouldFile.ToBytes(new() { Width = 0, Height = 1 }), Throws.ArgumentException);
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesUnderThisName_AreNotTaken() {
    var folder = Directory.CreateTempSubdirectory("gould");
    try {
      foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
        var file = new FileInfo(Path.Combine(folder.FullName, format + ".gould"));
        File.WriteAllBytes(file.FullName, FormatRegistry.Write(_Grey(8, 8), format)!);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
      }

      var gould = new FileInfo(Path.Combine(folder.FullName, "scan.gould"));
      File.WriteAllBytes(gould.FullName, _Bytes("two-records.gould"));
      Assert.That(FormatRegistry.DetectFromFile(gould), Is.EqualTo(ImageFormat.Gould));
    } finally {
      folder.Delete(true);
    }
  }
}
