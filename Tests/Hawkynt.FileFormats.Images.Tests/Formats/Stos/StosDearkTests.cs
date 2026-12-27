using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Stos;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Stos.Tests;

/// <summary>Deark (MIT) decodes what this reader decodes and what this writer writes. Set <c>DEARK</c> to its
/// executable; <c>STOS_SAMPLES</c> to a folder of original files for the sample cases.</summary>
[TestFixture]
[Category("Oracle")]
public sealed class StosDearkTests {

  private static string _Deark() {
    var path = Environment.GetEnvironmentVariable("DEARK");
    if (string.IsNullOrEmpty(path) || !File.Exists(path))
      Assert.Ignore("DEARK does not name a Deark executable.");
    return path!;
  }

  /// <summary>Every picture Deark extracts, as RGBA, in its order.</summary>
  internal static List<byte[]> DearkPictures(byte[] data, string extension, string module) {
    var deark = _Deark();
    var dir = Directory.CreateTempSubdirectory("stos-deark-");
    try {
      var input = Path.Combine(dir.FullName, "input" + extension);
      File.WriteAllBytes(input, data);
      var start = new ProcessStartInfo(deark) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
      // A bare .pac is STOS's own packed screen, native like a bank's; Deark guesses Picture Packer low resolution
      // for a bare file that says medium, so it is told.
      var arguments = new List<string> { "-q", "-m", module, "-od", dir.FullName, "-o", "out" };
      if (extension.Equals(".pac", StringComparison.OrdinalIgnoreCase))
        arguments.AddRange(["-opt", "stos:res1=m"]);
      arguments.Add(input);
      foreach (var argument in arguments)
        start.ArgumentList.Add(argument);
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEndAsync();
      var error = process.StandardError.ReadToEndAsync();
      Assert.That(process.WaitForExit(60_000), Is.True, "Deark did not finish");
      Assert.That(process.ExitCode, Is.EqualTo(0), error.Result + output.Result);
      return dir.GetFiles("out.*.png").OrderBy(static f => f.Name, StringComparer.Ordinal)
        .Select(static f => FormatRegistry.Read(f)!.ToRgba32()).ToList();
    } finally {
      dir.Delete(recursive: true);
    }
  }

  private static string _Module(string extension) => extension.ToLowerInvariant() switch {
    ".pp1" => "stos_pp1",
    ".pp2" => "stos_pp2",
    ".pp3" => "stos_pp3",
    ".daj" => "stos_daj",
    _ => "stos",
  };

  /// <summary>This reader's pictures for a file, by its extension.</summary>
  internal static List<byte[]> OurPictures(byte[] data, string extension) => extension.ToLowerInvariant() switch {
    ".pp1" => [StosPp1File.FromSpan(data).Picture.Image.ToRgba32()],
    ".pp2" => [StosPp2File.FromSpan(data).Picture.Image.ToRgba32()],
    ".pp3" => [StosPp3File.FromSpan(data).Picture.Image.ToRgba32()],
    ".daj" => [StosDajFile.FromSpan(data).Picture.Image.ToRgba32()],
    _ => Enumerable.Range(0, StosBankFile.ImageCount(StosBankFile.FromSpan(data)))
      .Select(i => StosBankFile.ToRawImage(StosBankFile.FromSpan(data), i).ToRgba32()).ToList(),
  };

  private static void _AssertSame(byte[] data, string extension) {
    var expected = DearkPictures(data, extension, _Module(extension));
    var actual = OurPictures(data, extension);
    Assert.That(actual, Has.Count.EqualTo(expected.Count), "pictures");
    for (var i = 0; i < actual.Count; ++i)
      Assert.That(actual[i], Is.EqualTo(expected[i]), $"picture {i}");
  }

  private static IEnumerable<string> _Samples() {
    var path = Environment.GetEnvironmentVariable("STOS_SAMPLES");
    if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
      yield break;
    foreach (var file in Directory.GetFiles(path).OrderBy(static f => f, StringComparer.Ordinal))
      if (Path.GetExtension(file).ToLowerInvariant() is ".pp1" or ".pp2" or ".pp3" or ".daj" or ".pac" or ".mbk")
        yield return Path.GetFileName(file);
  }

  [TestCaseSource(nameof(_Samples))]
  public void OriginalFile_DecodesAsDearkDoes(string name) {
    var data = File.ReadAllBytes(Path.Combine(Environment.GetEnvironmentVariable("STOS_SAMPLES")!, name));
    _AssertSame(data, Path.GetExtension(name));
  }

  private static RawImage _Picture(int width, int height, int colors) {
    var rgb = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var c = (x / 3 + y / 2 * 5 + x * y / 40) % colors;
      rgb[(y * width + x) * 3] = (byte)(c * 7 % 8 * 36 + c % 2);
      rgb[(y * width + x) * 3 + 1] = (byte)(c * 3 % 8 * 36);
      rgb[(y * width + x) * 3 + 2] = (byte)(c % 8 * 36);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  [TestCase(StosPictureMode.Pp1, ".pp1", 16)]
  [TestCase(StosPictureMode.Pp2, ".pp2", 4)]
  [TestCase(StosPictureMode.Pp3, ".pp3", 2)]
  [TestCase(StosPictureMode.Daj, ".daj", 4)]
  public void WrittenPicturePacker_DecodesAsDearkDoes(StosPictureMode mode, string extension, int colors) {
    var picture = StosPicture.FromRawImage(_Picture(320, 200, colors), mode);
    _AssertSame(picture.ToBytes(), extension);
  }

  [TestCase(StosPictureMode.Low, 16)]
  [TestCase(StosPictureMode.Medium, 4)]
  [TestCase(StosPictureMode.High, 2)]
  public void WrittenScreenBankAndBareScreen_DecodeAsDearkDoes(StosPictureMode mode, int colors) {
    var image = _Picture(96, 37, colors);
    _AssertSame(StosBankFile.ToBytes(StosBankWriter.PackedScreen(image, mode)), ".mbk");
    _AssertSame(StosPicture.FromRawImage(image, mode).ToBytes(), ".pac");
  }

  [TestCase(StosSpriteResolution.Low)]
  [TestCase(StosSpriteResolution.Medium)]
  [TestCase(StosSpriteResolution.High)]
  public void WrittenSpriteBank_DecodesAsDearkDoes(StosSpriteResolution resolution) {
    var sprites = new[] { _Sprite(21, 13), _Sprite(40, 7), _Sprite(16, 1) };
    _AssertSame(StosBankFile.ToBytes(StosBankWriter.Sprites(sprites, resolution)), ".mbk");
  }

  [Test]
  public void WrittenIconBank_DecodesAsDearkDoes() {
    _AssertSame(StosBankFile.ToBytes(StosBankWriter.Icons([_Sprite(16, 16), _Sprite(16, 16, 3)])), ".mbk");
  }

  internal static RawImage _Sprite(int width, int height, int seed = 0) {
    var rgba = new byte[width * height * 4];
    for (var p = 0; p < width * height; ++p) {
      var c = (p * 7 + p / width + seed) % 5;
      rgba[p * 4] = (byte)(c * 63);
      rgba[p * 4 + 1] = (byte)(255 - c * 63);
      rgba[p * 4 + 2] = (byte)(c % 2 * 255);
      rgba[p * 4 + 3] = (byte)((p + seed) % 4 == 0 ? 0 : 255);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }
}
