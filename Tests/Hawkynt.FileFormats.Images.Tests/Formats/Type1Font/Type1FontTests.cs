using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FileFormat.Core;
using FileFormat.OpenTypeCff;
using FileFormat.TrueType;

namespace FileFormat.Type1Font.Tests;

/// <summary>Type 1 fonts against what FreeType reads of them; see Fixtures\Type1Font\PROVENANCE.txt.</summary>
[TestFixture]
public sealed class Type1FontTests {

  private static readonly string[] _Captured = [
    "plain.pfb", "open-iv.pfb", "short-iv.pfb", "slanted.pfa", "masters.pfb", "notdef-last.pfb", "no-trailer.t1",
    "TestT1-Regular.pfa", "TestT1-Regular.pfb", "TestT1-ellipsis-hinted.pfa", "TestT1-weird-zeros.pfa",
  ];

  private static readonly string[] _All = [.. _Captured, "plain.pfa", "plain.t1", "split.pfb"];

  internal static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Type1Font", name);

  internal static byte[] Bytes(string name) => File.ReadAllBytes(PathOf(name));

  // ---------------------------------------------------------------- reading

  [TestCaseSource(nameof(_Captured))]
  [Category("Unit")]
  public void FromBytes_EveryGlyphIsTheOneFreeTypeReads(string name) {
    var font = Type1FontReader.FromBytes(Bytes(name));

    // FreeType counts glyphs by their place, so .notdef changes places with the first one and is not put in front of it.
    var expected = File.ReadAllLines(PathOf(name + ".outlines.txt")).Where(static line => !line.StartsWith('#')).Select(_Capture).ToDictionary(static glyph => glyph.Name);
    Assert.That(font.Glyphs.Select(static glyph => glyph.Name), Is.EquivalentTo(expected.Keys));
    Assert.That(font.Glyphs[0].Name, Is.EqualTo(".notdef"));

    // FreeType keeps points in whole font units and cuts off what a division leaves behind the point.
    var m = font.FontMatrix;
    static double Whole(double value) => Math.Floor(value + 1e-9);
    foreach (var glyph in font.Glyphs) {
      Assert.That(glyph.AdvanceWidth * m[0] * 1000, Is.EqualTo(expected[glyph.Name].Advance).Within(1.0 / 64), $"{name}: advance of {glyph.Name}");
      var contours = glyph.Contours.Select(contour => contour.Select(p => new OpenTypeCffPoint(
        (m[0] * Whole(p.X) + m[2] * Whole(p.Y) + m[4]) * 1000,
        (m[1] * Whole(p.X) + m[3] * Whole(p.Y) + m[5]) * 1000,
        p.OnCurve)).ToArray());
      _AssertSame(contours, expected[glyph.Name].Contours, 1.0 / 32, $"{name}: {glyph.Name}");
    }
  }

