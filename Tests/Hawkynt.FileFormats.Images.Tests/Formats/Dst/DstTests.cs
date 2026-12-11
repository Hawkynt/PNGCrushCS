using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Bmp;
using FileFormat.Core;
using FileFormat.Jpeg;
using FileFormat.Pes;
using FileFormat.Png;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Dst.Tests;

/// <summary>
/// Tajima DST held to pyembroidery: the stitch list it reads from the same bytes, files it wrote,
/// and the PES it converts them to.
/// </summary>
/// <remarks>
/// Fixtures\Dst\PROVENANCE.txt says how every fixture was produced. The comparisons against the
/// captured pyembroidery output run everywhere; the ones that ask pyembroidery live are skipped on
/// a machine without it.
/// </remarks>
[TestFixture]
public sealed class DstTests {

  private static readonly string[] _FixtureNames = ["outline_fill", "plain", "sequins"];

  private static string _FixtureDirectory => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Dst");

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(_FixtureDirectory, name));

  private static readonly Dictionary<DstCommand, string> _PyEmbroideryNames = new() {
    [DstCommand.Stitch] = "STITCH",
    [DstCommand.Jump] = "JUMP",
    [DstCommand.Trim] = "TRIM",
    [DstCommand.End] = "END",
    [DstCommand.ColorChange] = "COLOR_CHANGE",
    [DstCommand.SequinMode] = "SEQUIN_MODE",
    [DstCommand.SequinEject] = "SEQUIN_EJECT",
  };

  private static List<string> _Lines(DstFile file)
    => file.Stitches.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.X},{s.Y},{_PyEmbroideryNames[s.Command]}")).ToList();

  // ============================================================================================
  // Pictures
  // ============================================================================================

  /// <summary>An opaque picture in <paramref name="colors"/> colours, in stripes and blocks.</summary>
  private static RawImage _Blocks(int width, int height, int colors) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var index = (x / 3 + y / 2 * 5) % colors;
      var at = (y * width + x) * 3;
      pixels[at] = (byte)(index * 37 + 11);
      pixels[at + 1] = (byte)(255 - index * 23);
      pixels[at + 2] = (byte)(index * 71 % 256);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  private static RawImage _Gradient(int width, int height) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 3;
      pixels[at] = (byte)(x * 255 / Math.Max(1, width - 1));
      pixels[at + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
      pixels[at + 2] = (byte)((x + y) * 3);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  private static DstFile _ReadBack(RawImage picture) => DstReader.FromBytes(DstWriter.ToBytes(DstFile.FromRawImage(picture)));

  // ============================================================================================
  // The reader against pyembroidery's reading of the same bytes, captured
  // ============================================================================================

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void TheStitchListIsTheOnePyEmbroideryRead(string name) {
    var file = DstReader.FromBytes(_Fixture(name + ".dst"));
    var expected = File.ReadAllLines(Path.Combine(_FixtureDirectory, name + ".stitches.txt"))
      .Where(static line => !line.StartsWith("META ", StringComparison.Ordinal) && !line.StartsWith("THREAD ", StringComparison.Ordinal))
      .ToList();

    Assert.That(_Lines(file), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void TheHeaderMetadataAndThreadsAreThePyEmbroideryRead(string name) {
    var file = DstReader.FromBytes(_Fixture(name + ".dst"));
    var lines = File.ReadAllLines(Path.Combine(_FixtureDirectory, name + ".stitches.txt"));
    var meta = lines.Where(static l => l.StartsWith("META ", StringComparison.Ordinal))
      .Select(static l => l[5..].Split('=', 2))
      .ToDictionary(static p => p[0], static p => p[1]);
    var threads = lines.Where(static l => l.StartsWith("THREAD ", StringComparison.Ordinal)).Select(static l => l[7..]).ToList();

    Assert.Multiple(() => {
      Assert.That(file.Label, Is.EqualTo(meta["name"]));
      Assert.That(file.Author, Is.EqualTo(meta.GetValueOrDefault("author")));
      Assert.That(file.Copyright, Is.EqualTo(meta.GetValueOrDefault("copyright")));
      Assert.That(file.StatedRecordCount, Is.EqualTo(int.Parse(meta["ST"], CultureInfo.InvariantCulture)));
      Assert.That(file.StatedColorChanges, Is.EqualTo(int.Parse(meta["CO"], CultureInfo.InvariantCulture)));
      Assert.That(file.PreviousFile, Is.EqualTo(meta["PD"]));
      Assert.That(
        file.Threads.Select(static t => string.Create(CultureInfo.InvariantCulture, $"#{t.Color:x6},{t.Description},{t.Catalog}")),
        Is.EqualTo(threads));
    });
  }

  /// <summary>
  /// The design drawn from the DST is the design drawn from the PES pyembroidery converted it to:
  /// the same stitches in the same places in the same threads.
  /// </summary>
  [TestCase("outline_fill")]
  [TestCase("plain")]
  [Category("Unit")]
  public void TheDrawnDesignIsTheOneThePyEmbroideryConvertedPesDraws(string name) {
    var dst = DstReader.FromBytes(_Fixture(name + ".dst"));
    var pes = PesReader.FromBytes(_Fixture(name + ".pes"));
    var ours = DstFile.ToRawImage(dst);
    var theirs = PesFile.ToRawImage(pes);

    Assert.That((ours.Width, ours.Height), Is.EqualTo((theirs.Width, theirs.Height)));
    if (dst.Threads.Count != 0) {
      Assert.That(ours.PixelData, Is.EqualTo(theirs.PixelData));
      return;
    }

    // A plain DST names no threads, so the two readers choose colours independently; what has to
    // agree is where thread lies and how it is divided between blocks.
    var map = new Dictionary<(byte, byte, byte), (byte, byte, byte)>();
    for (var i = 0; i < ours.PixelData.Length; i += 3) {
      var a = (ours.PixelData[i], ours.PixelData[i + 1], ours.PixelData[i + 2]);
      var b = (theirs.PixelData[i], theirs.PixelData[i + 1], theirs.PixelData[i + 2]);
      if (map.TryGetValue(a, out var seen))
        Assert.That(b, Is.EqualTo(seen), $"pixel {i / 3}");
      else
        map[a] = b;
    }

    Assert.That(map.Values.Distinct().Count(), Is.EqualTo(map.Count), "one colour on each side for each block");
  }

  // ============================================================================================
  // The reader and writer against pyembroidery, live
  // ============================================================================================

  private const string _DumpScript = """
    import sys
    import pyembroidery as p
    names = {p.STITCH: "STITCH", p.JUMP: "JUMP", p.TRIM: "TRIM", p.STOP: "STOP", p.END: "END",
             p.COLOR_CHANGE: "COLOR_CHANGE", p.SEQUIN_MODE: "SEQUIN_MODE", p.SEQUIN_EJECT: "SEQUIN_EJECT"}
    pattern = p.read_dst(sys.argv[1])
    for x, y, command in pattern.stitches:
        print("%d,%d,%s" % (x, y, names[command & p.COMMAND_MASK]))
    for thread in pattern.threadlist:
        print("THREAD #%06x" % (thread.color & 0xFFFFFF))
    """;

  /// <summary>pyembroidery's stitch list for a file, or the test skipped where it is not installed.</summary>
  internal static List<string> PyEmbroideryRead(string path) {
    var python = OperatingSystem.IsWindows() ? "python" : "python3";
    var startInfo = new ProcessStartInfo(python) {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    };
    startInfo.ArgumentList.Add("-c");
    startInfo.ArgumentList.Add(_DumpScript);
    startInfo.ArgumentList.Add(path);

    Process? process = null;
    try {
      process = Process.Start(startInfo);
    } catch (System.ComponentModel.Win32Exception) {
      // No Python on the path, which is not a disagreement.
    }

    if (process == null)
      Assert.Ignore($"no {python} on this machine to ask");

    using (process) {
      var output = process!.StandardOutput.ReadToEndAsync();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      if (error.Contains("No module named", StringComparison.Ordinal))
        Assert.Ignore("pyembroidery is not installed for this machine's Python");

      Assert.That(process.ExitCode, Is.Zero, error);
      return output.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(static l => l.TrimEnd('\r')).ToList();
    }
  }

  private static List<string> _OurRead(DstFile file)
    => _Lines(file).Concat(file.Threads.Select(static t => string.Create(CultureInfo.InvariantCulture, $"THREAD #{t.Color:x6}"))).ToList();

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsTheFixturesAsTheReaderDoes(string name) {
    var path = Path.Combine(_FixtureDirectory, name + ".dst");
    Assert.That(_OurRead(DstReader.FromBytes(File.ReadAllBytes(path))), Is.EqualTo(PyEmbroideryRead(path)));
  }

  private static IEnumerable<TestCaseData> _WriterPictures() {
    yield return new TestCaseData(_Blocks(1, 1, 1)).SetArgDisplayNames("1x1");
    yield return new TestCaseData(_Blocks(7, 3, 4)).SetArgDisplayNames("7x3, four colours");
    yield return new TestCaseData(_Blocks(64, 48, 8)).SetArgDisplayNames("64x48, eight colours");
    yield return new TestCaseData(_Blocks(301, 9, 29)).SetArgDisplayNames("301x9, the most colours a header names");
    yield return new TestCaseData(_Gradient(64, 48)).SetArgDisplayNames("64x48 gradient");
    yield return new TestCaseData(_TransparentEdges()).SetArgDisplayNames("transparent edges");
  }

  /// <summary>Opaque only in the middle, so the frame survives only through the writer's anchors.</summary>
  private static RawImage _TransparentEdges() {
    var pixels = new byte[20 * 10 * 4];
    for (var y = 3; y < 7; ++y)
    for (var x = 5; x < 15; ++x) {
      var at = (y * 20 + x) * 4;
      pixels[at] = (byte)(x < 10 ? 200 : 20);
      pixels[at + 1] = 40;
      pixels[at + 2] = (byte)(y * 30);
      pixels[at + 3] = 255;
    }

    return new() { Width = 20, Height = 10, Format = PixelFormat.Rgba32, PixelData = pixels };
  }

  [TestCaseSource(nameof(_WriterPictures))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsWhatTheWriterWroteAsTheReaderDoes(RawImage picture) {
    var directory = Directory.CreateTempSubdirectory("dst");
    try {
      var path = Path.Combine(directory.FullName, "written.dst");
      File.WriteAllBytes(path, DstWriter.ToBytes(DstFile.FromRawImage(picture)));
      Assert.That(_OurRead(DstReader.FromBytes(File.ReadAllBytes(path))), Is.EqualTo(PyEmbroideryRead(path)));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  // ============================================================================================
  // Header
  // ============================================================================================

  [TestCaseSource(nameof(_WriterPictures))]
  [Category("Unit")]
  public void TheWrittenHeaderExtentsAreTheBoundsOfTheStitches(RawImage picture) {
    var file = _ReadBack(picture);
    Assert.Multiple(() => {
      Assert.That(file.StatedPlusX, Is.EqualTo(file.MaxX), "+X");
      Assert.That(file.StatedMinusX, Is.EqualTo(-file.MinX), "-X");
      Assert.That(file.StatedPlusY, Is.EqualTo(-file.MinY), "+Y is the reach upward");
      Assert.That(file.StatedMinusY, Is.EqualTo(file.MaxY), "-Y is the reach downward");
      Assert.That(file.StatedRecordCount, Is.EqualTo((DstWriter.ToBytes(DstFile.FromRawImage(picture)).Length - 512) / 3));
      Assert.That(file.StatedColorChanges, Is.EqualTo(file.Stitches.Count(static s => s.Command == DstCommand.ColorChange)));
      Assert.That((file.StatedEndX, -file.StatedEndY), Is.EqualTo((file.Stitches[^1].X, file.Stitches[^1].Y)), "AX/AY");
    });
  }

  [TestCaseSource(nameof(_WriterPictures))]
  [Category("Unit")]
  public void ReadImageInfo_AgreesWithAFullDecode(RawImage picture) {
    var bytes = DstWriter.ToBytes(DstFile.FromRawImage(picture));
    var info = DstFile.ReadImageInfo(bytes.AsSpan(0, 512));
    var image = DstFile.ToRawImage(DstReader.FromBytes(bytes));

    Assert.That(info, Is.Not.Null);
    Assert.Multiple(() => {
      Assert.That(info!.Value.Width, Is.EqualTo(image.Width));
      Assert.That(info.Value.Height, Is.EqualTo(image.Height));
      Assert.That(info.Value.Width, Is.EqualTo(picture.Width), "the writer keeps the picture's frame");
      Assert.That(info.Value.Height, Is.EqualTo(picture.Height));
      Assert.That(info.Value.BitsPerPixel, Is.EqualTo(24));
      Assert.That(info.Value.FrameCount, Is.EqualTo(1));
    });
  }

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void ReadImageInfo_AgreesWithAFullDecodeOfAFilePyEmbroideryWrote(string name) {
    var bytes = _Fixture(name + ".dst");
    var info = DstFile.ReadImageInfo(bytes);
    var image = DstFile.ToRawImage(DstReader.FromBytes(bytes));

    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height), Is.EqualTo((image.Width, image.Height)));
  }

  // ============================================================================================
  // Writer
  // ============================================================================================

  [TestCaseSource(nameof(_WriterPictures))]
  [Category("Unit")]
  public void EveryRecordTheWriterEmitsMovesAtMost121UnitsAndEnds(RawImage picture) {
    var bytes = DstWriter.ToBytes(DstFile.FromRawImage(picture));
    Assert.That((bytes.Length - 512) % 3, Is.Zero);
    for (var at = 512; at < bytes.Length; at += 3) {
      var b2 = bytes[at + 2];
      Assert.That(b2 & 3, Is.EqualTo(3), $"record at {at}");
      if (at + 3 == bytes.Length)
        Assert.That((bytes[at], bytes[at + 1], b2), Is.EqualTo(((byte)0, (byte)0, (byte)0xF3)), "the end record");
    }
  }

  [TestCase(PixelFormat.Rgb24)]
  [TestCase(PixelFormat.Rgba32)]
  [TestCase(PixelFormat.Bgra32)]
  [Category("Unit")]
  public void RoundTrip_APictureWithFewerColoursThanTheHeaderNamesIsLossless(PixelFormat format) {
    var source = _Blocks(37, 21, 12);
    var input = format == PixelFormat.Rgb24 ? source : _As(source, format);
    var again = DstFile.ToRawImage(_ReadBack(input));

    Assert.That((again.Width, again.Height), Is.EqualTo((37, 21)));
    Assert.That(again.ToRgb24(), Is.EqualTo(source.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_ThroughTheRegistryIsLossless() {
    var source = _Blocks(23, 11, 5);
    var entry = FormatRegistry.GetEntry(ImageFormat.Dst);
    Assert.That(entry, Is.Not.Null);
    Assert.That(entry!.ConvertFromRawImage, Is.Not.Null);
    Assert.That(FormatRegistry.SupportedWriteFormats.Select(static e => e.Format), Does.Contain(ImageFormat.Dst));

    var bytes = entry.ConvertFromRawImage!(source);
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Dst));
    Assert.That(entry.LoadRawImageFromBytes(bytes)!.ToRgb24(), Is.EqualTo(source.ToRgb24()));
  }

  private static RawImage _As(RawImage rgb, PixelFormat format) {
    var rgba = new byte[rgb.Width * rgb.Height * 4];
    for (var i = 0; i < rgb.Width * rgb.Height; ++i) {
      var (r, g, b) = (rgb.PixelData[i * 3], rgb.PixelData[i * 3 + 1], rgb.PixelData[i * 3 + 2]);
      (rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2]) = format == PixelFormat.Bgra32 ? (b, g, r) : (r, g, b);
      rgba[i * 4 + 3] = 255;
    }

    return new() { Width = rgb.Width, Height = rgb.Height, Format = format, PixelData = rgba };
  }

  [Test]
  [Category("Unit")]
  public void TransparencyIsBareClothAndTheFrameSurvives() {
    var image = DstFile.ToRawImage(_ReadBack(_TransparentEdges()));
    Assert.Multiple(() => {
      Assert.That((image.Width, image.Height), Is.EqualTo((20, 10)));
      Assert.That(image.PixelData.AsSpan(0, 3).ToArray(), Is.EqualTo(new byte[] { 255, 255, 255 }), "a transparent corner");
      var inside = (4 * 20 + 6) * 3;
      Assert.That(image.PixelData.AsSpan(inside, 3).ToArray(), Is.EqualTo(new byte[] { 200, 40, 120 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void APictureWithMoreColoursThanTheHeaderNamesIsFoldedIntoTheChart() {
    var picture = _Gradient(64, 48);
    var file = _ReadBack(picture);
    var image = DstFile.ToRawImage(file);

    Assert.Multiple(() => {
      Assert.That(file.Threads, Has.Count.LessThanOrEqualTo(DstWriter.ThreadCapacity("Untitled")));
      Assert.That(file.Threads, Has.Count.GreaterThan(1));
      Assert.That(file.Threads.Select(static t => t.Color), Is.SubsetOf(PesThreadChartColours()));
      Assert.That(file.Threads.Select(static t => t.Color).Distinct().Count(), Is.EqualTo(file.Threads.Count), "one block per thread");
      Assert.That((image.Width, image.Height), Is.EqualTo((64, 48)));
    });

    // Every pixel is sewn: each carries one of the threads, and nothing is left as bare cloth
    // unless its thread is the chart's own white-ish one.
    var threadColours = file.Threads.Select(static t => t.Color).ToHashSet();
    for (var i = 0; i < image.PixelData.Length; i += 3) {
      var colour = (image.PixelData[i] << 16) | (image.PixelData[i + 1] << 8) | image.PixelData[i + 2];
      Assert.That(threadColours, Does.Contain(colour), $"pixel {i / 3}");
    }
  }

  private static IEnumerable<int> PesThreadChartColours() {
    // The writer's chart is the PES one; read it the way a user would, through a PES file.
    for (var index = 0; index < 65; ++index) {
      var pes = new PesFile {
        Blocks = [new PesStitchBlock { ThreadIndex = index, Points = [(0, 0), (1, 0)] }],
      };
      yield return PesReader.FromBytes(PesWriter.ToBytes(pes)).Blocks[0].Color;
    }
  }

  [Test]
  [Category("Unit")]
  public void TheWidestPictureTheHeaderCanStateIsWrittenAndOneWiderIsRefused() {
    var widest = new RawImage { Width = 100_000, Height = 1, Format = PixelFormat.Rgb24, PixelData = new byte[300_000] };
    var file = _ReadBack(widest);
    Assert.That((file.Width, file.Height), Is.EqualTo((100_000, 1)));
    Assert.That(DstFile.ReadImageInfo(DstWriter.ToBytes(DstFile.FromRawImage(widest)))!.Value.Width, Is.EqualTo(100_000));

    var wider = new RawImage { Width = 100_001, Height = 1, Format = PixelFormat.Rgb24, PixelData = new byte[300_003] };
    Assert.Throws<ArgumentOutOfRangeException>(() => DstFile.FromRawImage(wider));
  }

  [Test]
  [Category("Unit")]
  public void AFullyTransparentPictureIsRefusedBecauseThereIsNothingToSew() {
    var empty = new RawImage { Width = 2, Height = 2, Format = PixelFormat.Rgba32, PixelData = new byte[16] };
    Assert.Throws<ArgumentException>(() => DstFile.FromRawImage(empty));
  }

  // ============================================================================================
  // Stitch lists: trims, colour changes, sequins, metadata
  // ============================================================================================

  private static DstFile _Design() => new() {
    Label = "DESIGN",
    Author = "Somebody",
    Copyright = "2026",
    PreviousEndX = 12,
    PreviousEndY = -7,
    PreviousFile = "PART1",
    ExtraFields = [new("ZZ", "extra field")],
    Threads = [new DstThread(0xED171F, "Red", "800"), new DstThread(0x0A55A3, "Blue", "405")],
    Stitches = [
      new(0, 0, DstCommand.Stitch),
      new(40, 0, DstCommand.Stitch),
      new(40, 300, DstCommand.Stitch),
      new(40, 300, DstCommand.Trim),
      new(-200, -150, DstCommand.Jump),
      new(-200, -150, DstCommand.ColorChange),
      new(-190, -150, DstCommand.Stitch),
      new(-180, -140, DstCommand.Stitch),
      new(-180, -140, DstCommand.SequinMode),
      new(-160, -140, DstCommand.SequinEject),
      new(-140, -140, DstCommand.SequinEject),
      new(-140, -140, DstCommand.SequinMode),
      new(-100, -100, DstCommand.Stitch),
      new(-100, -100, DstCommand.End),
    ],
  };

  [Test]
  [Category("Unit")]
  public void TrimsColourChangesAndSequinsComeBackWhereTheyWerePut() {
    var again = DstReader.FromBytes(DstWriter.ToBytes(_Design()));
    var commands = again.Stitches.Where(static s => s.Command is not (DstCommand.Stitch or DstCommand.Jump)).ToList();

    Assert.That(commands, Is.EqualTo(new DstStitch[] {
      new(40, 300, DstCommand.Trim),
      new(-200, -150, DstCommand.ColorChange),
      new(-180, -140, DstCommand.SequinMode),
      new(-160, -140, DstCommand.SequinEject),
      new(-140, -140, DstCommand.SequinEject),
      new(-140, -140, DstCommand.SequinMode),
      new(-100, -100, DstCommand.End),
    }));

    // Every position the design sews to is reached, long moves split into steps on the way.
    var sewn = again.Stitches.Where(static s => s.Command == DstCommand.Stitch).Select(static s => (s.X, s.Y)).ToHashSet();
    Assert.That(sewn, Is.SupersetOf(new[] { (0, 0), (40, 0), (40, 300), (-190, -150), (-180, -140), (-100, -100) }));
  }

  [Test]
  [Category("Unit")]
  public void SequinModeRecordsAreReadAsSequinModeAndDropsInsideItAsSequins() {
    var file = DstReader.FromBytes(_Fixture("sequins.dst"));
    var commands = file.Stitches.Select(static s => s.Command).ToList();
    var on = commands.IndexOf(DstCommand.SequinMode);
    var off = commands.LastIndexOf(DstCommand.SequinMode);

    Assert.Multiple(() => {
      Assert.That(off, Is.GreaterThan(on));
      Assert.That(commands.Skip(on + 1).Take(off - on - 1), Is.All.EqualTo(DstCommand.SequinEject));
      Assert.That(commands.Count(static c => c == DstCommand.SequinEject), Is.EqualTo(8));
    });

    // Written again, the stitch list is the same one.
    Assert.That(DstReader.FromBytes(DstWriter.ToBytes(file)).Stitches, Is.EqualTo(file.Stitches));
  }

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void AFixtureWrittenAgainReadsAsTheSameStitchListAndMetadata(string name) {
    var file = DstReader.FromBytes(_Fixture(name + ".dst"));
    var again = DstReader.FromBytes(DstWriter.ToBytes(file));

    Assert.Multiple(() => {
      Assert.That(again.Stitches, Is.EqualTo(file.Stitches));
      Assert.That(again.Threads, Is.EqualTo(file.Threads));
      Assert.That(again.Label, Is.EqualTo(file.Label));
      Assert.That(again.Author, Is.EqualTo(file.Author));
      Assert.That(again.Copyright, Is.EqualTo(file.Copyright));
      Assert.That(DstFile.ToRawImage(again).PixelData, Is.EqualTo(DstFile.ToRawImage(file).PixelData));
    });
  }

  [Test]
  [Category("Unit")]
  public void EveryHeaderFieldSurvivesWriteAndRead() {
    var design = _Design();
    var again = DstReader.FromBytes(DstWriter.ToBytes(design));

    Assert.Multiple(() => {
      Assert.That(again.Label, Is.EqualTo("DESIGN"));
      Assert.That(again.Author, Is.EqualTo("Somebody"));
      Assert.That(again.Copyright, Is.EqualTo("2026"));
      Assert.That(again.PreviousEndX, Is.EqualTo(12));
      Assert.That(again.PreviousEndY, Is.EqualTo(-7));
      Assert.That(again.PreviousFile, Is.EqualTo("PART1"));
      Assert.That(again.ExtraFields, Is.EqualTo(new[] { new KeyValuePair<string, string>("ZZ", "extra field") }));
      Assert.That(again.Threads, Is.EqualTo(design.Threads));
    });
  }

  [Test]
  [Category("Unit")]
  public void APlainDstIsDrawnInADistinctColourPerBlock() {
    var file = DstReader.FromBytes(_Fixture("plain.dst"));
    var image = DstFile.ToRawImage(file);
    var colours = new HashSet<int>();
    for (var i = 0; i < image.PixelData.Length; i += 3)
      colours.Add((image.PixelData[i] << 16) | (image.PixelData[i + 1] << 8) | image.PixelData[i + 2]);

    Assert.That(file.Threads, Is.Empty);
    Assert.That(colours, Has.Count.EqualTo(3), "white cloth and one colour for each of the two blocks");
  }

  [Test]
  [Category("Unit")]
  public void HeaderFieldsThatDoNotFitAreRefusedRatherThanCut() {
    var design = _Design();
    var crowded = new DstFile {
      Stitches = design.Stitches,
      Threads = Enumerable.Range(0, 40).Select(static i => new DstThread(i * 1000)).ToArray(),
    };
    Assert.Throws<ArgumentException>(() => DstWriter.ToBytes(crowded));
  }

  // ============================================================================================
  // Detection and refusal
  // ============================================================================================

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void AFileIsDetectedByItsHeaderStructure(string name)
    => Assert.That(FormatRegistry.DetectFromBytes(_Fixture(name + ".dst")), Is.EqualTo(ImageFormat.Dst));

  private static IEnumerable<TestCaseData> _Foreign() {
    var picture = _Blocks(16, 12, 6);
    yield return new TestCaseData(JpegWriter.ToBytes(JpegFile.FromRawImage(picture))).SetArgDisplayNames("jpeg");
    yield return new TestCaseData(PngWriter.ToBytes(PngFile.FromRawImage(picture))).SetArgDisplayNames("png");
    yield return new TestCaseData(BmpWriter.ToBytes(BmpFile.FromRawImage(picture))).SetArgDisplayNames("bmp");
  }

  [TestCaseSource(nameof(_Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => DstReader.FromBytes(foreign));
      Assert.That(FormatRegistry.DetectFromBytes(foreign), Is.Not.EqualTo(ImageFormat.Dst));
      Assert.That(DstFile.ReadImageInfo(foreign), Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void ATextFileThatMerelyBeginsWithLaIsNotADst() {
    var text = Encoding.ASCII.GetBytes("LA: a shopping list\r\nmilk\r\n" + new string(' ', 600));
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => DstReader.FromBytes(text));
      Assert.That(FormatRegistry.DetectFromBytes(text), Is.Not.EqualTo(ImageFormat.Dst));
    });
  }

  [Test]
  [Category("Unit")]
  public void AFileCutInsideTheHeaderIsRefused() {
    var bytes = _Fixture("plain.dst");
    var error = Assert.Throws<InvalidDataException>(() => DstReader.FromBytes(bytes.AsSpan(0, 300).ToArray()));
    Assert.That(error!.Message, Does.Contain("header"));
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(5)]
  [Category("Unit")]
  public void AFileCutBeforeItsEndRecordIsRefusedAsTruncated(int bytesCut) {
    var bytes = _Fixture("plain.dst");
    var end = Array.LastIndexOf(bytes, (byte)0xF3) + 1;
    var cut = bytes.AsSpan(0, end - 3 - bytesCut).ToArray();
    var error = Assert.Throws<InvalidDataException>(() => DstReader.FromBytes(cut));
    Assert.That(error!.Message, Does.Contain("truncated"));
  }

  [Test]
  [Category("Unit")]
  public void ARecordWithoutItsSetBitsIsRefusedAsCorrupt() {
    var bytes = _Fixture("plain.dst");
    bytes[512 + 3 * 4 + 2] &= 0xFC;
    var error = Assert.Throws<InvalidDataException>(() => DstReader.FromBytes(bytes));
    Assert.That(error!.Message, Does.Contain("record 4"));
  }

  [Test]
  [Category("Unit")]
  public void AHeaderWithNoStitchesAfterItIsRefused() {
    var bytes = _Fixture("plain.dst").AsSpan(0, 512).ToArray().Concat(new byte[] { 0, 0, 0xF3 }).ToArray();
    var error = Assert.Throws<InvalidDataException>(() => DstReader.FromBytes(bytes));
    Assert.That(error!.Message, Does.Contain("no stitches"));
  }

  /// <summary>
  /// Each record moves at most 121 units, so a few kilobytes of jumps reach a frame far larger than
  /// anything sensible to draw. The reader says so instead of allocating it.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void ADesignTooLargeToDrawIsRefusedBeforeAnythingIsAllocated() {
    var header = _Fixture("plain.dst").AsSpan(0, 512).ToArray();
    var records = new List<byte>();
    for (var i = 0; i < 200; ++i)
      records.AddRange([0x05, 0x05, 0x87]); // jump +121, 0
    for (var i = 0; i < 200; ++i)
      records.AddRange([0x50, 0x50, 0x93]); // jump 0, +121 downward
    records.AddRange([0x01, 0x00, 0x03]); // one stitch
    records.AddRange([0x00, 0x00, 0xF3]);

    var error = Assert.Throws<InvalidDataException>(() => DstReader.FromBytes(header.Concat(records).ToArray()));
    Assert.That(error!.Message, Does.Contain("more than"));
  }

  // ============================================================================================
  // The sample corpus
  // ============================================================================================

  /// <summary>
  /// Reads every <c>.dst</c> in the directory <c>DST_CORPUS</c> names, such as the Tajima samples of
  /// https://sembiance.com/fileFormatSamples/image/tajimaStich/, which are not redistributable.
  /// Each has to be detected, decode, agree with its own header and, where pyembroidery is
  /// installed, read as the stitch list pyembroidery reads.
  /// </summary>
  [Test]
  [Explicit("Needs DST_CORPUS pointing at a directory of .dst files.")]
  [Category("Integration")]
  public void TheSampleCorpus() {
    var directory = Environment.GetEnvironmentVariable("DST_CORPUS");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("DST_CORPUS is not set to an existing directory.");

    var files = Directory.GetFiles(directory, "*.dst");
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var bytes = File.ReadAllBytes(path);
      var file = DstReader.FromBytes(bytes);
      var image = DstFile.ToRawImage(file);
      var info = DstFile.ReadImageInfo(bytes.AsSpan(0, 512))!.Value;
      var name = Path.GetFileName(path);

      Assert.Multiple(() => {
        Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Dst), name);
        Assert.That((info.Width, info.Height), Is.EqualTo((image.Width, image.Height)), name);
        Assert.That((file.StatedPlusX, file.StatedMinusX, file.StatedPlusY, file.StatedMinusY),
          Is.EqualTo((file.MaxX, -file.MinX, -file.MinY, file.MaxY)), name + " header extents");
        Assert.That(file.StatedRecordCount, Is.EqualTo(Array.LastIndexOf(bytes, (byte)0xF3) / 3 - 170), name + " ST");
        Assert.That(file.StatedColorChanges, Is.EqualTo(file.Stitches.Count(static s => s.Command == DstCommand.ColorChange)), name + " CO");
        Assert.That(_OurRead(file), Is.EqualTo(PyEmbroideryRead(path)), name + " against pyembroidery");
      });
    }
  }
}
