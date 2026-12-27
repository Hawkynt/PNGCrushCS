using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.AmecoNew;
using FileFormat.BitsVoltsBro;
using FileFormat.Core;
using FileFormat.DataStitchStx;
using FileFormat.ElnaEmd;
using FileFormat.EltacExy;
using FileFormat.FortronFxy;
using FileFormat.GunoldStc;
using FileFormat.HappyTap;
using FileFormat.InbroInb;
using FileFormat.JanomeJpx;
using FileFormat.MitsubishiMit;
using FileFormat.SpxEmbroidery;
using FileFormat.TajimaTbf;
using FileFormat.Toyota100;
using FileFormat.Toyota10o;
using FileFormat.WilcomEmb;
using FileFormat.ZengHsingZhs;
using FileFormat.ZskDsb;
using FileFormat.ZskDsz;
using FileFormat.ZskZxy;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Embroidery.Tests;

/// <summary>
/// The minor embroidery machine formats, Tajima TBF, ZSK DSZ/DSB/ZXY and the Wilcom EMB previews,
/// held to pyembroidery's reading of the same bytes.
/// </summary>
/// <remarks>
/// Fixtures\Embroidery\PROVENANCE.txt says where every fixture comes from and how its expected
/// reading was captured. The captured comparisons run everywhere; the ones that ask pyembroidery
/// live are skipped on a machine without it.
/// </remarks>
[TestFixture]
public sealed class MinorEmbroideryFormatTests {

  private static string _FixtureDirectory => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Embroidery");

  private static string _Path(string name) => Path.Combine(_FixtureDirectory, name);

  private static readonly Dictionary<EmbroideryCommand, string> _Names = new() {
    [EmbroideryCommand.Stitch] = "STITCH",
    [EmbroideryCommand.Jump] = "JUMP",
    [EmbroideryCommand.Trim] = "TRIM",
    [EmbroideryCommand.Stop] = "STOP",
    [EmbroideryCommand.End] = "END",
    [EmbroideryCommand.ColorChange] = "COLOR_CHANGE",
    [EmbroideryCommand.SequinMode] = "SEQUIN_MODE",
    [EmbroideryCommand.SequinEject] = "SEQUIN_EJECT",
    [EmbroideryCommand.NeedleSet] = "NEEDLE_SET",
  };

  /// <summary>Every fixture, the format it is, and how this package reads its pattern.</summary>
  private static readonly (string File, ImageFormat Format, Func<byte[], EmbroideryPattern> Read)[] _Fixtures = [
    ("random1-wilcom.10O", ImageFormat.Toyota10o, static d => Toyota10oReader.FromBytes(d).Pattern),
    ("spiralbox-premier.10o", ImageFormat.Toyota10o, static d => Toyota10oReader.FromBytes(d).Pattern),
    ("Star.100", ImageFormat.Toyota100, static d => Toyota100Reader.FromBytes(d).Pattern),
    ("random1-wilcom-a.BRO", ImageFormat.BitsVoltsBro, static d => BitsVoltsBroReader.FromBytes(d).Pattern),
    ("scene-wilcom.BRO", ImageFormat.BitsVoltsBro, static d => BitsVoltsBroReader.FromBytes(d).Pattern),
    ("spiralbox-wilcom.EMD", ImageFormat.ElnaEmd, static d => ElnaEmdReader.FromBytes(d).Pattern),
    ("crafted-exy.exy", ImageFormat.EltacExy, static d => EltacExyReader.FromBytes(d).Pattern),
    ("crafted-fxy.fxy", ImageFormat.FortronFxy, static d => FortronFxyReader.FromBytes(d).Pattern),
    ("crafted-gt.gt", ImageFormat.ZskDsz, static d => ZskDszReader.FromBytes(d).Pattern),
    ("spiralbox-wilcom.INB", ImageFormat.InbroInb, static d => InbroInbReader.FromBytes(d).Pattern),
    ("crafted-mit.mit", ImageFormat.MitsubishiMit, static d => MitsubishiMitReader.FromBytes(d).Pattern),
    ("crafted-new.new", ImageFormat.AmecoNew, static d => AmecoNewReader.FromBytes(d).Pattern),
    ("crafted-stc.stc", ImageFormat.GunoldStc, static d => GunoldStcReader.FromBytes(d).Pattern),
    ("spiralbox-wilcom.STX", ImageFormat.DataStitchStx, static d => DataStitchStxReader.FromBytes(d).Pattern),
    ("random1-wilcom.TAP", ImageFormat.HappyTap, static d => HappyTapReader.FromBytes(d).Pattern),
    ("spiralbox-me.tap", ImageFormat.HappyTap, static d => HappyTapReader.FromBytes(d).Pattern),
    ("crafted-zhs.zhs", ImageFormat.ZengHsingZhs, static d => ZengHsingZhsReader.FromBytes(d).Pattern),
    ("crafted-jpx.jpx", ImageFormat.JanomeJpx, static d => JanomeJpxReader.FromBytes(d).Pattern),
    ("crafted-spx.spx", ImageFormat.SpxEmbroidery, static d => SpxEmbroideryReader.FromBytes(d).Pattern),
    ("SPIRALBOX-WILCOM.TBF", ImageFormat.TajimaTbf, static d => TajimaTbfReader.FromBytes(d).Pattern),
    ("spiralbox-me.TBF", ImageFormat.TajimaTbf, static d => TajimaTbfReader.FromBytes(d).Pattern),
    ("spiralbox-wilcom.DSZ", ImageFormat.ZskDsz, static d => ZskDszReader.FromBytes(d).Pattern),
    ("random1-me.dsz", ImageFormat.ZskDsz, static d => ZskDszReader.FromBytes(d).Pattern),
    ("spiralbox-wilcom.DSB", ImageFormat.ZskDsb, static d => ZskDsbReader.FromBytes(d).Pattern),
    ("random1-wilcom.DSB", ImageFormat.ZskDsb, static d => ZskDsbReader.FromBytes(d).Pattern),
    ("random1-me.dsb", ImageFormat.ZskDsb, static d => ZskDsbReader.FromBytes(d).Pattern),
    ("spiralbox-wilcom.Z01", ImageFormat.ZskZxy, static d => ZskZxyReader.FromBytes(d).Pattern),
    ("Star.Z01", ImageFormat.ZskZxy, static d => ZskZxyReader.FromBytes(d).Pattern),
  ];