  [TestCase("plain.pfa", Type1Container.Pfa)]
  [TestCase("plain.t1", Type1Container.Raw)]
  [TestCase("split.pfb", Type1Container.Pfb)]
  [Category("Unit")]
  public void FromBytes_OneFontIsTheSameHoweverItIsStored(string name, Type1Container container) {
    var plain = Type1FontReader.FromBytes(Bytes("plain.pfb"));
    var other = Type1FontReader.FromBytes(Bytes(name));

    Assert.That(plain.Container, Is.EqualTo(Type1Container.Pfb));
    Assert.That(other.Container, Is.EqualTo(container));
    Assert.That(other.ClearText.ToArray(), Is.EqualTo(plain.ClearText.ToArray()));
    Assert.That(other.PrivateText.ToArray(), Is.EqualTo(plain.PrivateText.ToArray()));
    Assert.That(other.Trailer.ToArray(), Is.EqualTo(plain.Trailer.ToArray()));
    Assert.That(Type1FontFile.ToRawImage(other).PixelData, Is.EqualTo(Type1FontFile.ToRawImage(plain).PixelData));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_KeepsNamesEncodingAndMatrix() {
    var plain = Type1FontReader.FromBytes(Bytes("plain.pfb"));
    Assert.That(plain.FontName, Is.EqualTo("Fixture-Plain"));
    Assert.That(plain.FamilyName, Is.EqualTo("Fixture ä"));
    Assert.That(plain.FontMatrix, Is.EqualTo(new[] { 0.001, 0, 0, 0.001, 0, 0 }));
    Assert.That(plain.WeightVector, Is.Empty);
    Assert.That(plain.Encoding, Has.Count.EqualTo(149));
    Assert.That((plain.Encoding[65], plain.Encoding[194]), Is.EqualTo(("A", "acute")));

    var own = Type1FontReader.FromBytes(Bytes("open-iv.pfb"));
    Assert.That(own.Encoding, Is.EquivalentTo(new Dictionary<int, string> { [65] = "A", [79] = "O", [127] = "", [225] = "Aacute" }));
    Assert.That(Type1FontReader.FromBytes(Bytes("masters.pfb")).WeightVector, Is.EqualTo(new[] { 0.25, 0.75 }));
  }

  // ---------------------------------------------------------------- the sheet

  /// <summary>Two rasterisers differ along edges by a few levels, so a mean of two is let through and a glyph out of place is not.</summary>
  [Test]
  [Category("Unit")]
  public void ToRawImage_IsTheSheetFontToolsOutlinesMake() {
    var ours = Type1FontFile.ToRawImage(Type1FontReader.FromBytes(Bytes("notdef-last.pfb")));
    var theirs = FormatIO.Decode<FileFormat.Png.PngFile>(Bytes("notdef-last.pfb.sheet.png"));
    Assert.That((ours.Width, ours.Height), Is.EqualTo((theirs.Width, theirs.Height)));

    var a = ours.ToRgb24();
    var b = theirs.ToRgb24();
    Assert.That(a.Zip(b, static (x, y) => Math.Abs(x - y)).Average(), Is.LessThan(2.0));
    Assert.That(a.Zip(b, static (x, y) => (x == 0 && y > 128) || (y == 0 && x > 128)).Count(static wrong => wrong), Is.Zero);
  }

  [Test]
  [Category("Unit")]
  public void ToRawImage_AMatrixOfHalfTheSizeDrawsHalfTheSize() {
    var glyph = new Type1Glyph(".notdef", 1000, [[new(0, 0, true), new(800, 0, true), new(800, 800, true), new(0, 800, true)]]);
    var large = Type1FontFile.ToRawImage(Type1FontWriter.FromGlyphs([glyph])).ToRgb24();
    var small = Type1FontFile.ToRawImage(Type1FontWriter.FromGlyphs([glyph], 2000)).ToRgb24();
    double Ink(byte[] pixels) => pixels.Sum(static value => 255 - value);

    Assert.That(Ink(large) / Ink(small), Is.EqualTo(4).Within(0.05));
  }

  [TestCaseSource(nameof(_All))]
  [Category("Unit")]
  public void ReadImageInfo_StatesTheSizeOfTheSheet(string name) {
    var info = Type1FontFile.ReadImageInfo(Bytes(name))!.Value;
    var image = Type1FontFile.ToRawImage(Type1FontReader.FromBytes(Bytes(name)));
    Assert.That((info.Width, info.Height, info.Compression), Is.EqualTo((image.Width, image.Height, "Type 1")));
    Assert.That(Type1FontFile.ReadImageInfo(Bytes(name).AsSpan(0, 600)), Is.Null);
  }

  // ---------------------------------------------------------------- writing

  [TestCase("plain.pfb")]
  [TestCase("plain.pfa")]
  [TestCase("plain.t1")]
  [TestCase("short-iv.pfb")]
  [TestCase("masters.pfb")]
  [TestCase("no-trailer.t1")]
  [TestCase("TestT1-Regular.pfb")]
  [Category("Unit")]
  public void ToBytes_AFontThatWasReadIsWrittenByteForByte(string name)
    => Assert.That(Type1FontWriter.ToBytes(Type1FontReader.FromBytes(Bytes(name))), Is.EqualTo(Bytes(name)));

  [Test]
  [Category("Unit")]
  public void ToBytes_AFontChangesItsContainerAndNothingElse([ValueSource(nameof(_All))] string name, [Values] Type1Container container) {
    var font = Type1FontReader.FromBytes(Bytes(name));
    var back = Type1FontReader.FromBytes(Type1FontWriter.ToBytes(font with { Container = container }));

    Assert.That(back.Container, Is.EqualTo(container));
    Assert.That(back.ClearText.ToArray(), Is.EqualTo(font.ClearText.ToArray()));
    Assert.That(back.PrivateText.ToArray(), Is.EqualTo(font.PrivateText.ToArray()));
    Assert.That(Type1FontFile.ToRawImage(back).PixelData, Is.EqualTo(Type1FontFile.ToRawImage(font).PixelData));
  }

  [Test]
  [Category("Unit")]
  public void FromGlyphs_OutlinesNamesAndEncodingComeBack() {
    Type1Glyph[] glyphs = [
      new(".notdef", 500, []),
      new("A", 700.5, [[new(-20, 0, true), new(680.25, 0, true), new(330, -700, true)], [new(0, 0, true), new(0, 200, false), new(100.015625, 300, false), new(300, 300, true)]]),
      new("far", 32000, [[new(0, 0, true), new(32000, 0, true), new(32000, 16384, true)]]),
      new("", 250, []),
    ];
    var encoding = new Dictionary<int, string> { [0] = "A", [255] = "far" };
    var font = Type1FontReader.FromBytes(Type1FontWriter.ToBytes(Type1FontWriter.FromGlyphs(glyphs, 2048, "Made-Up", "Made (up) \\ ü", encoding)));

    Assert.That((font.FontName, font.FamilyName), Is.EqualTo(("Made-Up", "Made (up) \\ ü")));
    Assert.That(font.FontMatrix[0], Is.EqualTo(1.0 / 2048).Within(1e-15));
    Assert.That(font.Encoding, Is.EquivalentTo(encoding));
    Assert.That(font.Glyphs.Select(static glyph => (glyph.Name, glyph.AdvanceWidth)), Is.EqualTo(glyphs.Select(static glyph => (glyph.Name, glyph.AdvanceWidth))));
    for (var i = 0; i < glyphs.Length; ++i)
      _AssertSame(font.Glyphs[i].Contours, glyphs[i].Contours, 0, glyphs[i].Name);
  }

  [Test]
  [Category("Unit")]
  public void FromGlyphs_RefusesWhatACharstringOrPostScriptCannotSay() {
    static IReadOnlyList<IReadOnlyList<OpenTypeCffPoint>> Line(params OpenTypeCffPoint[] points) => [points];
    Assert.Multiple(() => {
      Assert.That(() => Type1FontWriter.FromGlyphs([new("a b", 0, [])]), Throws.ArgumentException, "a space in a name");
      Assert.That(() => Type1FontWriter.FromGlyphs([new("a", 0, []), new("a", 0, [])]), Throws.ArgumentException, "a name twice");
      Assert.That(() => Type1FontWriter.FromGlyphs([new("a", 0, Line(new OpenTypeCffPoint(0, 0, false)))]), Throws.ArgumentException, "a contour that starts off the curve");
      Assert.That(() => Type1FontWriter.FromGlyphs([new("a", 0, Line(new(0, 0, true), new(1, 1, false)))]), Throws.ArgumentException, "half a curve");
      Assert.That(() => Type1FontWriter.FromGlyphs([new("a", double.NaN, [])]), Throws.InstanceOf<ArgumentOutOfRangeException>(), "no number");
      Assert.That(() => Type1FontWriter.FromGlyphs([new("a", 0, Line(new(-20000, 0, true), new(20000, 0, true)))]), Throws.InstanceOf<ArgumentOutOfRangeException>(), "too far");
      Assert.That(() => Type1FontWriter.FromGlyphs([], 8), Throws.InstanceOf<ArgumentOutOfRangeException>(), "too few units");
      Assert.That(() => Type1FontWriter.FromGlyphs([], 1000, "a/b"), Throws.ArgumentException, "a slash in the name of the font");
      Assert.That(() => Type1FontWriter.FromGlyphs([], 1000, "a", "b", new Dictionary<int, string> { [256] = "a" }), Throws.InstanceOf<ArgumentOutOfRangeException>(), "a code of nine bits");
    });
  }

  [TestCase(1, 1)]
  [TestCase(17, 5)]
  [TestCase(5, 33)]
  [TestCase(200, 120)]
  [Category("Unit")]
  public void FromRawImage_DrawsTheSheetTheTrueTypeWriterMakes(int width, int height) {
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < width * height; ++i)
      pixels.AsSpan(i * 3, 3).Fill((i * 7 % 5 + i / width) % 3 == 0 ? (byte)0 : (byte)255);
    var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };

