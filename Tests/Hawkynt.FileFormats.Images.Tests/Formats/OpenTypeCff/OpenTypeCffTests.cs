using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Bmp;
using FileFormat.Core;
using FileFormat.Core.Vector;
using FileFormat.Jpeg;
using FileFormat.Pdf.Fonts;
using FileFormat.Png;
using FileFormat.TrueType;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.OpenTypeCff.Tests;

/// <summary>
/// Every fixture was built with fontTools and every expectation beside it was captured from fontTools
/// — see Fixtures\OpenTypeCff\PROVENANCE.txt. The outlines are held to fontTools' DecomposingRecordingPen
/// point for point; the sheet is held pixel for pixel to fontTools' outlines laid out and filled the way
/// this package fills them, which isolates the reading; and it is held within a stated band to a
/// rendering fontTools' outlines get from a rasteriser of their own, which is the independent drawing.
/// </summary>
[TestFixture]
public sealed class OpenTypeCffTests {

  private static readonly string[] _Fixtures = ["bright-subset", "hints-flex-seac", "cid-keyed", "cff2-variable"];

  private static string _Path(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "OpenTypeCff", name);

  private static byte[] _Fixture(string stem) => File.ReadAllBytes(_Path(stem + ".otf"));

  // ---------------------------------------------------------------- the fontTools captures

  private sealed record Captured(int Gid, double Advance, List<(char Op, double[] Values)> Operations);

  private static List<Captured> _Captured(string stem) => _CapturedFile(_Path(stem + ".outlines.txt"));