  /// <summary>Fixtures this package reads differently from pyembroidery, on purpose and documented.</summary>
  private static readonly HashSet<string> _Deviating = ["random1-me.dsb", "spiralbox-wilcom.Z01", "Star.Z01"];

  private static IEnumerable<TestCaseData> _All()
    => _Fixtures.Select(static f => new TestCaseData(f.File).SetArgDisplayNames(f.File));

  private static IEnumerable<TestCaseData> _AsPyEmbroidery()
    => _Fixtures.Where(static f => !_Deviating.Contains(f.File)).Select(static f => new TestCaseData(f.File).SetArgDisplayNames(f.File));

  private static (string File, ImageFormat Format, Func<byte[], EmbroideryPattern> Read) _Fixture(string file)
    => _Fixtures.Single(f => f.File == file);

  private static EmbroideryPattern _Read(string file) => _Fixture(file).Read(File.ReadAllBytes(_Path(file)));

  internal static List<string> Lines(EmbroideryPattern pattern)
    => pattern.Stitches.Select(static s => string.Create(CultureInfo.InvariantCulture,
      $"{s.X},{s.Y},{_Names[s.Command]}{(s.Command == EmbroideryCommand.NeedleSet ? ":" + s.Needle.ToString(CultureInfo.InvariantCulture) : "")}")).ToList();

  internal static List<string> ThreadLines(EmbroideryPattern pattern)
    => pattern.Threads.Select(static t => string.Create(CultureInfo.InvariantCulture,
      $"THREAD #{t.Color & 0xFFFFFF:x6},{t.Description},{t.Catalog},{t.Chart}")).ToList();

  private static string[] _Expected(string name) => File.ReadAllLines(_Path(name));

  private static List<string> _ExpectedStitches(string name)
    => _Expected(name).Where(static l => !l.StartsWith("META ", StringComparison.Ordinal) && !l.StartsWith("THREAD ", StringComparison.Ordinal)).ToList();

  private static List<string> _ExpectedThreads(string name)
    => _Expected(name).Where(static l => l.StartsWith("THREAD ", StringComparison.Ordinal)).ToList();

  private static string? _ExpectedMeta(string name, string key)
    => _Expected(name).Where(l => l.StartsWith("META " + key + "=", StringComparison.Ordinal)).Select(l => l[(6 + key.Length)..]).FirstOrDefault();