    var font = Type1FontReader.FromBytes(Type1FontWriter.ToBytes(Type1FontFile.FromRawImage(picture)));
    var expected = TrueTypeFile.ToRawImage(TrueTypeReader.FromBytes(TrueTypeWriter.ToBytes(TrueTypeWriter.FromRawImage(picture))));
    Assert.That(Type1FontFile.ToRawImage(font).PixelData, Is.EqualTo(expected.PixelData));
  }

  // ---------------------------------------------------------------- what is refused

  /// <summary>plain.pfb with one piece of its decrypted part replaced.</summary>
  private static byte[] _Changed(string from, string to, string name = "plain.pfb") {
    var font = Type1FontReader.FromBytes(Bytes(name));
    var text = Encoding.Latin1.GetString(font.PrivateText.Span);
    Assert.That(text, Does.Contain(from));
    var cipher = Type1Cipher.Encrypt(new byte[4], Encoding.Latin1.GetBytes(text.Replace(from, to)), Type1Cipher.Eexec);
    return [.. font.ClearText.ToArray(), .. cipher, .. font.Trailer.ToArray()];
  }

  /// <summary>A font of one glyph and one subroutine, given as charstrings.</summary>
  private static byte[] _Font(byte[] glyph, byte[]? subroutine = null) {
    static string Code(byte[] code) => $"{code.Length + 4} RD " + Encoding.Latin1.GetString(Type1Cipher.Encrypt(new byte[4], code, Type1Cipher.CharString));
    var text = $"dup /Private 8 dict dup begin /Subrs 1 array dup 0 {Code(subroutine ?? [11])} NP ND 2 index /CharStrings 1 dict dup begin /.notdef {Code(glyph)} ND end end mark currentfile closefile\n";
    return [.. "%!PS-AdobeFont-1.0: X\n/FontName /X def currentfile eexec\n"u8, .. Type1Cipher.Encrypt(new byte[4], Encoding.Latin1.GetBytes(text), Type1Cipher.Eexec)];
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_RefusesCharstringsThatCannotBeRun() {
    Assert.That(Type1FontReader.FromBytes(_Font([139, 239, 13, 14])).Glyphs.Single().AdvanceWidth, Is.EqualTo(100), "one that can");
    var cases = new Dictionary<string, byte[]> {
      ["a subroutine that is not there"] = _Font([139, 239, 13, 142, 10, 14]),
      ["a subroutine that calls itself"] = _Font([139, 239, 13, 139, 10, 14], [139, 10, 11]),
      ["an unknown command"] = _Font([139, 239, 13, 2, 14]),
      ["an unknown command of two bytes"] = _Font([139, 239, 13, 12, 99, 14]),
      ["too few numbers"] = _Font([139, 239, 13, 139, 5, 14]),
      ["a number that is cut off"] = _Font([139, 239, 13, 255, 0]),
      ["an accented character without its parts"] = _Font([139, 239, 13, 139, 139, 139, 204, 247, 86, 12, 6]),
      ["a blend in a font of one design"] = _Font([139, 239, 13, 139, 139, 141, 153, 12, 16, 12, 17, 14]),
      ["more numbers than the stack holds"] = _Font([139, 239, 13, .. Enumerable.Repeat((byte)139, 70), 14]),
    };
    Assert.Multiple(() => {
      foreach (var (what, data) in cases)
        Assert.That(() => Type1FontReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>(), what);
    });
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_RefusesFilesThatAreNoWholeFont() {
    var pfb = Bytes("plain.pfb");
    var clear = Encoding.Latin1.GetString(Type1FontReader.FromBytes(pfb).ClearText.Span);
    byte[] Clear(string from, string to) => [.. Encoding.Latin1.GetBytes(clear.Replace(from, to)), .. Bytes("plain.t1")[clear.Length..]];
    byte[] Pfb(int at, byte value) {
      var copy = (byte[])pfb.Clone();
      copy[at] = value;
      return copy;
    }

    var cases = new Dictionary<string, byte[]> {
      ["nothing"] = [],
      ["a PostScript page"] = Encoding.ASCII.GetBytes("%!PS-Adobe-3.0\n0 0 moveto showpage\n"),
      ["a mention of eexec"] = Encoding.ASCII.GetBytes("%!PS-AdobeFont-1.0: X\n% eexec follows\n"),
      ["nothing behind eexec"] = Encoding.ASCII.GetBytes("%!PS-AdobeFont-1.0: X\ncurrentfile eexec\n"),
      ["a matrix of zeros"] = Clear("[0.001 0 0 0.001 0 0]", "[0 0 0 0 0 0]"),
      ["no %! in front"] = Clear("%!PS", "%?PS"),
      ["no CharStrings"] = _Changed("/CharStrings", "/CharStringz"),
      ["a segment of type 4"] = Pfb(1, 4),
      ["a segment longer than the file"] = Pfb(4, 0x7F),
      ["a charstring longer than the file"] = _Changed("/open ", "/open 9"),
      ["other letters among the digits"] = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(Bytes("plain.pfa")).Replace("eexec\n", "eexec\n0000xyz")),
    };
    Assert.Multiple(() => {
      foreach (var (what, data) in cases)
        Assert.That(() => Type1FontReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>(), what);
    });
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_ChargesForAllGlyphsTogether() {
    // Sixteen calls deep, each level calling the next twice and more, no single glyph may run forever.
    byte[] twice = [139, 10, 139, 10, 11];
    Assert.That(() => Type1FontReader.FromBytes(_Font([139, 239, 13, 139, 10, 14], twice)), Throws.InstanceOf<InvalidDataException>());
  }

  [TestCase("plain.pfb")]
  [TestCase("plain.pfa")]
  [TestCase("masters.pfb")]
  [Category("Unit")]
  public void FromBytes_DamagedFilesAreReadOrRefused(string name) {
    var file = Bytes(name);
    var random = new Random(file.Length);
    var damaged = Enumerable.Range(0, 200).Select(i => file[..(file.Length * i / 200)])
      .Concat(Enumerable.Range(0, 400).Select(_ => {
        var copy = (byte[])file.Clone();
        for (var flips = random.Next(1, 4); flips > 0; --flips)
          copy[random.Next(copy.Length)] ^= (byte)(1 << random.Next(8));
        return copy;
      })).ToArray();

    var failures = new ConcurrentBag<string>();
    Parallel.For(0, damaged.Length, i => {
      try {
        Type1FontFile.ToRawImage(Type1FontReader.FromBytes(damaged[i]));
      } catch (InvalidDataException) {
        // Refused, which is what has to happen where it is not read.
      } catch (Exception ex) {
        failures.Add($"copy {i}: {ex}");
      }
    });
    Assert.That(failures, Is.Empty);
  }

  // ---------------------------------------------------------------- comparing outlines

  private static (string Name, double Advance, List<OpenTypeCffPoint[]> Contours) _Capture(string line) {
    var bar = line.IndexOf('|');
    var head = line[..bar].TrimEnd();
    var space = head.LastIndexOf(' ');
    var contours = new List<List<OpenTypeCffPoint>>();
    var onCurve = 0;
    foreach (var token in line[(bar + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
      switch (token) {
        case "M":
          contours.Add([]);
          onCurve = 0;
          break;
        case "L":
          onCurve = 0;
          break;
        case "C":
          onCurve = 2;
          break;
        case "Z":
          break;
        default: {
          var comma = token.IndexOf(',');
          contours[^1].Add(new(double.Parse(token[..comma], CultureInfo.InvariantCulture), double.Parse(token[(comma + 1)..], CultureInfo.InvariantCulture), onCurve-- <= 0));
          break;
        }
      }

    return (space < 0 ? "" : head[..space], double.Parse(head[(space + 1)..], CultureInfo.InvariantCulture), contours.Select(static contour => contour.ToArray()).ToList());
  }

  /// <summary>Compares contours without the line FreeType draws back to the start of each.</summary>
  private static void _AssertSame(IEnumerable<IReadOnlyList<OpenTypeCffPoint>> actual, IEnumerable<IReadOnlyList<OpenTypeCffPoint>> expected, double tolerance, string what) {
    static OpenTypeCffPoint[][] Open(IEnumerable<IReadOnlyList<OpenTypeCffPoint>> contours) => contours.Select(static contour =>
      contour.Count > 1 && contour[^1].OnCurve && contour[^2].OnCurve && contour[^1] == contour[0] ? contour.Take(contour.Count - 1).ToArray() : contour.ToArray()).ToArray();

    static double[] Numbers(OpenTypeCffPoint[][] contours) => contours.SelectMany(static contour => contour).SelectMany(static p => new[] { p.X, p.Y }).ToArray();

    var a = Open(actual);
    var b = Open(expected);
    Assert.That(a.Select(static contour => string.Concat(contour.Select(static p => p.OnCurve ? '.' : '~'))), Is.EqualTo(b.Select(static contour => string.Concat(contour.Select(static p => p.OnCurve ? '.' : '~')))), what);
    Assert.That(Numbers(a), Is.EqualTo(Numbers(b)).Within(tolerance), what);
  }
}
