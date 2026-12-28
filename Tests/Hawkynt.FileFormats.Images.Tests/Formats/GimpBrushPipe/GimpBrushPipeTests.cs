using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.GimpBrushPipe.Tests;

[TestFixture]
public sealed class GimpBrushPipeTests {

  private static string _Folder => Path.Combine(AppContext.BaseDirectory, "GimpBrushPipeFixtures");

  private static byte[] _Bytes(string name) => File.ReadAllBytes(Path.Combine(_Folder, name));

  /// <summary>What GIMP makes of a pipe; see Fixtures/capture_oracle.py.</summary>
  public sealed record Expected(string File, string Name, int Spacing, IReadOnlyList<ExpectedCell> Cells) {
    public override string ToString() => this.File;
  }

  public sealed record ExpectedCell(int Width, int Height, int Depth, string Hash);

  private static List<Expected> _Table(string name) => [.. File.ReadLines(Path.Combine(_Folder, name))
    .Select(static line => line.Split('\t'))
    .GroupBy(static f => f[0])
    .Select(static group => {
      var pipe = group.First();
      return new Expected(pipe[0], pipe[3], int.Parse(pipe[4]), [.. group.Skip(1).Select(static f => new ExpectedCell(int.Parse(f[2]), int.Parse(f[3]), int.Parse(f[4]), f[5]))]);
    })];

  private static IEnumerable<Expected> _Fixtures() => _Table("expected.tsv");

  private static string _Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

  private static void _AssertAsGimp(GimpBrushPipeFile file, Expected expected) => Assert.Multiple(() => {
    Assert.That(file.Name, Is.EqualTo(expected.Name));
    Assert.That(file.Cells[0].Spacing, Is.EqualTo(expected.Spacing));
    Assert.That(file.Cells, Has.Count.EqualTo(expected.Cells.Count));
    for (var i = 0; i < expected.Cells.Count; ++i) {
      var picture = GimpBrushPipeFile.ToRawImage(file, i);
      var cell = expected.Cells[i];
      Assert.That((picture.Width, picture.Height), Is.EqualTo((cell.Width, cell.Height)), $"brush {i}");
      Assert.That(picture.Format, Is.EqualTo(cell.Depth == 1 ? PixelFormat.Gray8 : PixelFormat.Rgba32), $"brush {i}");
      Assert.That(_Hash(picture.PixelData), Is.EqualTo(cell.Hash), $"brush {i}");
    }
  });