  // ============================================================================================
  // The readers against pyembroidery's reading of the same bytes, captured
  // ============================================================================================

  [TestCaseSource(nameof(_AsPyEmbroidery))]
  [Category("Unit")]
  public void TheStitchListIsTheOnePyEmbroideryRead(string file)
    => Assert.That(Lines(_Read(file)), Is.EqualTo(_ExpectedStitches(file + ".stitches.txt")));

  [TestCaseSource(nameof(_AsPyEmbroidery))]
  [Category("Unit")]
  public void TheThreadsAreThePyEmbroideryRead(string file) {
    var expected = _ExpectedThreads(file + ".stitches.txt");
    if (file.EndsWith(".jpx", StringComparison.Ordinal)) {
      // pyembroidery gives JPX threads random colours; what the file holds is the chart index.
      var jpx = JanomeJpxReader.FromBytes(File.ReadAllBytes(_Path(file)));
      Assert.That(jpx.ColorIndices.Select(static i => string.Create(CultureInfo.InvariantCulture, $"JPX index {i}")),
        Is.EqualTo(expected.Select(static l => l.Split(',')[1])));
      return;
    }

    Assert.That(ThreadLines(_Read(file)), Is.EqualTo(expected));
  }

  [TestCase("SPIRALBOX-WILCOM.TBF")]
  [TestCase("spiralbox-me.TBF")]
  [TestCase("spiralbox-wilcom.DSZ")]
  [TestCase("spiralbox-wilcom.DSB")]
  [Category("Unit")]
  public void TheDesignNameIsThePyEmbroideryRead(string file)
    => Assert.That(_Read(file).Label, Is.EqualTo(_ExpectedMeta(file + ".stitches.txt", "name")));

  [TestCase("spiralbox-wilcom.Z01")]
  [TestCase("Star.Z01")]
  [Category("Unit")]
  public void ZxyRecordsAreReadAfterEveryHeaderBlock(string file)
    => Assert.That(Lines(_Read(file)), Is.EqualTo(_ExpectedStitches(file + ".blocks-skipped.stitches.txt")));

  [Test]
  [Category("Unit")]
  public void ZxyThreadBlocksNameTheColoursTheTbfOfTheSameDesignNames() {
    var zxy = _Read("spiralbox-wilcom.Z01");
    var tbf = _ExpectedThreads("SPIRALBOX-WILCOM.TBF.stitches.txt").Select(static l => l[7..14]);
    Assert.That(zxy.Threads.Select(static t => string.Create(CultureInfo.InvariantCulture, $"#{t.Color:x6}")), Is.EqualTo(tbf));
  }

  [Test]
  [Category("Unit")]
  public void ZxyWithThreadBlocksSpansWhatTheDsbOfTheSameDesignSpans() {
    var zxy = _Read("spiralbox-wilcom.Z01");
    var dsb = _Read("spiralbox-wilcom.DSB");
    Assert.That((zxy.MinX, zxy.MinY, zxy.MaxX, zxy.MaxY), Is.EqualTo((dsb.MinX, dsb.MinY, dsb.MaxX, dsb.MaxY)));
  }

  [Test]
  [Category("Unit")]
  public void DsbControlsWithoutSignBitsDrawTheDesignTheDszOfTheSameNameDraws() {
    var dsb = _Read("random1-me.dsb");
    var dsz = _Read("random1-me.dsz");
    var pyembroidery = _ExpectedStitches("random1-me.dsb.stitches.txt");

    Assert.Multiple(() => {
      Assert.That((dsb.MinX, dsb.MinY, dsb.MaxX, dsb.MaxY), Is.EqualTo((dsz.MinX, dsz.MinY, dsz.MaxX, dsz.MaxY)));
      Assert.That(dsb.Stitches.Count, Is.GreaterThan(10 * pyembroidery.Count),
        "pyembroidery stops at the first control without its sign bits");
      Assert.That(Lines(dsb).Take(pyembroidery.Count - 1), Is.EqualTo(pyembroidery.Take(pyembroidery.Count - 1)),
        "up to where pyembroidery stops, the readings agree");
    });
  }

  [Test]
  [Category("Unit")]
  public void ZskDsbReadsWilcomFilesExactlyAsPyEmbroidery()
    => Assert.That(Lines(_Read("random1-wilcom.DSB")), Is.EqualTo(_ExpectedStitches("random1-wilcom.DSB.stitches.txt")));

