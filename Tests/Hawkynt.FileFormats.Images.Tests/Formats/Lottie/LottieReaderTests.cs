using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Pdf.Fonts.Data;
using FileFormat.Png;
using Hawkynt.FileFormats.Images;
using NUnit.Framework;

namespace FileFormat.Lottie.Tests;

[TestFixture]
public sealed class LottieReaderTests {

  private const string _Red = """{"ty":"fl","c":{"a":0,"k":[1,0,0,1]},"o":{"a":0,"k":100}}""";

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "LottieFixtures", name));

  /// <summary>An animation of 20 by 10 dots and ten frames.</summary>
  private static string _Animation(string layers, string more = "") => $$"""{"v":"5.7.0","fr":25,"ip":0,"op":10,"w":20,"h":10,{{more}}"layers":[{{layers}}]}""";

  private static string _Layer(int kind, string more) => $$"""{"ty":{{kind}},"ip":0,"op":10,"st":0,"ks":{},{{more}}}""";

  private static string _Shapes(string shapes, string more = "") => _Layer(4, $$"""{{more}}"shapes":[{{shapes}}]""");

  private static string _Rectangle(double left, double top, double width, double height)
    => FormattableString.Invariant($$$"""{"ty":"rc","p":{"a":0,"k":[{{{left + width / 2}}},{{{top + height / 2}}}]},"s":{"a":0,"k":[{{{width}}},{{{height}}}]},"r":{"a":0,"k":0}}""");

  private static LottieFile _Read(string json) => LottieReader.FromBytes(Encoding.UTF8.GetBytes(json));

  private static byte[] _Package(params (string Name, byte[] Data)[] parts) {
    using var memory = new MemoryStream();
    using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true))
      foreach (var (name, data) in parts) {
        using var stream = archive.CreateEntry(name).Open();
        stream.Write(data);
      }

    return memory.ToArray();
  }

  /// <summary>The colour of a dot as RRGGBBAA.</summary>
  private static string _Dot(LottieFile file, int x, int y, int frame = 0) {
    var image = LottieFile.ToRawImage(file, frame);
    return Convert.ToHexString(image.ToRgba32().AsSpan((y * image.Width + x) * 4, 4));
  }

  /// <summary>How many of a hundred painted dots are clearly another colour, both laid on nothing.</summary>
  private static double _Share(RawImage one, RawImage other) {
    Assert.That((one.Width, one.Height), Is.EqualTo((other.Width, other.Height)));
    var (a, b) = (one.ToRgba32(), other.ToRgba32());
    var (painted, different) = (0, 0);
    for (var i = 0; i < a.Length; i += 4) {
      if (a[i + 3] == 0 && b[i + 3] == 0)
        continue;

      ++painted;
      var most = Math.Abs(a[i + 3] - b[i + 3]);
      for (var c = 0; c < 3; ++c)
        most = Math.Max(most, Math.Abs(a[i + c] * a[i + 3] - b[i + c] * b[i + 3]) / 255);
      if (most > 40)
        ++different;
    }

    return 100.0 * different / Math.Max(1, painted);
  }

  /// <summary>What is left are edges, which Chromium smooths in another way.</summary>
  [TestCase("blend-mode.json", 156, 0.1)]
  [TestCase("matte.json", 156, 0.2)]
  [TestCase("pucker_bloat.json", 156, 0.8)]
  [TestCase("rounded_corners.json", 156, 0.3)]
  [TestCase("trim_path.json", 156, 0.4)]
  [TestCase("10151.json", 30, 2.2)]
  [TestCase("textrange.json", 100, 0.1)]
  [TestCase("water_filling.json", 147, 0.1)]
  [TestCase("themed.lottie", 150, 0.1)]
  [TestCase("multi_anim_theme.lottie", 75, 0.4)]
  [TestCase("multi_anim_theme.lottie", 225, 0.1)]
  [Category("Unit")]
  public void AFrame_LooksAsInLottieWeb(string name, int frame, double limit) {
    var file = LottieReader.FromBytes(_Fixture(name));
    var reference = PngFile.ToRawImage(PngReader.FromBytes(_Fixture($"{Path.GetFileNameWithoutExtension(name)}@{frame}.png")));

    Assert.That(_Share(LottieFile.ToRawImage(file, frame), reference), Is.LessThan(limit));
  }

  [Test]
  [Category("Unit")]
  public void APackage_GivesTheFramesOfAllItsAnimations() {
    var data = _Fixture("multi_anim_theme.lottie");
    var file = LottieReader.FromBytes(data);

    Assert.Multiple(() => {
      Assert.That(file.Kind, Is.EqualTo(LottieKind.Package));
      Assert.That(file.AnimationCount, Is.EqualTo(2));
      Assert.That(LottieFile.ImageCount(file), Is.EqualTo(300));
      Assert.That((file.Width, file.Height, file.FrameRate), Is.EqualTo((512, 512, 30)));
      Assert.That(LottieFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(512, 512, 32, "Rgba32", "Deflate", 300)));
      Assert.That(LottieFile.ToRawImage(file).Metadata!.TextEntries.Select(static entry => (entry.Keyword, entry.Text)), Does.Contain(("Title", "Main Scene")).And.Contain(("FrameRate", "30")));
      Assert.Throws<ArgumentOutOfRangeException>(() => LottieFile.ToRawImage(file, 300));
    });
  }

  [TestCase("a/")]
  [TestCase("animations/")]
  [Category("Unit")]
  public void TheAnimationsOfAPackage_StandAsTheManifestSays(string folder) {
    static byte[] Solid(string colour) => Encoding.UTF8.GetBytes(_Animation(_Layer(1, $$"""  "sw":20,"sh":10,"sc":"{{colour}}" """)));

    var file = LottieReader.FromBytes(_Package(
      ("manifest.json", """{"animations":[{"id":"second"},{"id":"first"}]}"""u8.ToArray()),
      (folder + "another.json", Solid("#0000ff")), (folder + "first.json", Solid("#00ff00")), (folder + "second.json", Solid("#ff0000"))));

    Assert.That(((int[])[0, 10, 20]).Select(frame => _Dot(file, 3, 3, frame)), Is.EqualTo(["FF0000FF", "00FF00FF", "0000FFFF"]));
  }

  [Test]
  [Category("Unit")]
  public void ALayer_IsSeenOnlyInItsFrames() {
    var file = _Read(_Animation("""{"ty":1,"ip":3,"op":5,"st":0,"ks":{"o":{"a":0,"k":50}},"sw":10,"sh":10,"sc":"#102030"}"""));

    Assert.Multiple(() => {
      Assert.That(LottieFile.ImageCount(file), Is.EqualTo(10));
      Assert.That(((int[])[2, 3, 4, 5]).Select(frame => _Dot(file, 2, 2, frame)), Is.EqualTo(["00000000", "10203080", "10203080", "00000000"]));
      Assert.That(_Dot(file, 12, 2, 3), Is.EqualTo("00000000"));
      Assert.That(file.NotDrawn(3), Is.Empty);
    });
  }

  [Test]
  [Category("Unit")]
  public void AKeyframe_LeadsOverToTheNextOne() {
    var file = _Read(_Animation(_Shapes(_Rectangle(0, 0, 4, 10) + "," + _Red)
      .Replace("\"ks\":{}", """ "ks":{"p":{"a":1,"k":[{"t":0,"s":[0,0],"o":{"x":[0],"y":[0]},"i":{"x":[1],"y":[1]}},{"t":8,"s":[16,0]}]}} """, StringComparison.Ordinal)));

    // Two dots further with each frame.
    Assert.That(Enumerable.Range(0, 10).Select(frame => Enumerable.Range(0, 20).First(x => _Dot(file, x, 5, frame) == "FF0000FF")), Is.EqualTo([0, 2, 4, 6, 8, 10, 12, 14, 16, 16]));
  }

  [Test]
  [Category("Unit")]
  public void AnOffsetTurnsAFullTrimRound_SoThatDashesBeginElsewhere() {
    const string line = """{"ty":"sh","ks":{"a":0,"k":{"c":false,"v":[[0,5],[20,5]],"i":[[0,0],[0,0]],"o":[[0,0],[0,0]]}}}""";
    const string dashes = """{"ty":"st","c":{"a":0,"k":[1,0,0,1]},"o":{"a":0,"k":100},"w":{"a":0,"k":4},"lc":1,"lj":1,"d":[{"n":"d","v":{"a":0,"k":15}},{"n":"g","v":{"a":0,"k":100}}]}""";
    static string Trim(int offset) => $$"""{"ty":"tm","s":{"a":0,"k":0},"e":{"a":0,"k":100},"o":{"a":0,"k":{{offset}}},"m":1}""";

    string Row(int offset) => string.Concat(Enumerable.Range(0, 20).Select(x => _Dot(_Read(_Animation(_Shapes($"{line},{Trim(offset)},{dashes}"))), x, 5) == "FF0000FF" ? '#' : '.'));
    Assert.Multiple(() => {
      Assert.That(Row(0), Is.EqualTo("###############....."));
      // The line begins in its middle and goes on at its other end, so there are two pieces of ten.
      Assert.That(Row(180), Is.EqualTo("####################"));
    });
  }

  [Test]
  [Category("Unit")]
  public void ABlendedFigureInAComposition_MixesOnlyWithWhatIsInThere() {
    var multiplied = _Red.Replace("\"ty\"", "\"bm\":1,\"ty\"", StringComparison.Ordinal);
    var ground = _Layer(1, """ "sw":20,"sh":10,"sc":"#00ff00" """);
    var inner = _Shapes(_Rectangle(0, 0, 20, 10) + "," + multiplied);

    Assert.Multiple(() => {
      Assert.That(_Dot(_Read(_Animation(inner + "," + ground)), 5, 5), Is.EqualTo("000000FF"));
      Assert.That(_Dot(_Read(_Animation(_Layer(0, """ "refId":"c","w":20,"h":10 """) + "," + ground, $$""" "assets":[{"id":"c","layers":[{{inner}}]}],""")), 5, 5), Is.EqualTo("FF0000FF"));
    });
  }

  private static string _Text(string animators, string fonts) => _Animation(
    _Layer(5, $$$""" "t":{"d":{"k":[{"t":0,"s":{"f":"F","s":10,"t":"iii","j":0,"fc":[0,0,0]}}]},"p":{},"m":{"a":{"a":0,"k":[0,0]}},"a":[{{{animators}}}]} """)
      .Replace("\"ks\":{}", """ "ks":{"p":{"a":0,"k":[0,9]}} """, StringComparison.Ordinal),
    $$""" "fonts":{"list":[{"fName":"F","fFamily":"Arial","fStyle":"Bold"{{fonts}}}]},""");

  private static (int Width, IReadOnlyCollection<string> NotDrawn) _Width(LottieFile file)
    => (Enumerable.Range(0, 20).Last(x => Enumerable.Range(0, 10).Any(y => !_Dot(file, x, y).EndsWith("00", StringComparison.Ordinal))), file.NotDrawn());

  [Test]
  [Category("Unit")]
  public void AText_UsesTheFontOfTheFileBeforeABundledOne() {
    var font = SubstituteFonts.TrueTypeFor("Courier-Bold")!;
    var (narrow, note) = _Width(_Read(_Text("", "")));
    var (inside, none) = _Width(_Read(_Text("", $$""","fPath":"data:font/ttf;base64,{{Convert.ToBase64String(font)}}" """)));
    var (beside, alsoNone) = _Width(LottieReader.FromBytes(_Package(("a/x.json", Encoding.UTF8.GetBytes(_Text("", ""","fPath":"f/some.ttf" """))), ("f/some.ttf", font))));
    var (_, broken) = _Width(_Read(_Text("", ""","fPath":"data:font/ttf;base64,AAEAAAAB" """)));

    Assert.Multiple(() => {
      Assert.That(narrow, Is.LessThan(10));
      Assert.That((inside, beside), Is.EqualTo((17, 17)));
      Assert.That((note.Count, none.Count, alsoNone.Count, broken.Count), Is.EqualTo((1, 0, 0, 1)));
    });
  }

  [Test]
  [Category("Unit")]
  public void ADamagedFont_GivesWayToABundledOne() {
    var font = SubstituteFonts.TrueTypeFor("Courier-Bold")!;
    var random = new Random(5);
    for (var i = 0; i < 40; ++i) {
      var damaged = font[..];
      for (var k = damaged.Length / 50; k > 0; --k)
        damaged[random.Next(300, damaged.Length)] = (byte)random.Next(256);

      var file = _Read(_Text("", $$""","fPath":"data:font/ttf;base64,{{Convert.ToBase64String(damaged)}}" """));
      Assert.That(() => LottieFile.ToRawImage(file), Throws.Nothing);
    }
  }

  [Test]
  [Category("Unit")]
  public void ColourChangesOfAText_ComeOneAfterTheOther() {
    const string animator = """{"s":{"t":0,"b":1,"rn":0,"sh":1,"s":{"a":0,"k":0},"e":{"a":0,"k":100},"o":{"a":0,"k":0},"a":{"a":0,"k":100},"ne":{"a":0,"k":0},"xe":{"a":0,"k":0}},"a":{"fs":{"a":0,"k":100},"fb":{"a":0,"k":100}}}""";
    var image = LottieFile.ToRawImage(_Read(_Text(animator, ""))).ToRgba32();
    var darkest = Enumerable.Range(0, 200).Where(i => image[i * 4 + 3] > 200).Min(i => image[i * 4 + 1]);

    Assert.That(darkest, Is.GreaterThan(250));
  }

  [TestCase("""{"ty":2,"ip":0,"op":10,"st":0,"ks":{},"refId":"p"}""", "pictures")]
  [TestCase("""{"ty":4,"ip":0,"op":10,"st":0,"ks":{},"shapes":[{"ty":"tw"}]}""", "twisted")]
  [TestCase("""{"ty":4,"ip":0,"op":10,"st":0,"ks":{},"shapes":[{"ty":"xx"}]}""", "'xx'")]
  [TestCase("""{"ty":1,"ip":0,"op":10,"st":0,"ks":{"o":{"a":0,"k":100,"x":"var $bm_rt = 1;"}},"sw":4,"sh":4,"sc":"#ffffff"}""", "expressions")]
  [Category("Unit")]
  public void WhatIsNotDrawn_IsTold(string layer, string expected) {
    // An address is never followed.
    var file = _Read(_Animation(layer, """ "assets":[{"id":"p","u":"https://example.invalid/","p":"a.png","w":4,"h":4}],"""));

    Assert.That(file.NotDrawn(), Has.Count.EqualTo(1).And.Some.Contains(expected));
  }

  [TestCase("")]
  [TestCase("{")]
  [TestCase("[]")]
  [TestCase("""{"w":5,"h":5}""")]
  [TestCase("""{"layers":[]}""")]
  [TestCase("""{"w":0,"h":5,"layers":[]}""")]
  [TestCase("""{"w":5,"h":5,"ip":0,"op":1e9,"layers":[]}""")]
  [TestCase("PK\u0003\u0004")]
  [Category("Unit")]
  public void WhatIsNoAnimation_IsRefused(string text) {
    Assert.Throws<InvalidDataException>(() => _Read(text));
    Assert.That(LottieFile.ReadImageInfo(Encoding.UTF8.GetBytes(text)), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void APackageWithoutAnimations_IsRefused() => Assert.Throws<InvalidDataException>(() => LottieReader.FromBytes(_Package(("manifest.json", "{}"u8.ToArray()))));

  [Test]
  [Category("Unit")]
  public void ACompositionInItself_IsRefused() {
    var nested = _Layer(0, """ "refId":"c","w":20,"h":10 """);
    var file = _Read(_Animation(nested, $$""" "assets":[{"id":"c","layers":[{{nested}}]}],"""));

    Assert.Throws<InvalidDataException>(() => LottieFile.ToRawImage(file));
  }

  /// <summary>Each of them would keep a machine busy for minutes or longer.</summary>
  [TestCase("""{"ty":"sr","sy":1,"pt":{"a":0,"k":1e12},"p":{"a":0,"k":[10,5]},"r":{"a":0,"k":0},"or":{"a":0,"k":2e5},"ir":{"a":0,"k":1e5},"os":{"a":0,"k":900},"is":{"a":0,"k":900}},{"ty":"st","c":{"a":0,"k":[1,0,0]},"o":{"a":0,"k":100},"w":{"a":0,"k":30},"lc":2,"lj":2}""")]
  [TestCase("""{"ty":"el","p":{"a":0,"k":[10,5]},"s":{"a":0,"k":[9,9]}},{"ty":"zz","s":{"a":0,"k":1},"r":{"a":0,"k":1e9},"pt":{"a":0,"k":1}},{"ty":"zz","s":{"a":0,"k":1},"r":{"a":0,"k":1e9},"pt":{"a":0,"k":1}},{"ty":"fl","c":{"a":0,"k":[1,0,0]},"o":{"a":0,"k":100}}""")]
  [TestCase("""{"ty":"el","p":{"a":0,"k":[10,5]},"s":{"a":0,"k":[9,9]}},{"ty":"fl","c":{"a":0,"k":[1,0,0]},"o":{"a":0,"k":100}},{"ty":"rp","c":{"a":0,"k":1e9},"o":{"a":0,"k":0},"tr":{}},{"ty":"rp","c":{"a":0,"k":1e9},"o":{"a":0,"k":0},"tr":{}}""")]
  [Category("Unit")]
  [CancelAfter(60_000)]
  public void MoreThanCanBeDrawn_IsRefused(string shapes) => Assert.Throws<InvalidDataException>(() => LottieFile.ToRawImage(_Read(_Animation(_Shapes(shapes)))));

  [Test]
  [Category("Unit")]
  public void ALargeCanvas_IsNotDrawnButTold() {
    var file = _Read("""{"v":"5","fr":1,"ip":0,"op":1,"w":60000,"h":60000,"layers":[]}""");

    Assert.That((file.Width, file.Height), Is.EqualTo((60000, 60000)));
    Assert.Throws<NotSupportedException>(() => LottieFile.ToRawImage(file));
  }

  [Test]
  [Category("Unit")]
  public void DamagedFiles_AreReadOrRefused() {
    foreach (var name in (string[])["10151.json", "textrange.json", "multi_anim_theme.lottie"]) {
      var whole = _Fixture(name);
      var random = new Random(888);
      for (var i = 0; i < 60; ++i) {
        var data = i % 3 == 0 ? whole[..random.Next(whole.Length)] : whole[..];
        for (var k = i % 3 * 4; k > 0 && data.Length > 0; --k)
          data[random.Next(data.Length)] = (byte)(i % 2 == 0 ? random.Next(256) : '0' + random.Next(10));

        try {
          LottieFile.ToRawImage(LottieReader.FromBytes(data), 0);
        } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
          // Refused.
        }
      }
    }
  }

  private static bool? _IsLottie<T>(byte[] data) where T : IImageFormatMetadata<T> => T.MatchesSignature(data);

  [Test]
  [Category("Unit")]
  public void OnlyAnimations_AreRecognised() {
    Assert.Multiple(() => {
      Assert.That(_IsLottie<LottieFile>(_Fixture("matte.json")), Is.True);
      Assert.That(_IsLottie<LottieFile>(_Fixture("matte.json")[..300]), Is.True);
      Assert.That(_IsLottie<LottieFile>(_Fixture("themed.lottie")), Is.True);
      Assert.That(_IsLottie<LottieFile>("""{"name":"package","version":"1.0.0","w":1,"h":2}"""u8.ToArray()), Is.Null);
      Assert.That(_IsLottie<LottieFile>(_Package(("manifest.json", []), ("word/document.xml", []))), Is.Null);
      Assert.That(FormatRegistry.DetectFromBytes(_Fixture("matte.json")), Is.EqualTo(ImageFormat.Lottie));
      Assert.That(FormatRegistry.DetectFromBytes(_Fixture("themed.lottie")), Is.EqualTo(ImageFormat.Lottie));
    });
  }
}
