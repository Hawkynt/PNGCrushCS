using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Bmp;
using FileFormat.Core;
using FileFormat.Jpeg;
using FileFormat.Pes;
using FileFormat.Png;

namespace FileFormat.Embroidery.Tests;

/// <summary>Fixtures and pictures the PEC, EXP, JEF and VP3 tests share.</summary>
internal static class EmbroideryFixtures {

  public static readonly string[] Designs = ["outline_fill", "plain", "stops"];

  public static string Directory => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Embroidery");

  public static string PathOf(string name) => Path.Combine(Directory, name);

  public static byte[] Bytes(string name) => File.ReadAllBytes(PathOf(name));

  /// <summary>pyembroidery's reading of a fixture, captured.</summary>
  public static List<string> Expected(string name) => EmbroideryOracle.Captured(PathOf(name + ".txt"));

  /// <summary>A JPEG, a PNG and a BMP, for the refusal audit.</summary>
  public static IEnumerable<TestCaseData> Foreign() {
    var picture = Picture(16, 12, [0xFF0000, 0x00FF00, 0x0000FF]);
    yield return new TestCaseData(JpegWriter.ToBytes(JpegFile.FromRawImage(picture))).SetArgDisplayNames("jpeg");
    yield return new TestCaseData(PngWriter.ToBytes(PngFile.FromRawImage(picture))).SetArgDisplayNames("png");
    yield return new TestCaseData(BmpWriter.ToBytes(BmpFile.FromRawImage(picture))).SetArgDisplayNames("bmp");
  }

  /// <summary>An opaque picture in stripes and blocks of the given colours.</summary>
  public static RawImage Picture(int width, int height, IReadOnlyList<int> colors) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var color = colors[(x / 3 + y / 2 * 5) % colors.Count];
      var at = (y * width + x) * 3;
      pixels[at] = (byte)(color >> 16);
      pixels[at + 1] = (byte)(color >> 8);
      pixels[at + 2] = (byte)color;
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  /// <summary>A picture with a transparent border and a partly transparent pixel.</summary>
  public static RawImage Framed(int color) {
    var pixels = new byte[20 * 10 * 4];
    for (var y = 3; y < 7; ++y)
    for (var x = 5; x < 15; ++x) {
      var at = (y * 20 + x) * 4;
      pixels[at] = (byte)(color >> 16);
      pixels[at + 1] = (byte)(color >> 8);
      pixels[at + 2] = (byte)color;
      pixels[at + 3] = 255;
    }

    return new() { Width = 20, Height = 10, Format = PixelFormat.Rgba32, PixelData = pixels };
  }

  /// <summary>
  /// Our drawing of a design against this package's PES drawing of the PES pyembroidery converted it
  /// to: the same stitches in the same places, one colour on each side for each thread.
  /// </summary>
  /// <remarks>
  /// The PES drawing frames the stitches alone and ours adds the start point, so ours is compared
  /// inside the PES frame and has to be bare cloth outside it. The two charts name some threads in
  /// slightly different colours, so colours are compared as a one-to-one mapping.
  /// </remarks>
  public static void AssertDrawsLikePes(IReadOnlyList<EmbroideryStitch> stitches, RawImage ours, byte[] pesBytes) {
    var pes = PesReader.FromBytes(pesBytes);
    var theirs = PesFile.ToRawImage(pes);
    var (minX, minY, _, _) = EmbroideryCanvas.Frame(stitches);
    var offsetX = pes.MinX - minX;
    var offsetY = pes.MinY - minY;
    Assert.That(offsetX, Is.GreaterThanOrEqualTo(0));
    Assert.That(offsetY, Is.GreaterThanOrEqualTo(0));
    Assert.That(offsetX + theirs.Width, Is.LessThanOrEqualTo(ours.Width));
    Assert.That(offsetY + theirs.Height, Is.LessThanOrEqualTo(ours.Height));

    var map = new Dictionary<(byte, byte, byte), (byte, byte, byte)>();
    for (var y = 0; y < ours.Height; ++y)
    for (var x = 0; x < ours.Width; ++x) {
      var at = (y * ours.Width + x) * 3;
      var a = (ours.PixelData[at], ours.PixelData[at + 1], ours.PixelData[at + 2]);
      var tx = x - offsetX;
      var ty = y - offsetY;
      if (tx < 0 || ty < 0 || tx >= theirs.Width || ty >= theirs.Height) {
        Assert.That(a, Is.EqualTo(((byte)255, (byte)255, (byte)255)), $"({x}, {y}) lies outside the stitches");
        continue;
      }

      var bt = (ty * theirs.Width + tx) * 3;
      var b = (theirs.PixelData[bt], theirs.PixelData[bt + 1], theirs.PixelData[bt + 2]);
      if (map.TryGetValue(a, out var seen))
        Assert.That(b, Is.EqualTo(seen), $"pixel ({x}, {y})");
      else
        map[a] = b;
    }

    Assert.That(map.Values.Distinct().Count(), Is.EqualTo(map.Count), "one colour on each side for each thread");
  }

  /// <summary>Writes <paramref name="bytes"/> under <paramref name="name"/> in a scratch directory and hands the path over.</summary>
  public static T WithFile<T>(string name, byte[] bytes, Func<string, T> use) {
    var directory = System.IO.Directory.CreateTempSubdirectory("embroidery");
    try {
      var path = Path.Combine(directory.FullName, name);
      File.WriteAllBytes(path, bytes);
      return use(path);
    } finally {
      directory.Delete(recursive: true);
    }
  }
}