  // ============================================================================================
  // Detection and drawing
  // ============================================================================================

  [TestCaseSource(nameof(_All))]
  [Category("Unit")]
  public void TheFileIsDetectedAsItsFormat(string file)
    => Assert.That(FormatRegistry.DetectFromFile(new FileInfo(_Path(file))), Is.EqualTo(_Fixture(file).Format));

  [TestCaseSource(nameof(_All))]
  [Category("Unit")]
  public void TheRegistryDrawsTheFileOnItsStitchFrame(string file) {
    var pattern = _Read(file);
    var image = FormatRegistry.Read(new FileInfo(_Path(file)));

    Assert.That(image, Is.Not.Null);
    Assert.Multiple(() => {
      Assert.That((image!.Width, image.Height), Is.EqualTo((pattern.Width, pattern.Height)));
      Assert.That(image.PixelData.Any(static b => b != 0xFF), Is.True, "something is sewn");
    });
  }

  [Test]
  [Category("Unit")]
  public void DstFilesAreStillDetectedAsDst() {
    var dst = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Dst");
    foreach (var name in new[] { "outline_fill.dst", "plain.dst", "sequins.dst" })
      Assert.That(FormatRegistry.DetectFromFile(new FileInfo(Path.Combine(dst, name))), Is.EqualTo(ImageFormat.Dst), name);
  }

