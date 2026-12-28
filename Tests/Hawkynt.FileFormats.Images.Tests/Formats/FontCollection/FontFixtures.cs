using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using FileFormat.Core;
using FileFormat.TrueType;
using Hawkynt.FileFormats.Images;

namespace FileFormat.FontCollection.Tests;

/// <summary>What the tests of the font containers share: the fixtures, and what fontTools and Google's woff2 read in them.</summary>
internal static class FontFixtures {

  public static string Path(string name) => System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "FontCollection", name);

  public static byte[] Bytes(string name) => File.ReadAllBytes(Path(name));

  /// <summary>The tables of a fixture as tables.tsv lists them: font, version, tag, length and hash.</summary>
  public static string[] Expected(string name)
    => [.. File.ReadLines(Path("tables.tsv")).Where(line => line.StartsWith(name + "\t", StringComparison.Ordinal)).Select(line => line[(name.Length + 1)..])];

  /// <summary>The tables of fonts in the same form.</summary>
  public static string[] Rows(params IReadOnlyList<SfntFont> fonts)
    => [.. fonts.SelectMany(static (font, number) => font.Tables.OrderBy(static t => t.Tag, StringComparer.Ordinal).Select(table => {
      var data = table.Data.ToArray();
      if (table.Tag == "head")
        data.AsSpan(8, 4).Clear();

      return string.Create(CultureInfo.InvariantCulture, $"{number}\t{font.Version:x8}\t{table.Tag}\t{data.Length}\t{Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant()}");
    }))];

  /// <summary>Holds a sheet to one a rasteriser of its own drew of fontTools' outlines: the same but for the shades along the edges.</summary>
  public static void AssertDrawnAs(RawImage sheet, string png) {
    var ours = sheet.ToRgb24();
    var picture = FormatRegistry.GetEntry(ImageFormat.Png)!.LoadRawImageFromBytes(Bytes(png))!;
    var theirs = picture.ToRgb24();
    Assert.That((sheet.Width, sheet.Height), Is.EqualTo((picture.Width, picture.Height)), png);
    Assert.That(ours.Zip(theirs, static (a, b) => Math.Abs(a - b)).Average(), Is.LessThan(2.0), png + ": mean difference per channel");
    Assert.That(ours.Zip(theirs, static (a, b) => (a, b)).Count(static p => p is (0, > 128) or ( > 128, 0)), Is.Zero, png + ": pixels one fills and the other leaves");
  }

  /// <summary>A black frame with a hole on white, which every size from one pixel on can show some of.</summary>
  public static RawImage Picture(int width, int height) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        pixels.AsSpan((y * width + x) * 3, 3).Fill((byte)(x > 0 && y > 0 && x < width - 1 && y < height - 1 ? 255 : 0));

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  /// <summary>Every cut of a file and many copies with flipped bits are either read or refused as invalid data.</summary>
  public static void AssertDamageIsRefusedOrRead(byte[] file, Action<byte[]> read) {
    var step = Math.Max(1, file.Length / 200);
    var cuts = Enumerable.Range(0, (file.Length + step - 1) / step).Select(i => ($"cut to {i * step}", file[..(i * step)]));
    var random = new Random(file.Length);
    var flipped = Enumerable.Range(0, 400).Select(i => {
      var copy = (byte[])file.Clone();
      for (var flips = random.Next(1, 4); flips > 0; --flips)
        // Headers and directories are where a flip does most, so half of them go there.
        copy[random.Next(random.Next(2) == 0 ? Math.Min(copy.Length, 200) : copy.Length)] ^= (byte)(1 << random.Next(8));

      return ($"copy {i}", copy);
    });

    var failures = new ConcurrentBag<string>();
    Parallel.ForEach([.. cuts, .. flipped], ((string What, byte[] Data) damaged) => {
      try {
        read(damaged.Data);
      } catch (InvalidDataException) {
        // Refused, which is what has to happen where it is not read.
      } catch (Exception ex) {
        failures.Add($"{damaged.What}: {ex}");
      }
    });
    Assert.That(failures, Is.Empty);
  }
}