  private static List<Captured> _CapturedFile(string path) {
    var result = new List<Captured>();
    foreach (var line in File.ReadAllLines(path)) {
      if (line.StartsWith('#'))
        continue;

      var bar = line.IndexOf('|');
      var head = line[..bar].Split(' ', StringSplitOptions.RemoveEmptyEntries);
      var operations = new List<(char, double[])>();
      char op = '\0';
      var values = new List<double>();
      foreach (var token in line[(bar + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries)) {
        if (token.Length == 1 && char.IsLetter(token[0])) {
          if (op != '\0')
            operations.Add((op, values.ToArray()));
          op = token[0];
          values.Clear();
        } else
          values.Add(double.Parse(token, CultureInfo.InvariantCulture));
      }

      if (op != '\0')
        operations.Add((op, values.ToArray()));

      result.Add(new(int.Parse(head[0], CultureInfo.InvariantCulture), double.Parse(head[1], CultureInfo.InvariantCulture), operations));
    }

    return result;
  }

  /// <summary>The glyph as pen operations, in the vocabulary the capture is in.</summary>
  private static List<(char Op, double[] Values)> _Operations(OpenTypeCffGlyph glyph) {
    var operations = new List<(char, double[])>();
    foreach (var contour in glyph.Contours) {
      operations.Add(('M', [contour[0].X, contour[0].Y]));
      for (var i = 1; i < contour.Count;)
        if (contour[i].OnCurve) {
          operations.Add(('L', [contour[i].X, contour[i].Y]));
          ++i;
        } else {
          operations.Add(('C', [contour[i].X, contour[i].Y, contour[i + 1].X, contour[i + 1].Y, contour[i + 2].X, contour[i + 2].Y]));
          i += 3;
        }
      operations.Add(('Z', []));
    }

    return operations;
  }

  private static void _AssertMatchesCapture(OpenTypeCffFile font, List<Captured> captured, string what) {
    Assert.That(font.GlyphCount, Is.EqualTo(captured.Count), $"{what}: glyph count");
    for (var gid = 0; gid < captured.Count; ++gid) {
      var expected = captured[gid].Operations;
      var actual = _Operations(font.Glyphs[gid]);
      Assert.That(font.Glyphs[gid].AdvanceWidth, Is.EqualTo(captured[gid].Advance), $"{what}: glyph {gid} advance");
      Assert.That(actual.Select(static o => o.Op), Is.EqualTo(expected.Select(static o => o.Op)), $"{what}: glyph {gid} operations");
      for (var i = 0; i < expected.Count; ++i)
        Assert.That(actual[i].Values, Is.EqualTo(expected[i].Values).Within(1e-9), $"{what}: glyph {gid} operation {i}");
    }
  }

  /// <summary>fontTools' outlines, placed and filled the way this package fills a sheet.</summary>
  private static RawImage _SheetOfCapture(List<Captured> captured, int unitsPerEm)
    => TrueTypeRenderer.RenderSheet(captured.Count, unitsPerEm, (index, path, originX, originY, scale) => {
      (double, double) Place(double x, double y) => (originX + x * scale, originY - y * scale);
      foreach (var (op, v) in captured[index].Operations)
        switch (op) {
          case 'M': {
            var (x, y) = Place(v[0], v[1]);
            path.MoveTo(x, y);
            break;
          }
          case 'L': {
            var (x, y) = Place(v[0], v[1]);
            path.LineTo(x, y);
            break;
          }
          case 'C': {
            var (x1, y1) = Place(v[0], v[1]);
            var (x2, y2) = Place(v[2], v[3]);
            var (x3, y3) = Place(v[4], v[5]);
            path.CurveTo(x1, y1, x2, y2, x3, y3);
            break;
          }
          case 'Z':
            path.Close();
            break;
        }
    });

  // ---------------------------------------------------------------- reading, against the captures

  [TestCaseSource(nameof(_Fixtures))]
  [Category("Unit")]
  public void FromBytes_OutlinesMatchFontToolsPointForPoint(string stem)
    => _AssertMatchesCapture(OpenTypeCffReader.FromBytes(_Fixture(stem)), _Captured(stem), stem);

  [TestCaseSource(nameof(_Fixtures))]
  [Category("Unit")]
  public void ToRawImage_IsPixelExactWithFontToolsOutlinesOnTheSameSheet(string stem) {
    var font = OpenTypeCffReader.FromBytes(_Fixture(stem));
    var ours = OpenTypeCffFile.ToRawImage(font);
    var oracle = _SheetOfCapture(_Captured(stem), font.UnitsPerEm);

    Assert.That(ours.Width, Is.EqualTo(oracle.Width));
    Assert.That(ours.Height, Is.EqualTo(oracle.Height));
    Assert.That(ours.PixelData, Is.EqualTo(oracle.PixelData));
  }

  /// <summary>
  /// The independent rasterisation: fontTools' outlines filled by fonttools_sheet.py's own scanline
  /// filler. Two antialiasing rasterisers differ along every edge by a few levels, so they are held to
  /// a band — a mean of two levels a channel, which a glyph drawn in the wrong place or not at all
  /// exceeds many times over — and to the same pixels being fully inked.
  /// </summary>
  [TestCaseSource(nameof(_Fixtures))]
  [Category("Unit")]
  public void ToRawImage_AgreesWithTheIndependentFontToolsRendering(string stem) {
    var ours = OpenTypeCffFile.ToRawImage(OpenTypeCffReader.FromBytes(_Fixture(stem))).ToRgb24();
    var png = FormatRegistry.GetEntry(ImageFormat.Png)!.LoadRawImageFromBytes(File.ReadAllBytes(_Path(stem + ".sheet.png")))!;
    var theirs = png.ToRgb24();

    Assert.That(theirs.Length, Is.EqualTo(ours.Length));
    var total = 0L;
    var solidDisagreements = 0;
    for (var i = 0; i < ours.Length; ++i) {
      total += Math.Abs(ours[i] - theirs[i]);
      if ((ours[i] == 0 && theirs[i] > 128) || (theirs[i] == 0 && ours[i] > 128))
        ++solidDisagreements;
    }

    Assert.That((double)total / ours.Length, Is.LessThan(2.0), "mean difference per channel");
    Assert.That(solidDisagreements, Is.EqualTo(0), "pixels one renderer inks fully and the other leaves mostly paper");
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_ARealFontOfTwoHundredGlyphsDrawsThirteenRowsOfSixteen() {
    var font = OpenTypeCffReader.FromBytes(_Fixture("bright-subset"));
    var sheet = OpenTypeCffFile.ToRawImage(font);

    Assert.Multiple(() => {
      Assert.That(font.GlyphCount, Is.EqualTo(200));
      Assert.That(font.Outlines, Is.EqualTo(OpenTypeCffOutlines.Cff));
      Assert.That(font.FontName, Is.EqualTo("FixtureBrightSubset-BoldOblique"));
      Assert.That(font.FamilyName, Is.EqualTo("Fixture Bright Subset"));
      Assert.That(font.Glyphs[0].Name, Is.EqualTo(".notdef"));
      Assert.That(font.CharacterMap, Is.Not.Null.And.Not.Empty);
      Assert.That(sheet.Width, Is.EqualTo(16 * TrueTypeFile.SheetCell));
      Assert.That(sheet.Height, Is.EqualTo(13 * TrueTypeFile.SheetCell));
    });
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_CidKeyed_EveryFontDictsOwnSubroutinesAreResolved() {
    var data = _Fixture("cid-keyed");
    var font = OpenTypeCffReader.FromBytes(data);
    var program = CffFontProgram.Parse(_Table(data, "CFF "), strict: true);

    Assert.Multiple(() => {
      Assert.That(font.IsCidKeyed, Is.True);
      Assert.That(program.FontDictCount, Is.EqualTo(2));
      Assert.That(program.LocalSubroutineCount(0), Is.EqualTo(1));
      Assert.That(program.LocalSubroutineCount(1), Is.EqualTo(2));
      Assert.That(Enumerable.Range(0, 12).Select(program.FontDictOf), Is.EqualTo(Enumerable.Repeat(0, 6).Concat(Enumerable.Repeat(1, 6))));

      // Glyphs of the first font DICT draw its rectangle subroutine, those of the second its house.
      Assert.That(font.Glyphs[0].Contours[0], Has.Count.EqualTo(4));
      Assert.That(font.Glyphs[6].Contours[0], Has.Count.EqualTo(5));
    });
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_HintMasksCounterMasksFlexAndSeac() {
    var font = OpenTypeCffReader.FromBytes(_Fixture("hints-flex-seac"));

    Assert.Multiple(() => {
      // A, drawn through two hintmasks and a cntrmask, is still its one contour of six points.
      Assert.That(font.Glyphs[1].Contours.Single(), Has.Count.EqualTo(6));
      // Aacute is A and the acute, the accent moved by the seac's offset.
      Assert.That(font.Glyphs[3].Contours, Has.Count.EqualTo(2));
      Assert.That(font.Glyphs[3].Contours[1][0], Is.EqualTo(new OpenTypeCffPoint(200, 700, true)));
      // B and C are the four flex operators: each a pair of curves.
      Assert.That(font.Glyphs[4].Contours.Single().Count(static p => !p.OnCurve), Is.EqualTo(8));
      Assert.That(font.Glyphs[5].Contours.Single().Count(static p => !p.OnCurve), Is.EqualTo(8));
    });
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_Cff2_DrawsTheDefaultInstance() {
    var data = _Fixture("cff2-variable");
    var font = OpenTypeCffReader.FromBytes(data);

    Assert.Multiple(() => {
      Assert.That(font.Outlines, Is.EqualTo(OpenTypeCffOutlines.Cff2));
      Assert.That(_Table(data, "CFF2")[0], Is.EqualTo(2));
      Assert.That(OpenTypeCffFile.ReadImageInfo(data)!.Value.Compression, Is.EqualTo("CFF2"));
    });

    // The default master is the subset's own outlines, which the variable font was built from unscaled.
    var subset = OpenTypeCffReader.FromBytes(_Fixture("bright-subset"));
    for (var gid = 0; gid < font.GlyphCount; ++gid) {
      var expected = _Operations(subset.Glyphs[gid]);
      var actual = _Operations(font.Glyphs[gid]);
      Assert.That(actual.Count, Is.EqualTo(expected.Count), $"glyph {gid}");
      for (var i = 0; i < expected.Count; ++i)
        Assert.That(actual[i].Values, Is.EqualTo(expected[i].Values).Within(1e-9), $"glyph {gid} operation {i}");
    }
  }

  // ---------------------------------------------------------------- refusals

  [Test]
  [Category("Unit")]
  public void FromBytes_ATruncatedIndexIsRefusedByName() {
    var data = _Fixture("hints-flex-seac");
    var cff = _Table(data, "CFF ");

    // Where the Top DICT puts the CharStrings INDEX, found the way any reader finds it.
    var names = CffIndex.Read(cff, cff[2]);
    var top = CffIndex.Read(cff, names.End);
    var charStrings = (int)CffFontProgram.ParseDict(top.Get(cff, 0))[17][0];

    // The table stated as ending ten bytes into the CharStrings INDEX, inside its offset array.
    var cut = data.ToArray();
    BinaryPrimitives.WriteUInt32BigEndian(cut.AsSpan(_RecordOf(data, "CFF ") + 12), (uint)(charStrings + 10));

    var refused = Assert.Throws<InvalidDataException>(() => OpenTypeCffReader.FromBytes(cut))!;
    Assert.That(refused.Message, Does.Contain("CharStrings INDEX").And.Contain("truncated"));

    // Cut instead after the offsets, inside the charstrings themselves.
    Assert.That(() => CffFontProgram.Parse(cff[..(charStrings + 30)], strict: true),
      Throws.InstanceOf<InvalidDataException>().With.Message.Contain("CharStrings INDEX"));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_AnIndexWhoseOffsetsRunBackwardsIsRefused() {
    var data = _Fixture("hints-flex-seac");
    var (offset, _) = _Directory(data)["CFF "];
    var cff = data.AsSpan(offset).ToArray();

    // The Name INDEX follows the four-byte header: count, offSize, then its two offsets.
    var at = offset + 4 + 2 + 1;
    var spoiled = data.ToArray();
    spoiled[at + cff[6] * 2 - 1] = 0;
    Assert.Throws<InvalidDataException>(() => OpenTypeCffReader.FromBytes(spoiled));
  }

  [TestCase(11)]
  [TestCase(40)]
  [TestCase(200)]
  [TestCase(600)]
  [TestCase(900)]
  [Category("Unit")]
  public void FromBytes_ATruncatedFileIsRefused(int keep) {
    var data = _Fixture("hints-flex-seac");
    Assert.Throws<InvalidDataException>(() => OpenTypeCffReader.FromBytes(data[..keep]));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_AGlyphCountMaxpAndTheCharStringsDisagreeOnIsRefused() {
    var data = _Fixture("cid-keyed");
    var (maxp, _) = _Directory(data)["maxp"];
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(maxp + 4), 13);

    Assert.That(() => OpenTypeCffReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>().With.Message.Contain("maxp"));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_ACharStringCallingASubroutineThatIsNotThereIsRefused() {
    var data = _Fixture("cid-keyed");
    var (offset, length) = _Directory(data)["CFF "];

    // Every glyph calls subroutine -107; make it -106, which the first font DICT has not got.
    var cff = data.AsSpan(offset, length);
    var at = cff.IndexOf(new byte[] { 32, 10, 14 });
    Assert.That(at, Is.GreaterThan(0));
    data[offset + at] = 33;

    Assert.That(() => OpenTypeCffReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>().With.Message.Contain("subroutine"));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_AFontWithGlyfOutlinesIsSentToTheTrueTypeReader() {
    var trueType = TrueTypeWriter.ToBytes(TrueTypeWriter.FromRawImage(_Picture(4, 4)));
    Assert.That(() => OpenTypeCffReader.FromBytes(trueType), Throws.InstanceOf<InvalidDataException>().With.Message.Contain("TrueTypeReader"));
    Assert.That(() => TrueTypeReader.FromBytes(_Fixture("cid-keyed")), Throws.InstanceOf<InvalidDataException>().With.Message.Contain("OpenTypeCffReader"));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_Null_Throws() => Assert.Throws<ArgumentNullException>(() => OpenTypeCffReader.FromBytes(null!));

  [Test]
  [Category("Unit")]
  public void FromFile_Missing_Throws()
    => Assert.Throws<FileNotFoundException>(() => OpenTypeCffReader.FromFile(new FileInfo("no-such-font.otf")));

  private static RawImage _Picture(int width = 64, int height = 48) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 3;
      var ink = (x / 3 + y / 2) % 3 == 0 ? (byte)0 : (byte)255;
      pixels[at] = pixels[at + 1] = pixels[at + 2] = ink;
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  private static IEnumerable<TestCaseData> _Foreign() {
    yield return new TestCaseData(JpegWriter.ToBytes(JpegFile.FromRawImage(_Picture()))).SetArgDisplayNames("jpeg");
    yield return new TestCaseData(PngWriter.ToBytes(PngFile.FromRawImage(_Picture()))).SetArgDisplayNames("png");
    yield return new TestCaseData(BmpWriter.ToBytes(BmpFile.FromRawImage(_Picture()))).SetArgDisplayNames("bmp");
  }

  [TestCaseSource(nameof(_Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => OpenTypeCffReader.FromBytes(foreign));
      Assert.That(FormatRegistry.DetectFromBytes(foreign), Is.Not.EqualTo(ImageFormat.OpenTypeCff));
      Assert.That(OpenTypeCffFile.ReadImageInfo(foreign), Is.Null);
    });
  }

  // ---------------------------------------------------------------- detection and info

  [Test]
  [Category("Unit")]
  public void Detection_ClaimsTheExtensionAndRecognisesTheBytes() {
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromExtension(".otf"), Is.EqualTo(ImageFormat.OpenTypeCff));
      foreach (var stem in _Fixtures)
        Assert.That(FormatRegistry.DetectFromBytes(_Fixture(stem)), Is.EqualTo(ImageFormat.OpenTypeCff), stem);
    });
  }

  [TestCaseSource(nameof(_Fixtures))]
  [Category("Unit")]
  public void ReadImageInfo_AgreesWithTheFullDecode(string stem) {
    var data = _Fixture(stem);
    var info = OpenTypeCffFile.ReadImageInfo(data)!.Value;
    var image = OpenTypeCffFile.ToRawImage(OpenTypeCffReader.FromBytes(data));

    Assert.Multiple(() => {
      Assert.That(info.Width, Is.EqualTo(image.Width));
      Assert.That(info.Height, Is.EqualTo(image.Height));
      Assert.That(info.BitsPerPixel, Is.EqualTo(RawImage.BitsPerPixel(image.Format)));
      Assert.That(info.FrameCount, Is.EqualTo(1));
    });
  }

  // ---------------------------------------------------------------- writing

  [TestCaseSource(nameof(_Fixtures))]
  [Category("Unit")]
  public void ToBytes_RoundTripsAFontsOutlinesAdvancesNamesAndCharacterMap(string stem) {
    var source = OpenTypeCffReader.FromBytes(_Fixture(stem));
    var restored = OpenTypeCffReader.FromBytes(OpenTypeCffWriter.ToBytes(source));

    Assert.Multiple(() => {
      Assert.That(restored.UnitsPerEm, Is.EqualTo(source.UnitsPerEm));
      Assert.That(restored.GlyphCount, Is.EqualTo(source.GlyphCount));
      Assert.That(restored.Outlines, Is.EqualTo(OpenTypeCffOutlines.Cff));
      Assert.That(restored.FamilyName, Is.EqualTo(source.FamilyName ?? "PNGCrushCS OpenType"));
      Assert.That(restored.FontName, Is.EqualTo(source.FontName ?? "PNGCrushCS-OpenType-Regular"));
      Assert.That(restored.CharacterMap, Is.EqualTo(source.CharacterMap ?? new Dictionary<int, int>()));
      for (var gid = 0; gid < source.GlyphCount; ++gid) {
        Assert.That(restored.Glyphs[gid].AdvanceWidth, Is.EqualTo(source.Glyphs[gid].AdvanceWidth), $"glyph {gid} advance");
        Assert.That(restored.Glyphs[gid].Contours.SelectMany(static c => c), Is.EqualTo(source.Glyphs[gid].Contours.SelectMany(static c => c)), $"glyph {gid} points");
        if (source.Glyphs[gid].Name != null)
          Assert.That(restored.Glyphs[gid].Name, Is.EqualTo(source.Glyphs[gid].Name), $"glyph {gid} name");
      }
      Assert.That(OpenTypeCffFile.ToRawImage(restored).PixelData, Is.EqualTo(OpenTypeCffFile.ToRawImage(source).PixelData));
    });
  }

  [TestCase(1, 1)]
  [TestCase(3, 5)]
  [TestCase(17, 9)]
  [TestCase(64, 48)]
  [Category("Unit")]
  public void FromRawImage_ToBytes_FromSpan_ToRawImage_IsLossless(int width, int height) {
    var picture = _Picture(width, height);
    var model = OpenTypeCffFile.FromRawImage(picture);
    var restored = OpenTypeCffReader.FromBytes(OpenTypeCffWriter.ToBytes(model));

    Assert.Multiple(() => {
      Assert.That(restored.Glyphs[0].Contours.SelectMany(static c => c), Is.EqualTo(model.Glyphs[0].Contours.SelectMany(static c => c)));
      Assert.That(OpenTypeCffFile.ToRawImage(restored).PixelData, Is.EqualTo(OpenTypeCffFile.ToRawImage(model).PixelData));

      // The same trace through the TrueType writer draws the same sheet: one layout for both.
      Assert.That(OpenTypeCffFile.ToRawImage(model).PixelData, Is.EqualTo(TrueTypeFile.ToRawImage(TrueTypeWriter.FromRawImage(picture)).PixelData));
    });
  }

  [Test]
  [Category("Unit")]
  public void ToBytes_FractionalCoordinatesSurviveAsFixedPoint() {
    var model = new OpenTypeCffFile {
      UnitsPerEm = 1000,
      GlyphCount = 1,
      Glyphs = [new OpenTypeCffGlyph([new OpenTypeCffPoint[] {
        new(10.5, 0.25, true), new(300.125, 0, false), new(400, 100.75, false), new(400, 700, true), new(-20.5, 700, true),
      }], 512, ".notdef")],
    };

    var restored = OpenTypeCffReader.FromBytes(OpenTypeCffWriter.ToBytes(model));
    Assert.That(restored.Glyphs[0].Contours[0], Is.EqualTo(model.Glyphs[0].Contours[0]));
    Assert.That(restored.Glyphs[0].AdvanceWidth, Is.EqualTo(512));
  }

  [Test]
  [Category("Unit")]
  public void ToBytes_WritesTheRequiredTablesAndValidChecksums() {
    var bytes = OpenTypeCffWriter.ToBytes(OpenTypeCffReader.FromBytes(_Fixture("hints-flex-seac")));
    var directory = _Directory(bytes);

    Assert.That(BinaryPrimitives.ReadUInt32BigEndian(bytes), Is.EqualTo(OpenTypeCffFile.OttoTag));
    Assert.That(directory.Keys, Is.SupersetOf(new[] { "CFF ", "OS/2", "cmap", "head", "hhea", "hmtx", "maxp", "name", "post" }));
    Assert.That(directory.Keys, Has.None.EqualTo("glyf"));
    Assert.That(TrueTypeWriter.Checksum(bytes), Is.EqualTo(0xB1B0AFBAu));
  }

  [Test]
  [Category("Unit")]
  public void FromRawImage_Oversized_IsRefused()
    => Assert.Throws<ArgumentOutOfRangeException>(() => OpenTypeCffFile.FromRawImage(new RawImage { Width = 16385, Height = 1, Format = PixelFormat.Gray8, PixelData = new byte[16385] }));

  // ---------------------------------------------------------------- live fontTools

  private static string? _Python() {
    foreach (var name in new[] { "python3", "python" })
      try {
        using var probe = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(name, "-I -c \"import fontTools.ttLib, numpy\"") {
          RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false,
        });
        if (probe == null)
          continue;
        probe.WaitForExit();
        if (probe.ExitCode == 0)
          return name;
      } catch (System.ComponentModel.Win32Exception) {
        // Not here.
      }

    return null;
  }

  private static List<Captured>? _AskFontTools(string python, string font, string scratch, bool mayRefuse = false) {
    var output = Path.Combine(scratch, Path.GetFileNameWithoutExtension(font) + ".outlines.txt");
    using var process = ExternalTool.StartOrIgnore(python, $"-I \"{_Path("fonttools_sheet.py")}\" outlines \"{font}\" \"{output}\"");
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    if (mayRefuse && process.ExitCode != 0)
      return null;

    Assert.That(process.ExitCode, Is.EqualTo(0), error);
    return _CapturedFile(output);
  }

  [Test]
  [Category("Conformance")]
  public void Live_FontToolsReadsWhatTheWriterWrote() {
    var python = _Python();
    if (python == null)
      Assert.Ignore("no Python with fontTools on this machine to ask");

    var scratch = Directory.CreateTempSubdirectory("otfwrite").FullName;
    try {
      foreach (var stem in _Fixtures) {
        var source = OpenTypeCffReader.FromBytes(_Fixture(stem));
        var written = Path.Combine(scratch, stem + ".otf");
        File.WriteAllBytes(written, OpenTypeCffWriter.ToBytes(source));
        _AssertMatchesCapture(source, _AskFontTools(python!, written, scratch)!, "written " + stem);
      }
    } finally {
      Directory.Delete(scratch, true);
    }
  }

  /// <summary>
  /// Every font in the folder <c>OTF_SAMPLES</c> names — the dexvert corpus, say — read and held to
  /// fontTools point for point. The corpus is not carried here (its fonts' licences vary); the run over
  /// it is recorded in PROVENANCE.txt.
  /// </summary>
  [Test]
  [Category("Conformance")]
  public void Live_EverySampleInTheCorpusMatchesFontTools() {
    var folder = Environment.GetEnvironmentVariable("OTF_SAMPLES");
    if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
      Assert.Ignore("OTF_SAMPLES names no folder of sample fonts here");

    var python = _Python();
    if (python == null)
      Assert.Ignore("no Python with fontTools on this machine to ask");

    var scratch = Directory.CreateTempSubdirectory("otfcorpus").FullName;
    try {
      foreach (var file in Directory.GetFiles(folder!, "*.otf")) {
        // A font fontTools cannot read either is one this has to refuse, not draw.
        var captured = _AskFontTools(python!, file, scratch, mayRefuse: true);
        if (captured == null) {
          Assert.Throws<InvalidDataException>(() => OpenTypeCffReader.FromFile(new FileInfo(file)), Path.GetFileName(file));
          continue;
        }

        var font = OpenTypeCffReader.FromFile(new FileInfo(file));
        _AssertMatchesCapture(font, captured, Path.GetFileName(file));
        Assert.That(OpenTypeCffFile.ToRawImage(font).Width, Is.GreaterThan(0));
      }
    } finally {
      Directory.Delete(scratch, true);
    }
  }

  // ---------------------------------------------------------------- helpers

  private static Dictionary<string, (int Offset, int Length)> _Directory(byte[] font) {
    var count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
    var tables = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
    for (var i = 0; i < count; ++i) {
      var record = 12 + i * 16;
      tables[Encoding.ASCII.GetString(font, record, 4)] = ((int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(record + 8)), (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(record + 12)));
    }

    return tables;
  }

  private static int _RecordOf(byte[] font, string tag) {
    var count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
    for (var i = 0; i < count; ++i)
      if (Encoding.ASCII.GetString(font, 12 + i * 16, 4) == tag)
        return 12 + i * 16;

    throw new InvalidOperationException(tag);
  }

  private static byte[] _Table(byte[] font, string tag) {
    var (offset, length) = _Directory(font)[tag];
    return font.AsSpan(offset, length).ToArray();
  }
}
