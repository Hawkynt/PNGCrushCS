using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;

namespace FileFormat.MacResource.Tests;

[TestFixture]
public sealed class MacResourceTests {

  internal static string Folder => Path.Combine(AppContext.BaseDirectory, "MacResourceFixtures");

  internal static byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(Folder, name));

  internal static IEnumerable<string> FixtureNames() => Directory.GetFiles(Folder, "*.rsrc").Select(static f => Path.GetFileName(f)).Order(StringComparer.Ordinal);

  private static string _Hash(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

  /// <summary>The picture as it shows: what is transparent is black.</summary>
  private static byte[] _Shown(RawImage picture) {
    var result = picture.ToRgba32().ToArray();
    for (var i = 0; i < result.Length; i += 4)
      if (result[i + 3] == 0)
        result.AsSpan(i, 3).Clear();

    return result;
  }

  private static string _Line(MacResourceFile file, int index) {
    var (picture, image) = (file.Pictures[index], MacResourceFile.ToRawImage(file, index));
    Assert.That((image.Width, image.Height), Is.EqualTo((picture.Width, picture.Height)));
    return $"{picture.Resource.Type}\t{picture.Resource.Id}\t{picture.Index}\t{image.Width}\t{image.Height}\t{_Hash(_Shown(image))}";
  }

  private static IEnumerable<string> _Lines(MacResourceFile file) => Enumerable.Range(0, file.Pictures.Count).Select(i => _Line(file, i));

  private static string? _Text(RawImage picture, string keyword) => picture.Metadata?.TextEntries.FirstOrDefault(e => e.Keyword == keyword).Text;

  // ------------------------------------------------------------------------------------------
  // Against rsrcdump and deark
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(FixtureNames))]
  [Category("Unit")]
  public void EveryPicture_ShowsWhatTheOraclesSay(string name) {
    var expected = File.ReadLines(Path.Combine(Folder, "oracle.tsv")).Where(l => l.StartsWith(name + "\t", StringComparison.Ordinal)).Select(l => l[(name.Length + 1)..l.LastIndexOf('\t')]).ToHashSet();
    var actual = _Lines(MacResourceReader.FromSpan(Bytes(name))).ToHashSet();
    Assert.That(expected, Is.Not.Empty);

    // Those only the oracles show, and those only this package does.
    static string Key(string line) => string.Join(' ', line.Split('\t').Take(3));
    Assert.That(expected.Except(actual).Select(Key).Order(StringComparer.Ordinal), Is.EqualTo(name == "pictures.rsrc" ? ["PICT 130 0"] : Array.Empty<string>()));
    Assert.That(actual.Except(expected).Select(Key).Order(StringComparer.Ordinal), Is.EqualTo(name switch {
      "icons.rsrc" => ["PAT  200 0", "PAT# 0 0", "PAT# 0 1", "PAT# 0 2"],
      "colour.rsrc" => ["ppat 131 0"],
      "written.rsrc" => ["PAT  143 0"],
      _ => Array.Empty<string>(),
    }));
  }

  [Test]
  [Category("Unit")]
  public void PatternsInBlackAndWhite_AreTheBitsOfTheResource() {
    var file = new MacResourceFile([
      new("PAT ", 1, new byte[] { 0x80, 0x01, 0xFF, 0, 0, 0, 0, 0xAA }),
      new("PAT#", 2, new byte[] { 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0x7F, 0, 0, 0, 0, 0, 0, 0 }),
    ]);
    static string Rows(RawImage picture) => string.Join('|', picture.ToRgba32().Chunk(32).Select(static row => string.Concat(row.Chunk(4).Select(static p => p[0] == 0 ? '#' : '.'))));
    Assert.Multiple(() => {
      Assert.That(Rows(MacResourceFile.ToRawImage(file, 0)), Is.EqualTo("#.......|.......#|########|........|........|........|........|#.#.#.#."));
      Assert.That(Rows(MacResourceFile.ToRawImage(file, 1)), Is.EqualTo(string.Join('|', Enumerable.Repeat("........", 8))));
      Assert.That(Rows(MacResourceFile.ToRawImage(file, 2)), Does.StartWith(".#######|........|"));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheSystemColours_AreThoseOfTheMac() {
    // 16 and 256 pixels, each of another colour; a number per colour from Inside Macintosh.
    var file = MacResourceReader.FromSpan(Bytes("icons.rsrc"));
    int[] Colors(string type) {
      var picture = MacResourceFile.ToRawImage(file, file.Pictures.ToList().FindIndex(p => p.Resource.Type == type && p.Resource.Id == 129));
      return [.. picture.ToRgba32().Chunk(4).Select(static p => p[0] << 16 | p[1] << 8 | p[2])];
    }

    var (four, eight) = (Colors("icl4"), Colors("icl8"));
    Assert.Multiple(() => {
      Assert.That(Enumerable.Range(0, 16).Select(i => four[2 * i]), Is.EqualTo(new[] {
        0xFFFFFF, 0xFCF305, 0xFF6402, 0xDD0806, 0xF20884, 0x4600A5, 0x0000D4, 0x02ABEA,
        0x1FB714, 0x006411, 0x562C05, 0x90713A, 0xC0C0C0, 0x808080, 0x404040, 0x000000,
      }));
      Assert.That(new[] { 0, 1, 5, 6, 35, 215, 224, 225, 244, 245, 254, 255 }.Select(i => eight[i]), Is.EqualTo(new[] {
        0xFFFFFF, 0xFFFFCC, 0xFFFF00, 0xFFCCFF, 0xFF0000, 0xEE0000, 0x110000, 0x00EE00, 0x000011, 0xEEEEEE, 0x111111, 0x000000,
      }));
    });
  }

  [Test]
  [Category("Unit")]
  public void TypeNumberNameAndHotspot_ComeWithThePicture() {
    var icons = MacResourceReader.FromSpan(Bytes("icons.rsrc"));
    RawImage Of(string type) => MacResourceFile.ToRawImage(icons, icons.Pictures.ToList().FindIndex(p => p.Resource.Type == type));
    Assert.Multiple(() => {
      Assert.That((_Text(Of("ICN#"), "macos-resource-type"), _Text(Of("ICN#"), "macos-resource-id"), _Text(Of("ICN#"), "macos-resource-name")), Is.EqualTo(("ICN#", "128", "Büro")));
      Assert.That((_Text(Of("CURS"), "macos-resource-id"), _Text(Of("CURS"), "macos-resource-hotspot"), _Text(Of("CURS"), "macos-resource-name")), Is.EqualTo(("1000", "-2,7", (string?)null)));
    });
  }

  [Test]
  [Category("Unit")]
  public void WhatCannotBeShown_IsKeptButIsNoPicture() {
    var pictures = MacResourceReader.FromSpan(Bytes("pictures.rsrc"));
    var colour = MacResourceReader.FromSpan(Bytes("colour.rsrc"));
    var packed = new MacResourceFile([new("ICON", 1, new byte[128]) { Attributes = 1 }, new("ICON", 2, new byte[128])]);
    Assert.Multiple(() => {
      Assert.That(pictures.Pictures.Select(static p => p.Resource.Id), Is.EqualTo(new[] { 128, 129 }), "a line, an icon that is too short");
      Assert.That(pictures.Resources, Has.Count.EqualTo(4));
      Assert.That(colour.Pictures.Select(static p => (p.Resource.Type, p.Resource.Id)), Has.No.Member(("ppat", (short)132)), "a pattern of one colour");
      Assert.That(packed.Pictures.Select(static p => p.Resource.Id), Is.EqualTo(new[] { 2 }), "packed");
      Assert.That(() => MacResourceFile.ToRawImage(packed, 1), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => MacResourceFile.ToRawImage(packed, -1), Throws.InstanceOf<ArgumentOutOfRangeException>());
    });
  }

  [TestCaseSource(nameof(FixtureNames))]
  [Category("Unit")]
  public void TheInfo_IsThatOfTheWholeFile(string name) {
    var data = Bytes(name);
    var file = MacResourceReader.FromSpan(data);
    var first = MacResourceFile.ToRawImage(file);
    var info = MacResourceFile.ReadImageInfo(data)!.Value;
    Assert.That((info.Width, info.Height, info.FrameCount), Is.EqualTo((first.Width, first.Height, MacResourceFile.ImageCount(file))));
    for (var length = 0; length < data.Length; length += 1 + data.Length / 500)
      Assert.That(MacResourceFile.ReadImageInfo(data.AsSpan(0, length)), Is.Null.Or.EqualTo(info), $"{length} bytes");
  }

  // ------------------------------------------------------------------------------------------
  // Written again
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(FixtureNames))]
  [Category("Unit")]
  public void AFile_IsWrittenBackByteForByte(string name) => Assert.That(MacResourceWriter.ToBytes(MacResourceReader.FromSpan(Bytes(name))), Is.EqualTo(Bytes(name)));

  /// <summary>The crc of MacBinary II over a header with a value everybody can look up.</summary>
  [Test]
  [Category("Unit")]
  public void TheCrcOfMacBinary_IsThatOfXmodem() => Assert.That(MacResourceWriter.Crc("123456789"u8), Is.EqualTo(0x31C3));

  [TestCase("rsrc")]
  [TestCase("macBinary")]
  [Category("Integration")]
  public void EveryRealFile_ShowsWhatTheOraclesSayAndIsWrittenBack(string folder) {
    var root = Environment.GetEnvironmentVariable("MAC_RESOURCE_SAMPLES");
    if (string.IsNullOrEmpty(root))
      Assert.Ignore("MAC_RESOURCE_SAMPLES names no folder of real resource files.");

    static IEnumerable<string> Describe(MacResourceFile file) => file.Resources.Select(static r => $"{r.Type} {r.Id} {r.Name} {r.Attributes} {_Hash(r.Data.Span)}");
    Assert.Multiple(() => {
      foreach (var line in File.ReadLines(Path.Combine(Folder, "samples.tsv")).Select(static l => l.Split('\t')).Where(f => f[0].StartsWith(folder + "/", StringComparison.Ordinal))) {
        var file = MacResourceReader.FromFile(new(Path.Combine(root!, line[0])));
        Assert.That((file.Pictures.Count, _Hash(Encoding.Latin1.GetBytes(string.Concat(_Lines(file).Select(static l => l + "\n"))))), Is.EqualTo((int.Parse(line[2]), line[3])), line[1]);

        var again = MacResourceReader.FromSpan(MacResourceWriter.ToBytes(file));
        Assert.That(Describe(again), Is.EqualTo(Describe(file)), line[1]);
        Assert.That((again.Wrapper.Kind, again.Attributes), Is.EqualTo((file.Wrapper.Kind, file.Attributes)), line[1]);
        Assert.That(again.Wrapper.DataFork.Span.SequenceEqual(file.Wrapper.DataFork.Span) && again.Wrapper.Trailer.Span.SequenceEqual(file.Wrapper.Trailer.Span), line[1]);
      }
    });
  }

  // ------------------------------------------------------------------------------------------
  // Written from pictures
  // ------------------------------------------------------------------------------------------

  private static RawImage _Picture(int width, int height, int colors, bool hasHoles, int seed = 1) {
    // Not Random: its numbers may be others in another version of .NET.
    var state = (uint)seed;
    uint Next() => state = state * 1664525 + 1013904223;
    var palette = Enumerable.Range(0, colors).Select(_ => Next() >> 8).ToArray();
    var pixels = new byte[4 * width * height];
    for (var i = 0; i < pixels.Length; i += 4) {
      var color = colors == 0 ? Next() >> 8 : palette[(Next() >> 16) % colors];
      (pixels[i], pixels[i + 1], pixels[i + 2]) = ((byte)(color >> 16), (byte)(color >> 8), (byte)color);
      pixels[i + 3] = hasHoles && (Next() >> 16) % 3 == 0 ? (byte)0 : byte.MaxValue;
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = pixels };
  }

  private static readonly (string Type, int Width, int Height)[] _WRITTEN = [
    ("ICON", 32, 32), ("ICN#", 32, 32), ("icl4", 32, 32), ("icl8", 32, 32), ("ics#", 16, 16), ("ics4", 16, 16), ("ics8", 16, 16),
    ("icm#", 16, 12), ("icm4", 16, 12), ("icm8", 16, 12), ("SICN", 16, 16), ("CURS", 16, 16), ("crsr", 16, 16), ("cicn", 21, 9),
    ("ppat", 16, 8), ("PAT ", 8, 8), ("PICT", 13, 7), ("PICT", 300, 3),
  ];

  /// <summary>The file the oracles were asked about is the one the writer makes. MAC_RESOURCE_WRITTEN names a folder to make it in anew.</summary>
  [Test]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatTheOraclesRead() {
    var data = MacResourceWriter.ToBytes(new([.. _WRITTEN.SelectMany(static (t, i) => MacResourceFile.FromRawImage(_Picture(t.Width, t.Height, 0, true, i), t.Type, (short)(128 + i)).Resources)]));
    if (Environment.GetEnvironmentVariable("MAC_RESOURCE_WRITTEN") is { Length: > 0 } folder)
      File.WriteAllBytes(Path.Combine(folder, "written.rsrc"), data);

    Assert.That(data, Is.EqualTo(Bytes("written.rsrc")));
  }

  [Test]
  [Category("Unit")]
  public void APictureOfUpTo256Colours_ComesBackAsItWas([Values(1, 2, 3, 4, 5, 16, 17, 256)] int colors, [Values] bool hasHoles) {
    foreach (var (width, height) in new[] { (1, 1), (1, 9), (7, 3), (8, 8), (9, 1), (15, 5), (16, 16), (17, 4), (31, 2), (33, 3), (300, 2) }) {
      var picture = _Picture(width, height, colors, hasHoles, width);
      var file = MacResourceReader.FromSpan(MacResourceWriter.ToBytes(MacResourceFile.FromRawImage(picture)));
      Assert.That(file.Resources.Single() is { Type: "cicn", Id: 128 }, $"{width}x{height}");
      Assert.That(_Shown(MacResourceFile.ToRawImage(file)), Is.EqualTo(_Shown(picture)), $"{width}x{height}");
    }
  }

  [Test]
  [Category("Unit")]
  public void APictureOfMoreColours_BecomesAPictureWhereNothingIsTransparent() {
    var (full, holed) = (_Picture(40, 30, 0, false), _Picture(40, 30, 0, true));
    var file = MacResourceReader.FromSpan(MacResourceWriter.ToBytes(MacResourceFile.FromRawImages([full, holed])));
    Assert.Multiple(() => {
      Assert.That(file.Resources.Select(static r => r.Type), Is.EqualTo(new[] { "PICT", "cicn" }));
      Assert.That(_Shown(MacResourceFile.ToRawImage(file, 0)), Is.EqualTo(_Shown(full)));
      Assert.That(_Shown(MacResourceFile.ToRawImage(file, 1)).Where(static (_, i) => i % 4 == 3), Is.EqualTo(_Shown(holed).Where(static (_, i) => i % 4 == 3)));
    });
  }

  [TestCaseSource(nameof(FixtureNames))]
  [Category("Unit")]
  public void PicturesOfResources_BecomeTheSameResourcesAgain(string name) {
    var file = MacResourceReader.FromSpan(Bytes(name));
    var pictures = Enumerable.Range(0, file.Pictures.Count).Select(i => MacResourceFile.ToRawImage(file, i)).ToList();
    var again = MacResourceReader.FromSpan(MacResourceWriter.ToBytes(MacResourceFile.FromRawImages(pictures)));
    var shown = Enumerable.Range(0, again.Pictures.Count).Select(i => MacResourceFile.ToRawImage(again, i)).ToList();

    // One of a list is on its own afterwards, with the next number that is free.
    static string Type(RawImage p) => _Text(p, "macos-resource-type")! switch { "PAT#" => "PAT ", "ppt#" => "ppat", var type => type };
    static string Known(RawImage p) => $"{Type(p)} {_Text(p, "macos-resource-name")} {_Text(p, "macos-resource-hotspot")} {p.Width}x{p.Height} {_Hash(p.ToRgba32())}";

    // Two icons of one file have no mask, and share one that hides nothing.
    var expected = pictures.Select(Known).ToList();
    var added = shown.Select(Known).ToList();
    Assert.That(expected.Where(k => !added.Remove(k)), Is.Empty);
    Assert.That(added.Select(static k => k[..5]), Is.EqualTo(name switch { "icons.rsrc" => ["ICN# "], _ => Array.Empty<string>() }));
    foreach (var (picture, index) in pictures.Select(static (p, i) => (p, i)).Where(p => file.Pictures[p.i].Resource.Type is "ICN#" or "icl8" or "cicn" or "CURS" or "crsr"))
      Assert.That(again.Pictures.Any(p => p.Resource.Type == Type(picture) && p.Resource.Id == file.Pictures[index].Resource.Id), $"picture {index}");
  }

  [Test]
  [Category("Unit")]
  public void ACursorThatInvertsTheScreen_StillDoes() {
    var data = new byte[68];
    data[0] = 0xC0;
    data[32] = 0xA0;
    data[67] = 3;
    var picture = MacResourceFile.ToRawImage(new([new("CURS", 128, data)]));
    Assert.Multiple(() => {
      Assert.That(picture.ToRgba32()[..12], Is.EqualTo(new byte[] { 0, 0, 0, 255, 0, 0, 0, 0, 255, 255, 255, 255 }));
      Assert.That(MacResourceFile.FromRawImage(picture).Resources.Single().Data.ToArray(), Is.EqualTo(data));
    });
  }

  [Test]
  [Category("Unit")]
  public void AnIconWhosePixelsChanged_IsNotForcedIntoItsOldType() {
    var icon = MacResourceFile.ToRawImage(MacResourceReader.FromSpan(Bytes("icons.rsrc")));
    var painted = new RawImage { Width = 32, Height = 32, Format = PixelFormat.Rgba32, PixelData = [.. icon.ToRgba32()], Metadata = icon.Metadata };
    painted.PixelData[1] = 0x55;
    painted.PixelData[3] = 0xFF;
    var made = MacResourceFile.FromRawImage(painted);
    Assert.Multiple(() => {
      Assert.That((_Text(icon, "macos-resource-type"), made.Resources.Single().Type), Is.EqualTo(("ICON", "cicn")));
      Assert.That(MacResourceFile.ToRawImage(made).ToRgba32()[1], Is.EqualTo(0x55));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheWriter_RefusesWhatNoReaderWouldTake() {
    static byte[] Write(params MacResource[] resources) => MacResourceWriter.ToBytes(new(resources));
    Assert.Multiple(() => {
      Assert.That(() => Write(new MacResource("ABCD", 1, default)), Throws.Nothing);
      Assert.That(() => Write(new MacResource("ABC", 1, default)), Throws.ArgumentException);
      Assert.That(() => Write(new MacResource("ABC€", 1, default)), Throws.ArgumentException);
      Assert.That(() => Write(new("ABCD", 1, default), new("ABCD", 1, new byte[1])), Throws.ArgumentException);
      Assert.That(() => Write(new MacResource("ABCD", 1, default) { Name = new('x', 256) }), Throws.ArgumentException);
      Assert.That(() => Write([.. Enumerable.Range(0, 6000).Select(static i => new MacResource("ABCD", (short)i, default))]), Throws.ArgumentException);
      Assert.That(() => MacResourceFile.FromRawImages([]), Throws.ArgumentException);
      Assert.That(() => MacResourceFile.FromRawImage(_Picture(31, 32, 2, false), "ICN#"), Throws.ArgumentException);
      Assert.That(() => MacResourceFile.FromRawImage(_Picture(12, 8, 2, false), "ppat"), Throws.ArgumentException);
      Assert.That(() => MacResourceFile.FromRawImage(_Picture(8, 8, 2, false), "TEXT"), Throws.ArgumentException);
      Assert.That(() => MacResourceFile.FromRawImage(_Picture(16383, 1, 256, false)), Throws.ArgumentException);
      Assert.That(() => MacResourceFile.FromRawImage(_Picture(5461, 1, 0, false)), Throws.ArgumentException);
    });
  }

  // ------------------------------------------------------------------------------------------
  // Broken files
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(FixtureNames))]
  [Category("Unit")]
  public void AFileCutOffAnywhere_IsRefused(string name) {
    var data = Bytes(name);

    // MacBinary ends in a comment and in zeros that may be missing.
    var end = name.StartsWith("mac-binary", StringComparison.Ordinal) ? data.Length - 256 : data.Length;
    for (var length = 0; length < end; length += 1 + data.Length / 2000)
      Assert.That(() => MacResourceReader.FromSpan(data.AsSpan(0, length)), Throws.InstanceOf<InvalidDataException>(), $"{length} bytes");
  }

  [TestCase(0, new byte[] { 0, 0, 0, 1 }, "not one of a resource fork")]
  [TestCase(4, new byte[] { 0x7F, 0xFF, 0xFF, 0xFF }, "The resource map .* is not within")]
  [TestCase(8, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, "The data of the resources of 4294967295 bytes")]
  [TestCase(12, new byte[] { 0, 0, 0, 27 }, "not one of a resource fork")]
  [TestCase(256, new byte[] { 0x7F, 0xFF, 0xFF, 0xFF }, "'ICON' 128 of 2147483647 bytes")]
  [Category("Unit")]
  public void ABrokenField_IsRefusedByName(int at, byte[] bytes, string expected) {
    var data = Bytes("icons.rsrc");
    bytes.CopyTo(data, at);
    Assert.That(() => MacResourceReader.FromSpan(data), Throws.InstanceOf<InvalidDataException>().With.Message.Matches(expected));
  }

  [Test]
  [Category("Unit")]
  public void ABrokenMap_IsRefusedByName() {
    var original = Bytes("icons.rsrc");
    var map = original[4] << 24 | original[5] << 16 | original[6] << 8 | original[7];
    void Refuses(int at, byte[] bytes, string expected) {
      var data = original[..];
      bytes.CopyTo(data, map + at);
      Assert.That(() => MacResourceReader.FromSpan(data), Throws.InstanceOf<InvalidDataException>().With.Message.Matches(expected));
    }

    var first = 28 + (original[map + 28 + 8] << 8 | original[map + 28 + 9]);
    Assert.Multiple(() => {
      Refuses(28, [0x7F, 0xFF], "cannot list 32768 types");
      Refuses(28 + 6, [0xFF, 0xFF], "cannot list 65536 resources of type 'ICON'");
      Refuses(first + 2, [0x7F, 0xFF], "The name of resource 'ICON' 128");
      Refuses(first + 5, [0xFF, 0xFF, 0xFF], "starts at 16777215");
      // The last of the 17, a text of 13 bytes, is placed upon the icl8 behind the first three.
      Refuses(first + 12 * 16 + 5, [0, (132 + 260 + 516) >> 8, (132 + 260 + 516) & 0xFF], "claim more than");
    });
  }

  [Test]
  [Category("Unit")]
  public void AFileWithoutAPicture_IsRefusedForThatReason() {
    var data = MacResourceWriter.ToBytes(new([new("TEXT", 128, "text"u8.ToArray())]));
    Assert.Multiple(() => {
      Assert.That(MacResourceFile.ReadImageInfo(data), Is.Null);
      Assert.That(() => MacResourceReader.FromSpan(data), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("None of the 1 resources"));
      Assert.That(() => MacResourceReader.FromSpan(MacResourceWriter.ToBytes(new([]))), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("None of the 0"));
    });
  }

  [Test]
  [Category("Unit")]
  public void AnyByteChanged_IsReadOrRefused([ValueSource(nameof(FixtureNames))] string name) {
    var original = Bytes(name);
    for (var i = 0; i < original.Length; i += 1 + original.Length / 700)
      foreach (var value in new byte[] { 0, 1, 0x7F, 0x80, 0xFF }) {
        var data = original[..];
        data[i] = value;
        try {
          MacResourceFile.ReadImageInfo(data);
          var file = MacResourceReader.FromSpan(data);
          for (var picture = 0; picture < file.Pictures.Count; ++picture)
            MacResourceFile.ToRawImage(file, picture);
        } catch (InvalidDataException) {
        }
      }
  }
}
