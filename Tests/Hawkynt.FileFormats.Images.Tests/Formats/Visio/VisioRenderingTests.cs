using System;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.OpenDocumentDrawing.Tests;

namespace FileFormat.Visio.Tests;

/// <summary>Pages are drawn: as LibreOffice does it, or as the numbers in the file say.</summary>
[TestFixture]
public sealed class VisioRenderingTests {

  [TestCase("bgcolor.vsdx", 3)]
  [TestCase("color-boxes.vsdx", 1.5)]
  [TestCase("fdo86729-ms1252.vsd", 1)]
  [TestCase("tdf136564-WhiteTextBackground.vsdx", 6.5)]
  [TestCase("tdf154379-QuickStyleFillMatrix.vsdx", 0.5)]
  [TestCase("tdf76829-datetime-format.vsd", 5.5)]
  [TestCase("tdf76829-numeric-format.vsd", 5.5)]
  [TestCase("testfile5.vsdx", 0.5)]
  [TestCase("Visio11FormatLine.vsd", 4.5)]
  [TestCase("Visio11TextFieldsWithCurrency.vsd", 1.5)]
  [TestCase("Visio11TextFieldsWithUnits.vsd", 4.5)]
  [TestCase("Visio2013drawing.vsdx", 3)]
  [TestCase("Visio6TextFieldsWithUnits.vsd", 3.5)]
  [Category("Integration")]
  public void Read_LooksAsLibreOfficeDrawsIt(string name, double most) {
    var error = OdgFixtures.Distance(VisioFile.ToRawImage(VisioFixtures.Open(name)), VisioFixtures.Bytes(name + ".LibreOffice.png"));
    TestContext.Out.WriteLine($"{name}: {error:0.00}");
    Assert.That(error, Is.LessThanOrEqualTo(most));
  }

  private static uint _At(RawImage image, double x, double y) {
    var pixels = PixelConverter.Convert(image, PixelFormat.Rgba32).PixelData;
    var at = ((int)(y * 96) * image.Width + (int)(x * 96)) * 4;
    return (uint)(pixels[at] << 24 | pixels[at + 1] << 16 | pixels[at + 2] << 8 | pixels[at + 3]);
  }

  private const uint _RED = 0xCC0000FF;

  /// <summary>Places in inches from the upper left of the page of 4 by 2 inches that are red, and such that are clear.</summary>
  private static void _Check(byte[] drawing, (double X, double Y)[] red, (double X, double Y)[] clear) {
    var image = VisioFile.ToRawImage(VisioReader.FromBytes(drawing));
    Assert.That((image.Width, image.Height), Is.EqualTo((384, 192)));
    Assert.Multiple(() => {
      foreach (var (x, y) in red)
        Assert.That(_At(image, x, y), Is.EqualTo(_RED), $"red at {x}, {y}");
      foreach (var (x, y) in clear)
        Assert.That(_At(image, x, y) & 255, Is.Zero, $"clear at {x}, {y}");
    });
  }

  private static byte[] _Red(double x, double y, double width, double height, string geometry, string place = "") => VisioFixtures.Page(VisioFixtures.Shape(x, y, width, height, geometry, VisioFixtures.Red, place: place));

  [Test]
  public void Read_ABox_LiesWhereItsPinSays() => _Check(_Red(1, 1.5, 1, 0.5, VisioFixtures.Box(1, 0.5)), [(0.55, 0.3), (1.45, 0.7)], [(0.45, 0.5), (1.55, 0.5), (1, 0.2), (1, 0.8)]);

  [Test]
  public void Read_ATurnedBox_TurnsAgainstTheClock()
    => _Check(_Red(2, 1, 2, 0.2, VisioFixtures.Box(2, 0.2), FormattableString.Invariant($"<Angle>{Math.PI / 6}</Angle>")), [(2 + 0.87 * 0.9, 1 - 0.45), (2 - 0.87 * 0.9, 1.45)], [(2 + 0.87 * 0.9, 1.45), (2.9, 1)]);

  [TestCase("<FlipX>1</FlipX>", 2.3, 1.3)]
  [TestCase("<FlipY>1</FlipY>", 1.7, 0.7)]
  [TestCase("<FlipX>1</FlipX><FlipY>1</FlipY>", 2.3, 0.7)]
  [TestCase("", 1.7, 1.3)]
  public void Read_AFlippedShape_HasItsCornerElsewhere(string flip, double x, double y) {
    // Given a triangle with its right angle at the lower left.
    _Check(_Red(2, 1, 1, 1, VisioFixtures.Lines((0, 0), (1, 0), (0, 1), (0, 0)), flip), [(x, y)], [(4 - x, 2 - y)]);
  }