  [TestCase("spiralbox-wilcom.DSZ", ImageFormat.ZskDsz)]
  [TestCase("spiralbox-wilcom.DSB", ImageFormat.ZskDsb)]
  [TestCase("random1-me.dsb", ImageFormat.ZskDsb)]
  [Category("Unit")]
  public void ZskRecordsAreRecognisedBehindTheDstHeaderInTheWholeFile(string file, ImageFormat format)
    => Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(_Path(file))), Is.EqualTo(format));

  [Test]
  [Category("Unit")]
  public void AnOricTapeIsNotTakenForAHappyTap() {
    // An Oric tape opens with synchronisation bytes and a 0x24 marker, never DST records.
    var tape = new byte[] { 0x16, 0x16, 0x16, 0x24, 0x00, 0x00, 0x80, 0x00, 0xBF, 0x40, 0xA0, 0x00, 0x00, 0x41, 0x00 };
    Assert.That(HappyTapReader.LooksLikeRecords(tape), Is.False);
  }

  [TestCase("crafted-exy.exy")]
  [TestCase("Star.100")]
  [TestCase("SPIRALBOX-WILCOM.TBF")]
  [TestCase("spiralbox-wilcom.DSZ")]
  [Category("Unit")]
  public void TruncatedOrForeignDataIsRefused(string file) {
    var data = File.ReadAllBytes(_Path(file));
    Assert.Throws<InvalidDataException>(() => _Fixture(file).Read(data[..Math.Min(4, data.Length)]));
  }

  [Test]
  [Category("Unit")]
  public void TheMeVariantOfToyota100SewsNothingInPyEmbroiderysReadingAndIsRefused() {
    // Its control bytes (0x83, 0xA1, 0xC1, ...) are not the 0x61 pyembroidery knows, so it reads
    // every record as a jump; with nothing sewn there is nothing to draw.
    Assert.Multiple(() => {
      Assert.That(_ExpectedStitches("spiralbox-me.101.stitches.txt").Where(static l => l.EndsWith(",STITCH", StringComparison.Ordinal)), Is.Empty);
      Assert.Throws<InvalidDataException>(() => Toyota100Reader.FromBytes(File.ReadAllBytes(_Path("spiralbox-me.101"))));
    });
  }

  // ============================================================================================
  // Wilcom EMB previews
  // ============================================================================================

  [TestCase("random1-wilcom-e1.EMB")]
  [TestCase("random1-wilcom-e2006.EMB")]
  [Category("Unit")]
  public void WilcomEmbPreviewsAreTheStreamsOlefileExtracts(string file) {
    var emb = WilcomEmbReader.FromBytes(File.ReadAllBytes(_Path(file)));
    var expected = _Expected(file + ".previews.txt").Select(static l => l.Split(' ')).ToDictionary(static p => p[0], static p => (Length: int.Parse(p[1], CultureInfo.InvariantCulture), Sha: p[2]));

    Assert.Multiple(() => {
      Assert.That(emb.TrueViewJpeg, Has.Length.EqualTo(expected["TRUEVIEW_ICON"].Length));
      Assert.That(Convert.ToHexStringLower(SHA256.HashData(emb.TrueViewJpeg!)), Is.EqualTo(expected["TRUEVIEW_ICON"].Sha));
      Assert.That(emb.DesignIconBmp, Has.Length.EqualTo(expected["DESIGN_ICON"].Length));
      Assert.That(Convert.ToHexStringLower(SHA256.HashData(emb.DesignIconBmp!)), Is.EqualTo(expected["DESIGN_ICON"].Sha));
      Assert.That((emb.TrueView!.Width, emb.TrueView.Height), Is.EqualTo((256, 256)));
      Assert.That((emb.DesignIcon!.Width, emb.DesignIcon.Height), Is.EqualTo((100, 100)));
      Assert.That(emb.StreamNames, Does.Contain("/DesignDocument"));
    });
  }

  [Test]
  [Category("Unit")]
  public void WilcomEmbIsDetectedAndDrawnAsItsTrueViewPreview() {
    var path = _Path("random1-wilcom-e1.EMB");
    var image = FormatRegistry.Read(new FileInfo(path));
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromFile(new FileInfo(path)), Is.EqualTo(ImageFormat.WilcomEmb));
      Assert.That((image!.Width, image.Height), Is.EqualTo((256, 256)));
    });
  }

  // ============================================================================================
  // Writers
  // ============================================================================================

  [TestCase("SPIRALBOX-WILCOM.TBF")]
  [TestCase("spiralbox-me.TBF")]
  [Category("Unit")]
  public void TbfWrittenFromATbfReadsBackAsTheSameDesign(string file) {
    var read = TajimaTbfReader.FromBytes(File.ReadAllBytes(_Path(file)));
    var again = TajimaTbfReader.FromBytes(TajimaTbfWriter.ToBytes(read));

    Assert.Multiple(() => {
      Assert.That(Lines(again.Pattern), Is.EqualTo(Lines(read.Pattern)));
      Assert.That(ThreadLines(again.Pattern), Is.EqualTo(ThreadLines(read.Pattern)));
      Assert.That(again.Pattern.Label, Is.EqualTo(read.Pattern.Label));
    });
  }

  [TestCase("random1-wilcom.TAP")]
  [TestCase("spiralbox-me.tap")]
  [Category("Unit")]
  public void TapWrittenFromATapReadsBackAsTheSameDesign(string file) {
    var read = HappyTapReader.FromBytes(File.ReadAllBytes(_Path(file)));
    var again = HappyTapReader.FromBytes(HappyTapWriter.ToBytes(read));
    Assert.That(Lines(again.Pattern), Is.EqualTo(Lines(read.Pattern)));
  }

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

  private static IEnumerable<TestCaseData> _Pictures() {
    yield return new TestCaseData(_Blocks(1, 1, 1)).SetArgDisplayNames("1x1");
    yield return new TestCaseData(_Blocks(7, 3, 4)).SetArgDisplayNames("7x3, four colours");
    yield return new TestCaseData(_Blocks(200, 30, 12)).SetArgDisplayNames("200x30, twelve colours");
  }

  [TestCaseSource(nameof(_Pictures))]
  [Category("Unit")]
  public void TbfDrawsThePictureItWasWrittenFromAsDstDoes(RawImage picture) {
    var tbf = TajimaTbfReader.FromBytes(TajimaTbfFile.ToBytes(TajimaTbfFile.FromRawImage(picture)));
    var dst = FileFormat.Dst.DstFile.ToRawImage(FileFormat.Dst.DstFile.FromRawImage(picture));
    var drawn = TajimaTbfFile.ToRawImage(tbf);

    Assert.Multiple(() => {
      Assert.That((drawn.Width, drawn.Height), Is.EqualTo((dst.Width, dst.Height)));
      Assert.That(drawn.PixelData, Is.EqualTo(dst.PixelData));
    });
  }

  [TestCaseSource(nameof(_Pictures))]
  [Category("Unit")]
  public void TapSewsThePathDstSewsForThePicture(RawImage picture) {
    var tap = HappyTapReader.FromBytes(HappyTapFile.ToBytes(HappyTapFile.FromRawImage(picture)));
    var dst = FileFormat.Dst.DstReader.FromBytes(FileFormat.Dst.DstWriter.ToBytes(FileFormat.Dst.DstFile.FromRawImage(picture)));
    Assert.That(tap.Pattern.Stitches.Select(static s => (s.X, s.Y, (int)s.Command)),
      Is.EqualTo(dst.Stitches.Select(static s => (s.X, s.Y, (int)s.Command))));
  }

  // ============================================================================================
  // pyembroidery, live
  // ============================================================================================

  private const string _DumpScript = """
    import importlib, io, os, sys
    import pyembroidery as p
    readers = {".10o": "A10oReader", ".100": "A100Reader", ".101": "A100Reader", ".bro": "BroReader",
               ".dsb": "DsbReader", ".dsz": "DszReader", ".emd": "EmdReader", ".exy": "ExyReader", ".e00": "ExyReader",
               ".e01": "ExyReader", ".e02": "ExyReader", ".fxy": "FxyReader", ".f00": "FxyReader", ".f01": "FxyReader",
               ".f02": "FxyReader", ".gt": "GtReader", ".inb": "InbReader", ".jpx": "JpxReader", ".mit": "MitReader",
               ".new": "NewReader", ".spx": "SpxReader", ".stc": "StcReader", ".stx": "StxReader", ".tap": "TapReader",
               ".tbf": "TbfReader", ".zhs": "ZhsReader", ".zxy": "ZxyReader", ".z00": "ZxyReader", ".z01": "ZxyReader",
               ".z02": "ZxyReader"}
    names = {p.STITCH: "STITCH", p.JUMP: "JUMP", p.TRIM: "TRIM", p.STOP: "STOP", p.END: "END",
             p.COLOR_CHANGE: "COLOR_CHANGE", p.SEQUIN_MODE: "SEQUIN_MODE", p.SEQUIN_EJECT: "SEQUIN_EJECT",
             p.NEEDLE_SET: "NEEDLE_SET"}
    path = sys.argv[1]
    reader = importlib.import_module("pyembroidery." + readers[os.path.splitext(path)[1].lower()])
    pattern = p.EmbPattern()
    with open(path, "rb") as f:
        reader.read(f, pattern, None)
    for x, y, command in pattern.stitches:
        name = names[command & p.COMMAND_MASK]
        if command & p.COMMAND_MASK == p.NEEDLE_SET:
            name += ":%d" % (((command & p.NEEDLE_MASK) >> 16) - 1)
        print("%d,%d,%s" % (int(round(x)), int(round(y)), name))
    """;

  /// <summary>pyembroidery's stitch list for a file, or the test skipped where it is not installed.</summary>
  private static List<string> _PyEmbroideryRead(string path) {
    var configured = Environment.GetEnvironmentVariable("PYTHON");
    var python = !string.IsNullOrWhiteSpace(configured) && File.Exists(configured) ? configured
      : OperatingSystem.IsWindows() ? "python" : "python3";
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

  [TestCaseSource(nameof(_AsPyEmbroidery))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsTheFixturesAsTheReaderDoes(string file)
    => Assert.That(Lines(_Read(file)), Is.EqualTo(_PyEmbroideryRead(_Path(file))));

  [TestCaseSource(nameof(_Pictures))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsWhatTheTbfWriterWroteAsTheReaderDoes(RawImage picture)
    => _WrittenAndReadBack(".tbf", TajimaTbfFile.ToBytes(TajimaTbfFile.FromRawImage(picture)), static d => TajimaTbfReader.FromBytes(d).Pattern);

  [TestCaseSource(nameof(_Pictures))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsWhatTheTapWriterWroteAsTheReaderDoes(RawImage picture)
    => _WrittenAndReadBack(".tap", HappyTapFile.ToBytes(HappyTapFile.FromRawImage(picture)), static d => HappyTapReader.FromBytes(d).Pattern);

  private static void _WrittenAndReadBack(string extension, byte[] written, Func<byte[], EmbroideryPattern> read) {
    var directory = Directory.CreateTempSubdirectory("embroidery");
    try {
      var path = Path.Combine(directory.FullName, "written" + extension);
      File.WriteAllBytes(path, written);
      Assert.That(Lines(read(written)), Is.EqualTo(_PyEmbroideryRead(path)));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>
  /// Reads every file with one of these formats' extensions under the directory
  /// <c>EMBROIDERY_CORPUS</c> names (such as the Embroidermodder website samples, which may not be
  /// committed) and holds each to pyembroidery's reading of it.
  /// </summary>
  /// <remarks>
  /// ZXY files with thread blocks and DSB files with sign-less controls are read differently on
  /// purpose (see <see cref="ZskZxyReader"/> and <see cref="StitchRecords.ReadB"/>) and are only
  /// required to read.
  /// </remarks>
  [Test]
  [Explicit("Needs EMBROIDERY_CORPUS pointing at a directory of embroidery files.")]
  [Category("Integration")]
  public void TheSampleCorpus() {
    var directory = Environment.GetEnvironmentVariable("EMBROIDERY_CORPUS");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Ignore("EMBROIDERY_CORPUS is not set to an existing directory.");

    var readers = new Dictionary<string, Func<byte[], EmbroideryPattern>>(StringComparer.OrdinalIgnoreCase) {
      [".10o"] = static d => Toyota10oReader.FromBytes(d).Pattern,
      [".100"] = static d => Toyota100Reader.FromBytes(d).Pattern,
      [".101"] = static d => Toyota100Reader.FromBytes(d).Pattern,
      [".bro"] = static d => BitsVoltsBroReader.FromBytes(d).Pattern,
      [".emd"] = static d => ElnaEmdReader.FromBytes(d).Pattern,
      [".exy"] = static d => EltacExyReader.FromBytes(d).Pattern,
      [".fxy"] = static d => FortronFxyReader.FromBytes(d).Pattern,
      [".gt"] = static d => ZskDszReader.FromBytes(d).Pattern,
      [".inb"] = static d => InbroInbReader.FromBytes(d).Pattern,
      [".mit"] = static d => MitsubishiMitReader.FromBytes(d).Pattern,
      [".new"] = static d => AmecoNewReader.FromBytes(d).Pattern,
      [".stc"] = static d => GunoldStcReader.FromBytes(d).Pattern,
      [".stx"] = static d => DataStitchStxReader.FromBytes(d).Pattern,
      [".tap"] = static d => HappyTapReader.FromBytes(d).Pattern,
      [".zhs"] = static d => ZengHsingZhsReader.FromBytes(d).Pattern,
      [".jpx"] = static d => JanomeJpxReader.FromBytes(d).Pattern,
      [".spx"] = static d => SpxEmbroideryReader.FromBytes(d).Pattern,
      [".tbf"] = static d => TajimaTbfReader.FromBytes(d).Pattern,
      [".dsz"] = static d => ZskDszReader.FromBytes(d).Pattern,
      [".dsb"] = static d => ZskDsbReader.FromBytes(d).Pattern,
      [".zxy"] = static d => ZskZxyReader.FromBytes(d).Pattern,
      [".z01"] = static d => ZskZxyReader.FromBytes(d).Pattern,
    };

    var failures = new List<string>();
    var compared = 0;
    foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)) {
      if (!readers.TryGetValue(Path.GetExtension(path), out var read))
        continue;

      var data = File.ReadAllBytes(path);
      var extension = Path.GetExtension(path).ToLowerInvariant();
      try {
        var lines = Lines(read(data));
        var withThreadBlocks = extension is ".zxy" or ".z01"
                               && data.Length > 3 + (data[1] << 8 | data[2]) && data[3 + (data[1] << 8 | data[2])] == 0xF0;
        if (withThreadBlocks)
          continue;

        ++compared;
        var expected = _PyEmbroideryRead(path);
        if (lines.SequenceEqual(expected))
          continue;

        // DSB: pyembroidery stops at the first control without its sign bits; up to there both agree.
        if (extension == ".dsb" && lines.Count > expected.Count && lines.Take(expected.Count - 1).SequenceEqual(expected.Take(expected.Count - 1)))
          continue;

        failures.Add($"{path}: {lines.Count} entries against pyembroidery's {expected.Count}");
      } catch (Exception exception) when (exception is InvalidDataException or ArgumentException) {
        // A file pyembroidery reads without a single stitch (the "-me" Toyota 100 variant) is
        // refused here, there being nothing to draw.
        if (!_PyEmbroideryRead(path).Any(static l => l.EndsWith(",STITCH", StringComparison.Ordinal)))
          continue;

        failures.Add($"{path}: {exception.Message}");
      }
    }

    TestContext.Out.WriteLine($"{compared} files compared with pyembroidery");
    Assert.That(failures, Is.Empty);
  }
}
