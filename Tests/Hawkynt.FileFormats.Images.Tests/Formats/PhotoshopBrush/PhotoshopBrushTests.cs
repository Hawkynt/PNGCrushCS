using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;

namespace FileFormat.PhotoshopBrush.Tests;

[TestFixture]
public sealed class PhotoshopBrushTests {

  internal static string Folder => Path.Combine(AppContext.BaseDirectory, "PhotoshopBrushFixtures");

  internal static byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(Folder, name));

  internal static IEnumerable<string> FixtureNames() => Directory.GetFiles(Folder, "*.abr").Select(static f => Path.GetFileName(f)).Order(StringComparer.Ordinal);

  /// <summary>What GIMP or ag-psd makes of a tip; see Fixtures/README.txt.</summary>
  public sealed record Expected(string Name, int Width, int Height, int Spacing, string Hash);

  private static Dictionary<string, List<Expected>> _Table(string name) => File.ReadLines(Path.Combine(Folder, name))
    .Select(static line => line.Split('\t'))
    .Where(static f => f.Length > 2)
    .GroupBy(static f => f[0])
    .ToDictionary(static g => g.Key, static g => g.Select(static f => new Expected(f[1], int.Parse(f[2]), int.Parse(f[3]), int.Parse(f[4]), f[5])).ToList());

  private static IEnumerable<TestCaseData> _Answers()
    => new[] { "gimp.tsv", "ag-psd.tsv" }.SelectMany(static table => _Table(table).Select(pair => new TestCaseData(pair.Key, pair.Value).SetArgDisplayNames(table, pair.Key)));

  private static string _Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

  /// <summary>The paint of each pixel in 8 bits, taken from the picture that is shown.</summary>
  internal static byte[] Paint(RawImage picture) {
    if (picture.Format == PixelFormat.Gray8)
      return [.. picture.PixelData.Select(static b => (byte)~b)];

    Assert.That(picture.Format, Is.EqualTo(PixelFormat.Gray16));
    var result = new byte[picture.PixelData.Length / 2];
    for (var i = 0; i < result.Length; ++i)
      result[i] = (byte)((ushort.MaxValue - BinaryPrimitives.ReadUInt16BigEndian(picture.PixelData.AsSpan(i * 2)) + 128) / 257);

    return result;
  }

  internal static byte[] Write(PhotoshopBrushFile file) => PhotoshopBrushWriter.ToBytes(file);

  // ------------------------------------------------------------------------------------------
  // Against GIMP and ag-psd
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(_Answers))]
  [Category("Unit")]
  public void EveryTip_PaintsAsTheOracleSays(string name, List<Expected> expected) {
    var file = PhotoshopBrushReader.FromSpan(Bytes(name));
    Assert.That(PhotoshopBrushFile.ImageCount(file), Is.EqualTo(expected.Count));
    Assert.Multiple(() => {
      for (var i = 0; i < expected.Count; ++i) {
        var picture = PhotoshopBrushFile.ToRawImage(file, i);
        Assert.That((picture.Width, picture.Height), Is.EqualTo((expected[i].Width, expected[i].Height)), $"brush {i}");
        Assert.That(_Hash(Paint(picture)), Is.EqualTo(expected[i].Hash), $"brush {i}");
        if (file.Version < 3) {
          Assert.That(file.SampledBrushes.ElementAt(i).Spacing, Is.EqualTo(expected[i].Spacing), $"brush {i}");
          Assert.That(file.SampledBrushes.ElementAt(i).Name ?? string.Empty, Is.EqualTo(expected[i].Name), $"brush {i}");
        }
      }
    });
  }

  [Test]
  [Category("Unit")]
  public void ABitThatIsSet_Paints() {
    var file = PhotoshopBrushReader.FromSpan(Bytes("one-bit.abr"));
    static string Rows(RawImage picture) => string.Join('|', picture.PixelData.Chunk(picture.Width).Select(static row => string.Concat(row.Select(static b => b == 0 ? '#' : '.'))));
    Assert.Multiple(() => {
      Assert.That(Rows(PhotoshopBrushFile.ToRawImage(file, 0)), Is.EqualTo("###########|#.#....#.#.|#.........#"));
      Assert.That(Rows(PhotoshopBrushFile.ToRawImage(file, 1)), Is.EqualTo(new string('#', 40) + "|" + new string('.', 39) + "#"));
    });
  }

  [Test]
  [Category("Unit")]
  public void ComputedBrushes_AreKeptButAreNoPictures() {
    var file = PhotoshopBrushReader.FromSpan(Bytes("version-1.abr"));
    Assert.Multiple(() => {
      Assert.That(PhotoshopBrushFile.ImageCount(file), Is.EqualTo(2));
      Assert.That(file.Brushes[1], Is.EqualTo(new PhotoshopComputedBrush { Spacing = 25, Diameter = 13, Roundness = 60, Angle = -30, Hardness = 80 }));
      Assert.That(() => PhotoshopBrushFile.ToRawImage(file, 2), Throws.InstanceOf<ArgumentOutOfRangeException>());
      Assert.That(() => PhotoshopBrushFile.ToRawImage(file, -1), Throws.InstanceOf<ArgumentOutOfRangeException>());
    });
  }

  [TestCaseSource(nameof(FixtureNames))]
  [Category("Unit")]
  public void TheHeadersAlone_TellWhatTheWholeFileHolds(string name) {
    var data = Bytes(name);
    var file = PhotoshopBrushReader.FromSpan(data);
    var first = file.SampledBrushes.First();
    var info = PhotoshopBrushFile.ReadImageInfo(data)!.Value;
    Assert.That((info.Width, info.Height, info.BitsPerPixel, info.ColorMode, info.FrameCount), Is.EqualTo((first.Width, first.Height, first.BitDepth, "Grayscale", PhotoshopBrushFile.ImageCount(file))));

    // With less of the file the answer is the same, or that it does not show yet.
    for (var length = 0; length < data.Length; ++length)
      Assert.That(PhotoshopBrushFile.ReadImageInfo(data.AsSpan(0, length)), Is.Null.Or.EqualTo(info), $"{length} bytes");
  }

  // ------------------------------------------------------------------------------------------
  // Written again
  // ------------------------------------------------------------------------------------------

  /// <summary>Everything a file says, as text.</summary>
  private static string _Describe(PhotoshopBrushFile file) => string.Join('\n', [
    $"{file.Version}.{file.SubVersion}",
    .. file.Brushes.Select(static b => b is PhotoshopSampledBrush tip ? $"{tip with { PixelData = [] }} {_Hash(tip.PixelData)}".Replace("System.Byte[]", "") : $"{b}"),
    .. file.Sections.Select(static s => $"{s.Key} {_Hash(s.Data)}"),
  ]);

  [TestCaseSource(nameof(FixtureNames))]
  [Category("Unit")]
  public void AFile_IsWrittenBackWithAllItHolds(string name) {
    var file = PhotoshopBrushReader.FromSpan(Bytes(name));
    Assert.That(_Describe(PhotoshopBrushReader.FromSpan(Write(file))), Is.EqualTo(_Describe(file)));
  }

  /// <summary>Among them a file from Photoshop itself, so that the frame around the tips is as Photoshop has it.</summary>
  [TestCase("photoshop_dynamics.abr")]
  [TestCase("version-1.abr")]
  [TestCase("version-2.abr")]
  [TestCase("version-6-1.abr")]
  [TestCase("version-7.abr")]
  [TestCase("version-9.abr")]
  [TestCase("version-10.abr")]
  [TestCase("sixteen-bit.abr")]
  [Category("Unit")]
  public void AFile_IsWrittenBackByteForByte(string name) => Assert.That(Write(PhotoshopBrushReader.FromSpan(Bytes(name))), Is.EqualTo(Bytes(name)));

  /// <summary>
  /// The 12 files of dexvert's samples, the one of Krita's tests and those of ag-psd's and abrkit's tests that have tips,
  /// in the folder ABR_SAMPLES names: dex/, krita/ and ag/.
  /// </summary>
  [TestCase("dex", 12)]
  [TestCase("krita", 1)]
  [TestCase("ag", 4)]
  [Category("Integration")]
  public void EveryRealFile_PaintsAsGimpSaysAndIsWrittenBack(string folder, int count) {
    var root = Environment.GetEnvironmentVariable("ABR_SAMPLES");
    if (string.IsNullOrEmpty(root))
      Assert.Ignore("ABR_SAMPLES names no folder of real Photoshop brushes.");

    var lines = File.ReadLines(Path.Combine(Folder, "samples.tsv")).Select(static l => l.Split('\t')).Where(f => f[0].StartsWith(folder + "/", StringComparison.Ordinal)).ToList();
    Assert.That(lines, Has.Count.EqualTo(count));
    Assert.Multiple(() => {
      foreach (var line in lines) {
        var data = File.ReadAllBytes(Path.Combine(root!, line[0]));
        var file = PhotoshopBrushReader.FromSpan(data);
        var tips = Enumerable.Range(0, PhotoshopBrushFile.ImageCount(file)).Select(i => {
          var picture = PhotoshopBrushFile.ToRawImage(file, i);
          return $"{picture.Width}\t{picture.Height}\t{_Hash(Paint(picture))}\n";
        }).ToList();
        Assert.That((tips.Count, _Hash(Encoding.ASCII.GetBytes(string.Concat(tips)))), Is.EqualTo((int.Parse(line[1]), line[2])), line[0]);
        Assert.That(PhotoshopBrushFile.ReadImageInfo(data)?.FrameCount, Is.EqualTo(tips.Count), line[0]);
        var written = Write(file);

        // The same but for zeros at the end and what follows the last brush, unless Photoshop packed a tip in tiles.
        Assert.That(data.AsSpan().StartsWith(written) || written.AsSpan().StartsWith(data), Is.EqualTo(line[3] == "same"), line[0]);
        Assert.That(_Describe(PhotoshopBrushReader.FromSpan(written)), Is.EqualTo(_Describe(file)), line[0]);
      }
    });
  }

  // ------------------------------------------------------------------------------------------
  // Written from pictures
  // ------------------------------------------------------------------------------------------

  private static RawImage _Picture(int width, int height, PixelFormat format, int step, params TextMetadataEntry[] texts) => new() {
    Width = width,
    Height = height,
    Format = format,
    PixelData = [.. Enumerable.Range(0, width * height * RawImage.BytesPerPixel(format)).Select(i => (byte)(i * step + 5))],
    Metadata = texts.Length > 0 ? new() { TextEntries = texts } : null,
  };

  /// <summary>The file GIMP was asked about is the one the writer makes. ABR_WRITTEN names a folder to make it in anew.</summary>
  [Test]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatGimpRead() {
    var data = Write(PhotoshopBrushFile.FromRawImages([
      _Picture(5, 7, PixelFormat.Gray8, 7),
      _Picture(200, 3, PixelFormat.Gray8, 0, new("photoshop-brush-name", "Größe → zwei"), new("photoshop-brush-spacing", "77")),
      _Picture(1, 1, PixelFormat.Gray8, 1),
      _Picture(9, 4, PixelFormat.Rgba32, 3),
    ]));
    if (Environment.GetEnvironmentVariable("ABR_WRITTEN") is { Length: > 0 } folder)
      File.WriteAllBytes(Path.Combine(folder, "written.abr"), data);

    Assert.That(data, Is.EqualTo(Bytes("written.abr")));
  }

  [Test]
  [Category("Unit")]
  public void GreyNamesAndSpacing_ComeBackAsTheyWere() {
    RawImage[] pictures = [_Picture(5, 3, PixelFormat.Gray8, 17), _Picture(130, 9, PixelFormat.Gray8, 1, new("photoshop-brush-name", "ä"), new("photoshop-brush-spacing", "1000"))];
    var file = PhotoshopBrushReader.FromSpan(Write(PhotoshopBrushFile.FromRawImages(pictures)));
    var again = PhotoshopBrushFile.FromRawImages([PhotoshopBrushFile.ToRawImage(file, 0), PhotoshopBrushFile.ToRawImage(file, 1)]);
    Assert.Multiple(() => {
      for (var i = 0; i < pictures.Length; ++i)
        Assert.That(PhotoshopBrushFile.ToRawImage(file, i).PixelData, Is.EqualTo(pictures[i].PixelData));

      Assert.That(again.SampledBrushes.Select(static b => (b.Name, b.Spacing)), Is.EqualTo(new[] { ("", (ushort)25), ("ä", (ushort)1000) }));
    });
  }

  [Test]
  [Category("Unit")]
  public void WhatIsTransparent_DoesNotPaint() {
    var picture = new RawImage { Width = 4, Height = 1, Format = PixelFormat.Rgba32, PixelData = [0, 0, 0, 0, 0, 0, 0, 255, 255, 255, 255, 255, 0, 0, 0, 128] };
    Assert.That(PhotoshopBrushFile.FromRawImage(picture).SampledBrushes.Single().PixelData, Is.EqualTo(new byte[] { 0, 255, 0, 128 }));
  }

  // ------------------------------------------------------------------------------------------
  // Broken files
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(FixtureNames))]
  [Category("Unit")]
  public void AFileCutOffAnywhere_IsRefused(string name) {
    var data = Bytes(name);

    // From version 6 on a cut between two sections cannot be noticed, nor one that leaves less than the head of a section.
    var file = PhotoshopBrushReader.FromSpan(data);
    var undetected = new HashSet<int>();
    var end = data.Length;
    foreach (var section in file.Sections.Reverse()) {
      var padded = section.Data.Length + (-section.Data.Length & 3);
      undetected.UnionWith(Enumerable.Range(end - padded + section.Data.Length, padded - section.Data.Length));
      end -= 12 + padded;
      undetected.UnionWith(Enumerable.Range(end, 12));
    }

    for (var length = 0; length < data.Length; ++length)
      if (!undetected.Contains(length))
        Assert.That(() => PhotoshopBrushReader.FromSpan(data.AsSpan(0, length)), Throws.InstanceOf<InvalidDataException>(), $"{length} bytes");
  }

  private static byte[] _With(string name, int at, params byte[] bytes) {
    var data = Bytes(name);
    bytes.CopyTo(data, at);
    return data;
  }

  [TestCase("version-1.abr", 1, new byte[] { 3 }, "version 3")]
  [TestCase("version-10.abr", 3, new byte[] { 3 }, "version 10.3")]
  [TestCase("version-1.abr", 5, new byte[] { 3 }, "kind 3")]
  [TestCase("version-1.abr", 6, new byte[] { 0xFF }, "are left")]
  [TestCase("version-1.abr", 2, new byte[] { 0xFF }, "4 of 65283")]
  [TestCase("version-2.abr", 36, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, "within its name")]
  [TestCase("version-1.abr", 25, new byte[] { 0, 0, 0, 0, 0, 0, 0, 4, 0x7F, 0xFF, 0xFF, 0xFF }, "2147483647 pixels")]
  [TestCase("version-1.abr", 25, new byte[] { 0x80, 0, 0, 0, 0, 0, 0, 4, 0x7F, 0xFF, 0xFF, 0xFF }, "4294967295 pixels")]
  [TestCase("version-1.abr", 25, new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x27, 0x10, 0, 0, 0x27, 0x10 }, "100000000 bytes")]
  [TestCase("version-1.abr", 41, new byte[] { 0, 32 }, "32 bits")]
  [TestCase("version-1.abr", 43, new byte[] { 2 }, "compression 2")]
  [TestCase("version-1.abr", 43, new byte[] { 1 }, "bytes are left|are left|not packed|early")]
  [TestCase("version-10.abr", 4, new byte[] { 0 }, "no section starts at byte 4")]
  [TestCase("version-10.abr", 16, new byte[] { 0xFF }, "tip 1")]
  [Category("Unit")]
  public void ABrokenField_IsRefusedByName(string name, int at, byte[] bytes, string expected)
    => Assert.That(() => PhotoshopBrushReader.FromSpan(_With(name, at, bytes)), Throws.InstanceOf<InvalidDataException>().With.Message.Matches(expected));

  [Test]
  [Category("Unit")]
  public void AFileWithoutATip_IsRefusedForThatReason() {
    byte[] computed = [0, 1, 0, 1, 0, 1, 0, 0, 0, 14, 0, 0, 0, 0, 0, 25, 0, 13, 0, 100, 0, 0, 0, 100];
    byte[] modern = [0, 6, 0, 2, .. "8BIMsamp"u8, 0, 0, 0, 0, .. "8BIMpatt"u8, 0, 0, 0, 0];
    foreach (var data in new[] { computed, modern }) {
      Assert.That(PhotoshopBrushFile.MatchesSignature(data), Is.True);
      Assert.That(PhotoshopBrushFile.ReadImageInfo(data), Is.Null);
      Assert.That(() => PhotoshopBrushReader.FromSpan(data), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("no sampled brush"));
    }
  }

  [Test]
  [Category("Unit")]
  public void AnyByteChanged_IsReadOrRefused([ValueSource(nameof(FixtureNames))] string name) {
    var original = Bytes(name);
    for (var i = 0; i < original.Length; ++i)
      foreach (var value in new byte[] { 0, 1, 0x7F, 0x80, 0xFF }) {
        var data = original[..];
        data[i] = value;
        try {
          PhotoshopBrushFile.ReadImageInfo(data);
          PhotoshopBrushFile.ToRawImage(PhotoshopBrushReader.FromSpan(data));
        } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
        }
      }
  }

  [Test]
  [Category("Unit")]
  public void TheWriter_RefusesWhatNoReaderWouldTake() {
    var tip = new PhotoshopSampledBrush { Width = 2, Height = 2, PixelData = new byte[4] };
    static PhotoshopBrushFile Set(int version, int form, params PhotoshopBrushEntry[] brushes) => new() { Version = version, SubVersion = form, Brushes = brushes };
    var guid = new string('0', 36);
    Assert.Multiple(() => {
      Assert.That(() => Write(Set(2, 0, tip)), Throws.Nothing);
      Assert.That(() => Write(Set(6, 2, tip with { Id = guid })), Throws.Nothing);
      Assert.That(() => Write(Set(2, 0)), Throws.ArgumentException);
      Assert.That(() => Write(Set(3, 0, tip)), Throws.ArgumentException);
      Assert.That(() => Write(Set(6, 0, tip with { Id = guid })), Throws.ArgumentException);
      Assert.That(() => Write(Set(6, 2, tip)), Throws.ArgumentException);
      Assert.That(() => Write(Set(6, 2, tip with { Id = guid }, new PhotoshopComputedBrush())), Throws.ArgumentException);
      Assert.That(() => Write(Set(2, 0, tip with { Width = 3 })), Throws.ArgumentException);
      Assert.That(() => Write(Set(2, 0, tip with { BitDepth = 4 })), Throws.ArgumentException);
      Assert.That(() => Write(Set(2, 0, tip with { Width = 10001, Height = 1, PixelData = new byte[10001] })), Throws.ArgumentException);
      Assert.That(() => PhotoshopBrushFile.FromRawImages([]), Throws.ArgumentException);
    });
  }
}