  [Test]
  public void Read_AnEllipse_ReachesTheEndsOfItsRadii()
    => _Check(_Red(2, 1, 2, 1, "<Ellipse IX=\"1\"><X>1</X><Y>0.5</Y><A>2</A><B>0.5</B><C>1</C><D>1</D></Ellipse>"), [(1.05, 1), (2.95, 1), (2, 0.55), (2, 1.45)], [(1.1, 0.6), (2.9, 1.4)]);

  [Test]
  public void Read_AnArc_BowsByWhatItSays()
    // From the left end to the right one, half a circle beneath them: the middle lies 0.5 to the right of the way there.
    => _Check(_Red(2, 1, 1, 1, "<MoveTo IX=\"1\"><X>0</X><Y>0.5</Y></MoveTo><ArcTo IX=\"2\"><X>1</X><Y>0.5</Y><A>0.5</A></ArcTo>"), [(2, 1.45), (1.6, 1.2)], [(2, 0.95), (1.52, 1.45)]);

  [Test]
  public void Read_AnEllipticalArc_GoesThroughItsMiddlePoint()
    => _Check(_Red(2, 1, 2, 1, "<MoveTo IX=\"1\"><X>0</X><Y>0.5</Y></MoveTo><EllipticalArcTo IX=\"2\"><X>2</X><Y>0.5</Y><A>1</A><B>1</B><C>0</C><D>2</D></EllipticalArcTo>"), [(2, 0.55), (1.05, 0.96)], [(2, 1.05), (1.1, 0.6)]);

  [Test]
  public void Read_APolyline_GoesThroughItsPoints()
    // The points are shares of the width and the height.
    => _Check(_Red(2, 1, 2, 1, "<MoveTo IX=\"1\"><X>0</X><Y>0</Y></MoveTo><PolylineTo IX=\"2\"><X>2</X><Y>0</Y><A>POLYLINE(0,0,0,1,1,1)</A></PolylineTo>"), [(1.05, 0.55), (2.95, 1.45)], []);

  [Test]
  public void Read_ANurbs_BendsTowardsItsPoints()
    // A curve of the third degree with four points is one of Bézier: its middle is at (0 + 3 + 3 + 0) / 8 of the height.
    => _Check(_Red(2, 1, 2, 1, "<MoveTo IX=\"1\"><X>0</X><Y>0</Y></MoveTo><NURBSTo IX=\"2\"><X>2</X><Y>0</Y><A>0</A><B>1</B><C>0</C><D>1</D><E>NURBS(1,3,0,0,0,1,0,1,1,1,0,1)</E></NURBSTo>"), [(2, 0.8), (2, 1.45)], [(2, 0.7), (1.02, 0.7)]);

  [Test]
  public void Read_ASectionThatIsNotShown_IsLeftOut() => _Check(VisioFixtures.Page(
    VisioFixtures.Shape(1, 1, 1, 1, VisioFixtures.Box(1, 1), VisioFixtures.Red)
    + VisioFixtures.Shape(2, 1, 0.5, 1, "<NoShow>1</NoShow>" + VisioFixtures.Box(0.5, 1), VisioFixtures.Red, id: 2)
    + VisioFixtures.Shape(3, 1, 1, 1, "<NoFill>1</NoFill>" + VisioFixtures.Box(1, 1), VisioFixtures.Red, id: 3)), [(1, 1)], [(2, 1), (3, 1)]);

  [Test]
  public void Read_AShapeInAGroup_TurnsWithIt() => _Check(VisioFixtures.Page(FormattableString.Invariant($"""
    <Shape ID="5" Type="Group" LineStyle="0" FillStyle="0" TextStyle="0"><XForm><PinX>2</PinX><PinY>1</PinY><Width>1.6</Width><Height>1.6</Height><LocPinX>0.8</LocPinX><LocPinY>0.8</LocPinY><Angle>{Math.PI / 2}</Angle></XForm>
    <Shapes>{VisioFixtures.Shape(1.4, 0.8, 0.4, 0.2, VisioFixtures.Box(0.4, 0.2), VisioFixtures.Red)}</Shapes></Shape>
    """)), [(2, 0.4), (2, 0.25), (1.95, 0.55)], [(2.6, 1), (2.15, 0.4)]);