  // ------------------------------------------------------------------------------------------
  // Against GIMP
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(_Fixtures))]
  [Category("Unit")]
  public void EveryBrush_LooksAsGimpOpensIt(Expected expected)
    => _AssertAsGimp(GimpBrushPipeReader.FromSpan(_Bytes(expected.File)), expected);

  [TestCaseSource(nameof(_Fixtures))]
  [Category("Unit")]
  public void APipe_IsWrittenBackByteForByte(Expected expected) {
    var data = _Bytes(expected.File);
    Assert.That(GimpBrushPipeWriter.ToBytes(GimpBrushPipeReader.FromSpan(data)), Is.EqualTo(data));
  }

  [TestCaseSource(nameof(_Fixtures))]
  [Category("Unit")]
  public void TheHeaderAlone_TellsWhatTheWholeFileHolds(Expected expected) {
    var data = _Bytes(expected.File);
    var file = GimpBrushPipeReader.FromSpan(data);
    var first = GimpBrushPipeFile.ToRawImage(file);
    var info = GimpBrushPipeFile.ReadImageInfo(data);
    Assert.That(info, Is.EqualTo(new ImageInfo(
      first.Width, first.Height, first.Format == PixelFormat.Gray8 ? 8 : 32, first.Format == PixelFormat.Gray8 ? "Grayscale" : "RGBA", "None", file.Cells.Count)));

    // With no more than the header of the first brush, the answer is the same or that it does not show yet.
    var header = data.AsSpan(0, Array.IndexOf(data, (byte)'\n', Array.IndexOf(data, (byte)'\n') + 1) + 1 + GimpBrushPipeReader.BrushHeaderSize);
    Assert.That(GimpBrushPipeFile.ReadImageInfo(header), file.ParameterText.Length == 0 ? Is.Null : Is.EqualTo(info));
  }

  /// <summary>
  /// The 26 pipes GIMP comes with, 11 of dexvert's samples and 3 of Krita's tests, in the folder GIH_SAMPLES names:
  /// data/, dex/ and krita/.
  /// </summary>
  [Test]
  [Category("Integration")]
  public void EveryRealPipe_LooksAsGimpOpensItAndIsWrittenBack([Values("data", "dex", "krita")] string folder) {
    var root = Environment.GetEnvironmentVariable("GIH_SAMPLES");
    if (string.IsNullOrEmpty(root))
      Assert.Ignore("GIH_SAMPLES names no folder of real brush pipes.");

    foreach (var line in File.ReadLines(Path.Combine(_Folder, "samples.tsv")).Select(static l => l.Split('\t')).Where(f => f[0].StartsWith(folder + "/", StringComparison.Ordinal))) {
      var data = File.ReadAllBytes(Path.Combine(root!, line[0]));
      var info = new FileInfo(Path.Combine(root!, line[0]));
      Assert.That(FormatRegistry.DetectFromFile(info), Is.EqualTo(ImageFormat.GimpBrushPipe), line[0]);
      var file = GimpBrushPipeReader.FromSpan(data);
      var lines = Enumerable.Range(0, file.Cells.Count).Select(i => {
        var picture = GimpBrushPipeFile.ToRawImage(file, i);
        return $"{i}\t{picture.Width}\t{picture.Height}\t{(picture.Format == PixelFormat.Gray8 ? 1 : 4)}\t{_Hash(picture.PixelData)}\n";
      });
      Assert.Multiple(() => {
        Assert.That(
          (file.Name, file.Cells.Count, file.Cells[0].Spacing, _Hash(Encoding.ASCII.GetBytes(string.Concat(lines)))),
          Is.EqualTo((line[2], int.Parse(line[1]), int.Parse(line[3]), line[4])), line[0]);

        // One file has a seventh brush where it says six; GIMP leaves that out, and so does the writer.
        var written = GimpBrushPipeWriter.ToBytes(file);
        Assert.That(data.Length - written.Length, Is.EqualTo(line[0] == "dex/1668137283_vine.gih" ? 20808 : 0), line[0]);
        Assert.That(data.AsSpan().StartsWith(written), Is.True, line[0]);
      });
    }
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

  private static readonly Dictionary<string, Func<GimpBrushPipeFile>> _WRITTEN = new() {
    ["written-grey.gih"] = static () => GimpBrushPipeFile.FromRawImages([_Picture(5, 7, PixelFormat.Gray8, 7), _Picture(3, 2, PixelFormat.Gray8, 41)]),
    ["written-color.gih"] = static () => GimpBrushPipeFile.FromRawImages([
      _Picture(9, 4, PixelFormat.Rgba32, 3, new("gimp-brush-pipe-name", "Größe\nzwei"), new("gimp-brush-pipe-spacing", "77"), new("gimp-brush-name", new string('é', 200))),
      _Picture(1, 1, PixelFormat.Rgba32, 90),
      _Picture(6, 6, PixelFormat.Rgb24, 13),
    ]),
    ["written-one.gih"] = static () => GimpBrushPipeFile.FromRawImage(_Picture(1, 1, PixelFormat.Gray8, 1)),
  };

  private static IEnumerable<string> _WrittenNames() => _WRITTEN.Keys;

  /// <summary>The files GIMP was asked about are the ones the writer makes. GIH_WRITTEN names a folder to make them in anew.</summary>
  [TestCaseSource(nameof(_WrittenNames))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatGimpRead(string name) {
    var data = GimpBrushPipeWriter.ToBytes(_WRITTEN[name]());
    if (Environment.GetEnvironmentVariable("GIH_WRITTEN") is { Length: > 0 } folder)
      File.WriteAllBytes(Path.Combine(folder, name), data);

    Assert.That(data, Is.EqualTo(_Bytes(name)));
  }

  [Test]
  [Category("Unit")]
  public void ColoursAndGrey_ComeBackAsTheyWere() {
    var grey = _Picture(5, 3, PixelFormat.Gray8, 17);
    var color = _Picture(5, 3, PixelFormat.Rgba32, 17);
    var file = GimpBrushPipeReader.FromSpan(GimpBrushPipeWriter.ToBytes(GimpBrushPipeFile.FromRawImages([grey, color])));
    Assert.Multiple(() => {
      Assert.That(GimpBrushPipeFile.ToRawImage(file, 0).PixelData, Is.EqualTo(grey.PixelData));
      Assert.That(GimpBrushPipeFile.ToRawImage(file, 1).PixelData, Is.EqualTo(color.PixelData));
    });
  }

  [Test]
  [Category("Unit")]
  public void NamesSpacingAndParameters_SurviveAsPictures() {
    var file = GimpBrushPipeReader.FromSpan(_Bytes("three-dimensions.gih"));
    var again = GimpBrushPipeFile.FromRawImages([.. Enumerable.Range(0, file.Cells.Count).Select(i => GimpBrushPipeFile.ToRawImage(file, i))]);
    Assert.Multiple(() => {
      Assert.That(again.Name, Is.EqualTo("Größe → drei"));
      Assert.That(again.ParameterText, Is.EqualTo(file.ParameterText));
      Assert.That(again.Cells.Select(static c => c.Spacing), Is.EqualTo(new[] { 55, 1, 1000, 55 }));
      Assert.That(again.Cells.Select(static c => c.Name), Is.EqualTo(new[] { "ä", "Untitled", "third", "clear" }));
    });

    // One of them alone is no longer a pipe in three dimensions.
    var one = GimpBrushPipeFile.FromRawImage(GimpBrushPipeFile.ToRawImage(file, 2));
    Assert.That(one.ParameterText, Is.EqualTo("ncells:1 cellwidth:6 cellheight:1 step:100 dim:1 cols:1 rows:1 placement:constant rank0:1 sel0:random"));
  }

  // ------------------------------------------------------------------------------------------
  // Parameters
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void Parameters_AreReadAndWrittenAsGimpDoes() {
    const string text = "ncells:4 cellwidth:6 cellheight:6 step:75 dim:3 cols:2 rows:2 placement:random rank0:2 sel0:pressure rank1:1 sel1:ytilt rank2:2 sel2:velocity";
    var parameters = GimpBrushPipeReader.FromSpan(_Bytes("three-dimensions.gih")).Parameters;
    Assert.Multiple(() => {
      Assert.That(parameters.ToString(), Is.EqualTo(text));
      Assert.That((parameters.CellCount, parameters.CellWidth, parameters.CellHeight, parameters.Step, parameters.Columns, parameters.Rows, parameters.Placement), Is.EqualTo((4, 6, 6, 75, 2, 2, "random")));
      Assert.That(parameters.Dimensions, Is.EqualTo(new GimpBrushPipeDimension[] { new(2, "pressure"), new(1, "ytilt"), new(2, "velocity") }));
    });
  }

  [TestCase("", "ncells:1 cellwidth:1 cellheight:1 step:100 dim:1 cols:1 rows:1 placement:constant rank0:1 sel0:random")]
  [TestCase("dim:9 rank3:7 rank4:8 what:ever step ncells:12x", "ncells:12 cellwidth:1 cellheight:1 step:100 dim:4 cols:1 rows:1 placement:constant rank0:1 sel0:random rank1:0 sel1:random rank2:0 sel2:random rank3:7 sel3:random")]
  [TestCase("rank1:5 dim:2 step:-3 cols:99999999999 sel1:", "ncells:1 cellwidth:1 cellheight:1 step:-3 dim:2 cols:2147483647 rows:1 placement:constant rank0:1 sel0:random rank1:0 sel1:")]
  [Category("Unit")]
  public void WhatIsMissingOrUnknown_HasTheDefaultOfGimp(string text, string expected)
    => Assert.That(GimpBrushPipeParameters.Parse(text).ToString(), Is.EqualTo(expected));

  [Test]
  [Category("Unit")]
  public void WithoutParameters_TheBrushesTakeTurns() {
    var parameters = GimpBrushPipeReader.FromSpan(_Bytes("mask-and-pattern.gih")).Parameters;
    Assert.That(parameters.Dimensions, Is.EqualTo(new GimpBrushPipeDimension[] { new(2, "incremental") }));
  }

  // ------------------------------------------------------------------------------------------
  // Detection
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(_Fixtures))]
  [Category("Unit")]
  public void APipe_IsKnownByItsBytes(Expected expected)
    => Assert.That(FormatRegistry.DetectFromBytes(_Bytes(expected.File)), Is.EqualTo(ImageFormat.GimpBrushPipe));

  [Test]
  [Category("Unit")]
  public void TheExtension_IsSharedWithGigaPaint() {
    var folder = Directory.CreateTempSubdirectory("gih");
    try {
      ImageFormat Detect(byte[] data) {
        var file = new FileInfo(Path.Combine(folder.FullName, Path.GetRandomFileName() + ".gih"));
        File.WriteAllBytes(file.FullName, data);
        return FormatRegistry.DetectFromFile(file);
      }

      var picture = _Picture(40, 30, PixelFormat.Rgb24, 7);
      Assert.Multiple(() => {
        Assert.That(Detect(_Bytes("confetti.gih")), Is.EqualTo(ImageFormat.GimpBrushPipe));
        Assert.That(Detect(FormatRegistry.GetEntry(ImageFormat.GigaPaint)!.ConvertFromRawImage!(picture)), Is.EqualTo(ImageFormat.GigaPaint));
        foreach (var other in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp })
          Assert.That(Detect(FormatRegistry.GetEntry(other)!.ConvertFromRawImage!(picture)), Is.EqualTo(other));
      });
    } finally {
      folder.Delete(true);
    }
  }

  // ------------------------------------------------------------------------------------------
  // Broken files
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(_Fixtures))]
  [Category("Unit")]
  public void AFileCutOffAnywhere_IsRefused(Expected expected) {
    var data = _Bytes(expected.File);

    // Where fewer bytes than the header of a pattern follow the last mask, GIMP takes the mask alone.
    var pattern = data.AsSpan().LastIndexOf("GPAT"u8) - 20;
    for (var length = 0; length < data.Length; length += Math.Max(1, data.Length / 300))
      if (pattern > 0 && length >= pattern && length < pattern + GimpBrushPipeReader.PatternHeaderSize)
        Assert.That(GimpBrushPipeReader.FromSpan(data.AsSpan(0, length)).Cells[^1].Kind, Is.EqualTo(GimpBrushPipeCellKind.Mask), $"{length} bytes");
      else
      Assert.That(() => GimpBrushPipeReader.FromSpan(data.AsSpan(0, length)), Throws.InstanceOf<InvalidDataException>(), $"{length} bytes");
  }

  private static byte[] _Pipe(string lines, params uint[] header)
    => [.. Encoding.Latin1.GetBytes(lines), .. header.SelectMany(static n => new[] { (byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n }), .. new byte[64]];

  private const uint _GIMP = 0x47494D50;

  [TestCase("\n1\n", 28u, 2u, 1u, 1u, 1u, _GIMP, "name")]
  [TestCase("a\n\n", 28u, 2u, 1u, 1u, 1u, _GIMP, "number of brushes")]
  [TestCase("a\n0\n", 28u, 2u, 1u, 1u, 1u, _GIMP, "number of brushes")]
  [TestCase("a\n-1\n", 28u, 2u, 1u, 1u, 1u, _GIMP, "number of brushes")]
  [TestCase("a\n1\n", 27u, 2u, 1u, 1u, 1u, _GIMP, "header of 27 bytes")]
  [TestCase("a\n1\n", 0xFFFFFFFFu, 2u, 1u, 1u, 1u, _GIMP, "header of 4294967295 bytes")]
  [TestCase("a\n1\n", 28u, 4u, 1u, 1u, 1u, _GIMP, "version 4")]
  [TestCase("a\n1\n", 28u, 2u, 0u, 1u, 1u, _GIMP, "0x1 pixels")]
  [TestCase("a\n1\n", 28u, 2u, 1u, 10001u, 1u, _GIMP, "1x10001 pixels")]
  [TestCase("a\n1\n", 28u, 2u, 10000u, 10000u, 4u, _GIMP, "400000000 bytes")]
  [TestCase("a\n1\n", 28u, 2u, 1u, 1u, 3u, _GIMP, "depth 3")]
  [TestCase("a\n1\n", 28u, 3u, 1u, 1u, 1u, _GIMP, "depth 1 is unknown in version 3")]
  [TestCase("a\n1\n", 28u, 2u, 1u, 1u, 1u, 0u, "letters GIMP")]
  [TestCase("a\n2147483647\n", 28u, 2u, 1u, 1u, 1u, _GIMP, "brush 2 of 2147483647")]
  [Category("Unit")]
  public void ABrokenHeader_IsRefusedByName(string lines, uint size, uint version, uint width, uint height, uint depth, uint magic, string expected)
    => Assert.That(
      () => GimpBrushPipeReader.FromSpan(_Pipe(lines, size, version, width, height, depth, magic, 10)),
      Throws.InstanceOf<InvalidDataException>().With.Message.Contains(expected));

  [Test]
  [Category("Unit")]
  public void TheWriter_RefusesWhatGimpWouldNotRead() {
    static GimpBrushPipeFile Pipe(params GimpBrushPipeCell[] cells) => new() { Cells = cells };
    var cell = new GimpBrushPipeCell { Width = 2, Height = 2, PixelData = new byte[4] };
    Assert.Multiple(() => {
      Assert.That(() => GimpBrushPipeWriter.ToBytes(Pipe(cell)), Throws.Nothing);
      Assert.That(() => GimpBrushPipeWriter.ToBytes(Pipe()), Throws.ArgumentException);
      Assert.That(() => GimpBrushPipeWriter.ToBytes(Pipe(cell with { Width = 3 })), Throws.ArgumentException);
      Assert.That(() => GimpBrushPipeWriter.ToBytes(Pipe(cell with { Width = 10001, Height = 1, PixelData = new byte[10001] })), Throws.ArgumentException);
      Assert.That(() => GimpBrushPipeWriter.ToBytes(Pipe(cell with { Version = 3 })), Throws.ArgumentException);
      Assert.That(() => GimpBrushPipeWriter.ToBytes(Pipe(cell with { Version = 4 })), Throws.ArgumentException);
      Assert.That(() => GimpBrushPipeWriter.ToBytes(Pipe(cell with { Kind = GimpBrushPipeCellKind.MaskAndPattern })), Throws.ArgumentException);
      Assert.That(() => GimpBrushPipeFile.FromRawImages([]), Throws.ArgumentException);
    });
  }
}