  [Test]
  public void Read_LayersThatAreHidden_AreLeftOut() => _Check(VisioFixtures.Page(
    VisioFixtures.Shape(1, 1, 1, 1, VisioFixtures.Box(1, 1), VisioFixtures.Red + "<LayerMem><LayerMember>0</LayerMember></LayerMem>")
    + VisioFixtures.Shape(3, 1, 1, 1, VisioFixtures.Box(1, 1), VisioFixtures.Red + "<LayerMem><LayerMember>0;1</LayerMember></LayerMem>", id: 2),
    layers: "<Layer IX=\"0\"><Name>a</Name><Color>255</Color><Visible>0</Visible><Print>1</Print></Layer><Layer IX=\"1\"><Name>b</Name><Color>255</Color><Visible>1</Visible><Print>1</Print></Layer>"), [(3, 1)], [(1, 1)]);

  [Test]
  public void Read_AStyleSheet_GivesItsColourToTheShape() => _Check(VisioFixtures.Page(
    VisioFixtures.Shape(2, 1, 1, 1, VisioFixtures.Box(1, 1)).Replace("FillStyle=\"0\"", "FillStyle=\"7\""),
    $"<StyleSheet ID=\"6\" NameU=\"red\">{VisioFixtures.Red}</StyleSheet><StyleSheet ID=\"7\" NameU=\"based\" FillStyle=\"6\"/>"), [(2, 1)], [(1, 1)]);

  [Test]
  public void Read_AMaster_LendsItsGeometryAndColour() => _Check(VisioFixtures.Page(
    "<Shape ID=\"1\" Type=\"Shape\" Master=\"4\"><XForm><PinX>3</PinX><PinY>1</PinY></XForm></Shape>",
    more: $"<Masters><Master ID=\"4\" NameU=\"Box\"><Shapes>{VisioFixtures.Shape(1, 1, 1, 1, VisioFixtures.Box(1, 1), VisioFixtures.Red, id: 5)}</Shapes></Master></Masters>"), [(3, 1), (2.55, 0.55)], [(1, 1)]);

  [Test]
  public void Read_ABackground_LiesUnderThePageAndFollowsIt() {
    var drawing = VisioFixtures.Page(VisioFixtures.Shape(1, 1, 1, 1, VisioFixtures.Box(1, 1), VisioFixtures.Red), page: "BackPage=\"3\"", pages: $"""
      <Page ID="3" NameU="Behind" Background="1"><PageSheet><PageProps><PageWidth>4</PageWidth><PageHeight>2</PageHeight></PageProps></PageSheet><Shapes>{VisioFixtures.Shape(3, 1, 1, 1, VisioFixtures.Box(1, 1), VisioFixtures.Red)}</Shapes></Page>
      """);
    _Check(drawing, [(1, 1), (3, 1)], [(2, 1)]);
    var file = VisioReader.FromBytes(drawing);
    Assert.That(file.PageNames, Is.EqualTo(new[] { "First", "Behind" }));
    Assert.That(_At(VisioFile.ToRawImage(file, 1), 1, 1) & 255, Is.Zero);
  }

  [Test]
  public void Read_ADrawingToScale_IsBroughtOntoItsPaper() {
    // Given a house of 100 by 50 feet on a paper of 4 by 2 inches.
    var drawing = Encoding.UTF8.GetString(_Red(300, 300, 600, 600, VisioFixtures.Box(600, 600))).Replace("<PageWidth>4<", "<PageWidth>1200<").Replace("<PageHeight>2<", "<PageHeight>600<").Replace("<DrawingScale>1<", "<DrawingScale>300<");
    _Check(Encoding.UTF8.GetBytes(drawing), [(0.05, 0.05), (1.95, 1.95)], [(2.05, 1)]);
  }

  private static string _TextOf(VisioFile file, int page = 0) => file.Page(page).Document.Pages[0].AllText();

  // LibreOffice crops no pictures, gives a container the colour of its theme where it says white, and knows no ramps of colours; here the numbers of the files speak.
  [TestCase("gradient-fills.vsdx", 60, 125, 0xF80007FFu, TestName = "A ramp begins with its first colour on top")]
  [TestCase("gradient-fills.vsdx", 60, 260, 0x0900F6FFu, TestName = "and ends with the last one at the bottom")]
  [TestCase("gradient-fills.vsdx", 384, 194, 0x00BF01FFu, TestName = "A ramp of three colours has the second in the middle")]
  [TestCase("gradient-fills.vsdx", 624, 194, 0xFD0002FFu, TestName = "A round ramp begins in the middle")]
  [TestCase("gradient-fills.vsdx", 864, 194, 0xFF00007Fu, TestName = "A ramp that fades is half clear in the middle")]
  [TestCase("cropped-pictures.vsdx", 90, 235, 0x911EB4FFu, TestName = "A cropped picture begins with its second column")]
  [TestCase("cropped-pictures.vsdx", 190, 235, 0x46F0F0FFu, TestName = "and goes on with the third")]
  [TestCase("cropped-pictures.vsdx", 30, 235, 0u, TestName = "What is cropped is not there")]
  [TestCase("testVISIO.vssm", 560, 130, 0x32587AFFu, TestName = "A shade of the theme's colour")]
  [TestCase("testVISIO.vssm", 560, 390, 0x5B9BD5FFu, TestName = "The theme's own colour")]
  [TestCase("testVISIO.vstx", 380, 240, 0xFFFFFFFFu, TestName = "The white of a container is its own, not its theme's")]
  public void Read_ColoursAreThoseOfTheFile(string name, int x, int y, uint expected) {
    var actual = _At(VisioFile.ToRawImage(VisioFixtures.Open(name)), (x + 0.5) / 96, (y + 0.5) / 96);
    if (expected == 0)
      Assert.That(actual & 255, Is.Zero);
    else
      Assert.That(Enumerable.Range(0, 4).Max(i => Math.Abs((int)(actual >> 8 * i & 255) - (int)(expected >> 8 * i & 255))), Is.LessThanOrEqualTo(2), $"{actual:X8}");
  }

  private static string _Bare(string text) => string.Concat(text.Where(character => !char.IsWhiteSpace(character)));

  // What stands in the text is what libvisio reads; dates are written as the pattern beside them asks, which it does not follow.
  [TestCase("tdf76829-numeric-format.vsd", "Number of lines, generic format: 1", "Number decimal places:: 1.00", "Creator, standard text: Bartosz Kosiorek")]
  [TestCase("tdf76829-datetime-format.vsd", "Wednesday, 30. November 2005", "02. Jun. 2003 - 01. Oct. 2003", "Fertigstellungsphase III - Versuche", "Jede Ähnlichkeit mit tatsächlichen Firmen", "Contoso Pharmaceuticals, Inc.")]
  [TestCase("Visio5TextFieldsWithUnits.vsd", "Text with [cm] units 1.0 cm", "Example testing text")]
  [TestCase("Visio11TextFieldsWithCurrency.vsd", "1 currency format", "1 currency format with 4 precision")]
  public void Read_Words_AreThoseOfTheFile(string name, params string[] words) {
    var text = _Bare(_TextOf(VisioFixtures.Open(name)));
    Assert.Multiple(() => {
      foreach (var word in words)
        Assert.That(text, Does.Contain(_Bare(word)));
    });
  }

  [Test]
  public void Read_AMasterThatHoldsItself_ComesToAnEnd() => Assert.That(VisioFile.ToRawImage(VisioFixtures.Open("recursion-cycle.vsdx")).Width, Is.GreaterThan(0));

  [TestCaseSource(typeof(VisioFixtures), nameof(VisioFixtures.Drawings))]
  public void ReadImageInfo_SaysWhatReadingGives(string name) {
    var data = VisioFixtures.Bytes(name);
    var file = VisioReader.FromBytes(data);
    var image = VisioFile.ToRawImage(file);
    var info = VisioFile.ReadImageInfo(data);
    Assert.That((info?.Width, info?.Height, info?.BitsPerPixel, info?.FrameCount), Is.EqualTo((image.Width, image.Height, RawImage.BitsPerPixel(image.Format), VisioFile.ImageCount(file))));
    TestContext.Out.WriteLine($"{image.Width}x{image.Height} {string.Join(", ", file.PageNames)}; {string.Join(", ", file.NotDrawn())}; {string.Join(", ", file.Texts.Select(text => text.Keyword + "=" + text.Text))}");
  }
}
