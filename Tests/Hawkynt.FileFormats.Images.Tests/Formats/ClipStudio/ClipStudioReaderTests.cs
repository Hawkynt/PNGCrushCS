using System;
using System.IO;
using System.Linq;
using System.Numerics;
using FileFormat.Core;
using NUnit.Framework;

namespace FileFormat.ClipStudio.Tests;

[TestFixture]
public sealed class ClipStudioReaderTests {

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "ClipStudioFixtures", name));

  /// <summary>The share of pixels that differ by more than two, in colours multiplied with their opacity.</summary>
  private static double _ShareOfOthers(RawImage one, RawImage other, out int most) {
    Assert.That((one.Width, one.Height), Is.EqualTo((other.Width, other.Height)));
    var (a, b) = (one.ToRgba32(), other.ToRgba32());
    var others = most = 0;
    for (var i = 0; i < a.Length; i += 4) {
      var difference = Math.Abs(a[i + 3] - b[i + 3]);
      for (var c = 0; c < 3; ++c)
        difference = Math.Max(difference, Math.Abs((a[i + c] * a[i + 3] + 127) / 255 - (b[i + c] * b[i + 3] + 127) / 255));
      most = Math.Max(most, difference);
      if (difference > 2)
        ++others;
    }

    return others * 4d / a.Length;
  }

  [Test]
  [Category("Unit")]
  public void ADocument_TellsOfItsLayers() {
    var file = ClipStudioReader.FromBytes(_Fixture("layers.clip"));

    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height, file.Dpi), Is.EqualTo((300, 260, 350d)));
      Assert.That(file.Layers.Select(static l => (l.Name, l.Kind, l.Opacity)), Is.EqualTo(new[] {
        ("用紙", ClipStudioLayerKind.Paper, 1f), ("layer 1", ClipStudioLayerKind.Raster, 0.5f), ("group", ClipStudioLayerKind.Folder, 1f)
      }));
      Assert.That(file.Layers[2].Children.Select(static l => l.Name), Is.EqualTo(new[] { "inner" }));
      Assert.That(file.Layers.All(static l => l is { IsVisible: true, IsClipped: false, IsMasked: false, BlendMode: ClipStudioBlendMode.Normal }), Is.True);
      Assert.That(file.UndrawnLayers, Is.Empty);
      Assert.That(ClipStudioFile.ToRawImage(file).Metadata?.DpiX, Is.EqualTo(350));
      Assert.That(ClipStudioFile.ReadImageInfo(_Fixture("layers.clip")), Is.EqualTo(new ImageInfo(300, 260, 32, "Rgba32", "Deflate", 1)));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheLayersLaidOverEachOther_AreThePictureOfTheApplication() {
    var file = ClipStudioReader.FromBytes(_Fixture("layers.clip"));

    _ = _ShareOfOthers(file.Flatten(), file.Preview!, out var most);
    Assert.That(most, Is.LessThanOrEqualTo(1));
    Assert.That(ClipStudioFile.ToRawImage(file).PixelData, Is.EqualTo(file.Preview!.ToRgba32()));
  }

  [Test]
  [Category("Unit")]
  public void AnAnimation_ShowsThePictureTheApplicationKept() {
    var file = ClipStudioReader.FromBytes(_Fixture("anim.clip"));

    Assert.That(file.UndrawnLayers.Select(static l => l.Name), Is.EqualTo(new[] { "anim" }));
    Assert.That(ClipStudioFile.ToRawImage(file).PixelData, Is.EqualTo(file.Preview!.ToRgba32()));
  }

  /// <summary>Real documents that are too large to be kept here; see the README beside the fixtures.</summary>
  [TestCase("test.clip", 0)]
  [TestCase("emptyimage.clip", 0)]
  [TestCase("test_export_all_features.clip", 0.024)] // edges of borders, and gradients by less than a pixel
  [Category("Integration")]
  public void LargerDocuments_AreAsTheApplicationFlattenedThem(string name, double share) {
    var path = Path.Combine(Environment.GetEnvironmentVariable("CLIP_SAMPLES") ?? string.Empty, name);
    if (!File.Exists(path))
      Assert.Ignore("CLIP_SAMPLES does not name the folder of the samples.");

    var file = ClipStudioReader.FromFile(new(path));
    Assert.That(file.UndrawnLayers, Is.Empty);
    Assert.That(_ShareOfOthers(file.Flatten(), file.Preview!, out _), Is.LessThanOrEqualTo(share));
  }

  /// <summary>Pixels of a layer and of what is below it, and what CLIP STUDIO PAINT exported.</summary>
  [Test]
  [Category("Unit")]
  public void EveryBlendMode_MixesAsTheApplicationDoes() {
    var rows = File.ReadAllLines(Path.Combine(TestContext.CurrentContext.TestDirectory, "ClipStudioFixtures", "BlendSamples.tsv")).Select(static line => line.Split('\t')).ToArray();
    var modes = Enum.GetValues<ClipStudioBlendMode>().Where(static m => m != ClipStudioBlendMode.PassThrough);
    Assert.That(rows.Select(static row => Enum.Parse<ClipStudioBlendMode>(row[0])).Distinct(), Is.EquivalentTo(modes));

    Assert.Multiple(() => {
      foreach (var group in rows.GroupBy(static row => row[0])) {
        var samples = group.ToArray();
        var builder = new ClipStudioBuilder(samples.Length, 1);
        var below = builder.Layer(("LayerRenderMipmap", builder.Mipmap(builder.Color(samples.Length, 1, [.. samples.SelectMany(static s => _Bytes(s[1]))]))));
        var above = builder.Layer(("LayerRenderMipmap", builder.Mipmap(builder.Color(samples.Length, 1, [.. samples.SelectMany(static s => _Bytes(s[2]))]))), ("LayerComposite", (long)Enum.Parse<ClipStudioBlendMode>(group.Key)));
        var result = ClipStudioReader.FromBytes(builder.Build(below, above)).Flatten().PixelData;
        for (var i = 0; i < samples.Length; ++i)
          for (var c = 0; c < 4; ++c)
            Assert.That(Math.Abs(result[4 * i + c] - _Bytes(samples[i][3])[c]), Is.LessThanOrEqualTo(2), string.Join(" | ", samples[i]));
      }
    });

    static byte[] _Bytes(string text) => [.. text.Split(' ').Select(byte.Parse)];
  }

  // What the application made of these colours, as csp-format measured it.
  [TestCase(1, new[] { -20, 40 }, new[] { 127, 127, 127 }, new[] { 93, 93, 93 })]
  [TestCase(1, new[] { -18, 100 }, new[] { 145, 146, 0 }, new[] { 0, 255, 0 })]
  [TestCase(4, new[] { 0, 0, -30 }, new[] { 100, 50, 0 }, new[] { 70, 35, 0 })]
  [TestCase(4, new[] { 0, 0, 30 }, new[] { 55, 6, 6 }, new[] { 114, 42, 42 })]
  [TestCase(4, new[] { 0, -50, 0 }, new[] { 55, 6, 6 }, new[] { 43, 23, 23 })]
  [TestCase(4, new[] { 0, 50, 0 }, new[] { 128, 96, 64 }, new[] { 160, 100, 40 })]
  [TestCase(4, new[] { 120, 0, 0 }, new[] { 200, 0, 0 }, new[] { 0, 200, 0 })]
  [TestCase(4, new[] { 0, 100, 0 }, new[] { 90, 90, 90 }, new[] { 90, 90, 90 })]
  [TestCase(5, new[] { 0, -100, 0, 0, 0, 0, 0, 0, 0, 0 }, new[] { 96, 96, 96 }, new[] { 0, 96, 96 })]
  [TestCase(5, new[] { 0, 0, 0, 0, 100, 0, 0, 0, 0, 0 }, new[] { 128, 128, 128 }, new[] { 172, 128, 128 })]
  [TestCase(5, new[] { 1, 0, 0, 0, 50, 0, 0, 0, 0, 0 }, new[] { 128, 128, 128 }, new[] { 146, 118, 118 })]
  [TestCase(5, new[] { 1, -50, 0, 0, 0, 0, 0, 0, 0, 0 }, new[] { 128, 128, 128 }, new[] { 97, 128, 128 })]
  [TestCase(5, new[] { 1, 0, 0, 0, 0, 0, 0, 50, 0, 0 }, new[] { 128, 128, 128 }, new[] { 159, 128, 128 })]
  [TestCase(5, new[] { 1, 50, 0, 0, 0, 0, 0, 0, 0, 0 }, new[] { 128, 128, 128 }, new[] { 128, 97, 97 })]
  [TestCase(6, new int[0], new[] { 0, 100, 255 }, new[] { 255, 155, 0 })]
  [TestCase(7, new[] { 4 }, new[] { 63, 64, 255 }, new[] { 0, 85, 255 })]
  [TestCase(8, new[] { 128 }, new[] { 128, 128, 128 }, new[] { 255, 255, 255 })]
  [TestCase(8, new[] { 129 }, new[] { 128, 128, 128 }, new[] { 0, 0, 0 })]
  [Category("Unit")]
  public void ACorrection_ChangesColoursAsTheApplicationDoes(int kind, int[] settings, int[] color, int[] expected) {
    var result = new ClipStudioCorrection(ClipStudioBuilder.Correction((uint)kind, settings)).Apply(new(color[0], color[1], color[2]));

    var difference = Vector3.Abs(result - new Vector3(expected[0], expected[1], expected[2]));
    Assert.That(Math.Max(difference.X, Math.Max(difference.Y, difference.Z)), Is.LessThanOrEqualTo(1.5f), result.ToString());
  }

  [Test]
  [Category("Unit")]
  public void AToneCurve_IsThatOfTheChannel_ThenTheOneOfAll() {
    // For all channels a parabola, for red a line that starts at a quarter.
    (int X, int Y)[][] curves = [[(0, 0), (0x8000, 0x4000), (0xFFFF, 0xFFFF)], [(0, 0x4000), (0xFFFF, 0xFFFF)], [(0, 0), (0xFFFF, 0xFFFF)], [(0, 0), (0xFFFF, 0xFFFF)]];
    byte[] data = [
      .. ClipStudioBuilder.Numbers(3, 4 * 130),
      .. curves.SelectMany(static curve => new[] { curve.Length }.Concat(curve.SelectMany(static p => new[] { p.X, p.Y })).Concat(new int[64 - 2 * curve.Length])).SelectMany(static v => new[] { (byte)(v >> 8), (byte)v })
    ];
    var result = new ClipStudioCorrection(data).Apply(new(0, 128, 255));

    Assert.That((double)result.X, Is.EqualTo(40).Within(1));
    Assert.That((double)result.Y, Is.EqualTo(96).Within(1));
    Assert.That((double)result.Z, Is.EqualTo(255).Within(1));
  }

  [Test]
  [Category("Unit")]
  public void Levels_StretchWhatIsBetweenBlackAndWhite() {
    int[] none = [0, 0x8000, 0xFFFF, 0, 0xFFFF], all = [0x3333, 0x8000, 0xCCCC, 0, 0xFFFF];
    byte[] data = [.. ClipStudioBuilder.Numbers(2, 40), .. new[] { all, none, none, none }.SelectMany(static s => s).SelectMany(static v => new[] { (byte)(v >> 8), (byte)v })];
    var result = new ClipStudioCorrection(data).Apply(new(51, 127.5f, 204));

    Assert.That((double)result.X, Is.EqualTo(0).Within(0.5));
    Assert.That((double)result.Y, Is.EqualTo(127.5).Within(1));
    Assert.That((double)result.Z, Is.EqualTo(255).Within(0.5));
  }

  [TestCase(0, 13)]
  [TestCase(3, 55)]
  [Category("Unit")]
  public void AGradientMapThatMixesByPerception_IsNearToThatOfTheApplication(int brightening, int expected) {
    // From black to white; the measured values are those of the middle.
    var data = ClipStudioBuilder.Numbers(9, 84, 80, 24, 28, 2, 16, 1, (uint)brightening, 0, 0, 0, 0xFFFFFFFF, 0, 0, 0, 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF, 0, 0x8000, 0);

    Assert.That((double)new ClipStudioCorrection(data).Apply(new(127.5f)).X, Is.EqualTo(expected).Within(4));
  }

  private static byte[] _Flat(ClipStudioBuilder builder, params long[] layers) => ClipStudioReader.FromBytes(builder.Build(layers)).Flatten().PixelData;

  private static long _Colored(ClipStudioBuilder builder, int width, int height, byte[] pixels, params (string, object?)[] values)
    => builder.Layer([("LayerRenderMipmap", builder.Mipmap(builder.Color(width, height, pixels))), .. values]);

  [Test]
  [Category("Unit")]
  public void HiddenLayers_AreLeftOut_WithWhatIsClippedToThem() {
    var builder = new ClipStudioBuilder(1, 1);
    var result = _Flat(builder,
      _Colored(builder, 1, 1, [10, 20, 30, 255]),
      _Colored(builder, 1, 1, [9, 9, 9, 255], ("LayerVisibility", 0L)),
      _Colored(builder, 1, 1, [8, 8, 8, 255], ("LayerClip", 1L)));

    Assert.That(result, Is.EqualTo(new byte[] { 10, 20, 30, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void AClippedLayer_LeavesTheOpacityBelowItAsItIs() {
    var builder = new ClipStudioBuilder(2, 1);
    var result = _Flat(builder, _Colored(builder, 2, 1, [0, 0, 0, 0, 0, 100, 0, 100]), _Colored(builder, 2, 1, [255, 0, 0, 255, 255, 0, 0, 255], ("LayerClip", 1L)));

    Assert.That(result, Is.EqualTo(new byte[] { 0, 0, 0, 0, 255, 0, 0, 100 }));
  }

  [Test]
  [Category("Unit")]
  public void TheOpacityOfAFolder_CountsForAllInItAsOne() {
    var builder = new ClipStudioBuilder(1, 1);
    var folder = builder.Folder([_Colored(builder, 1, 1, [0, 200, 0, 255]), _Colored(builder, 1, 1, [200, 0, 0, 255])], ("LayerOpacity", 128L));

    Assert.That(_Flat(builder, _Colored(builder, 1, 1, [0, 0, 100, 255]), folder), Is.EqualTo(new byte[] { 100, 0, 50, 255 }));
  }

  [TestCase(0L, 100)]
  [TestCase(30L, 39)]
  [Category("Unit")]
  public void WhatIsInAFolder_MixesWithTheGroundOnlyIfTheFolderLetsItThrough(long mode, int expected) {
    var builder = new ClipStudioBuilder(1, 1);
    var folder = builder.Folder([_Colored(builder, 1, 1, [100, 100, 100, 255], ("LayerComposite", 2L))], ("LayerComposite", mode));

    Assert.That(_Flat(builder, _Colored(builder, 1, 1, [100, 100, 100, 255]), folder), Is.EqualTo(new[] { (byte)expected, (byte)expected, (byte)expected, (byte)255 }));
  }

  [Test]
  [Category("Unit")]
  public void AMask_HidesInItsPlace_AndHasOneValueBeyondItsEdges() {
    var builder = new ClipStudioBuilder(3, 1);
    byte[] white = [255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255];
    var mask = builder.Mipmap(builder.Mask(1, 1, 255, 51));
    var result = _Flat(builder, _Colored(builder, 3, 1, white, ("LayerVisibility", 3L), ("LayerLayerMaskMipmap", mask), ("LayerMaskOffsetX", 2L), ("LayerMaskOffscrOffsetX", -1L)));
    var unused = _Flat(builder = new(3, 1), _Colored(builder, 3, 1, white, ("LayerLayerMaskMipmap", builder.Mipmap(builder.Mask(1, 1, 0, 0)))));

    Assert.That(new[] { result[3], result[7], result[11] }, Is.EqualTo(new byte[] { 255, 51, 255 }));
    Assert.That(unused, Is.EqualTo(white));
  }

  [Test]
  [Category("Unit")]
  public void ALayer_StandsWhereItWasMoved_AcrossTheSquares() {
    var builder = new ClipStudioBuilder(600, 300);
    var pixels = new byte[4 * 300 * 280];
    for (var i = 0; i < 300 * 280; ++i)
      (pixels[4 * i], pixels[4 * i + 1], pixels[4 * i + 3]) = ((byte)(i % 300), (byte)(i / 300), 255);
    var result = _Flat(builder, _Colored(builder, 300, 280, pixels, ("LayerOffsetX", 200L), ("LayerRenderOffscrOffsetX", -10L), ("LayerOffsetY", 7L)));

    var wrong = Enumerable.Range(0, 600 * 300).Count(i => {
      var (x, y) = (i % 600 - 190, i / 600 - 7);
      var expected = x is >= 0 and < 300 && y is >= 0 and < 280 ? ((byte)x, (byte)y, (byte)255) : ((byte)0, (byte)0, (byte)0);
      return (result[4 * i], result[4 * i + 1], result[4 * i + 3]) != expected;
    });
    Assert.That(wrong, Is.Zero);
  }

  [Test]
  [Category("Unit")]
  public void GrayAndBlackAndWhiteLayers_AreRead() {
    var builder = new ClipStudioBuilder(3, 1);
    var gray = _Flat(builder, builder.Layer(("LayerRenderMipmap", builder.Mipmap(builder.Gray(3, 1, 10, 255, 20, 128, 0, 0)))));
    builder = new(3, 1);
    var two = _Flat(builder, builder.Layer(("LayerRenderMipmap", builder.Mipmap(builder.Monochrome(3, 1, 0, 1, 2)))));

    Assert.That(gray, Is.EqualTo(new byte[] { 10, 10, 10, 255, 20, 20, 20, 128, 0, 0, 0, 0 }));
    Assert.That(two, Is.EqualTo(new byte[] { 0, 0, 0, 255, 255, 255, 255, 255, 0, 0, 0, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void ALayerInTwoColours_IsMixedByItsBrightness() {
    var builder = new ClipStudioBuilder(3, 1);
    const long FULL = 0xFFFFFFFF;
    var result = _Flat(builder, _Colored(builder, 3, 1, [0, 0, 0, 255, 255, 255, 255, 255, 51, 51, 51, 100],
      ("DrawColorEnable", 1L), ("DrawColorMainRed", FULL), ("DrawColorMainGreen", 0L), ("DrawColorMainBlue", 0L), ("DrawColorSubRed", 0L), ("DrawColorSubGreen", 0L), ("DrawColorSubBlue", FULL)));

    Assert.That(result, Is.EqualTo(new byte[] { 255, 0, 0, 255, 0, 0, 255, 255, 204, 0, 51, 100 }));
  }

  [Test]
  [Category("Unit")]
  public void ThePaper_HasItsColour_NotItsPixels() {
    var builder = new ClipStudioBuilder(1, 1);
    var white = _Flat(builder, _Colored(builder, 1, 1, [0, 0, 0, 255], ("LayerType", 1584L)));
    builder = new(1, 1);
    var colored = _Flat(builder, builder.Layer(("LayerType", 1584L), ("DrawColorEnable", 1L), ("DrawColorMainRed", 0x12121212L), ("DrawColorMainGreen", 0x34343434L), ("DrawColorMainBlue", 0xF6F6F6F6L)));

    Assert.That(white, Is.EqualTo(new byte[] { 255, 255, 255, 255 }));
    Assert.That(colored, Is.EqualTo(new byte[] { 0x12, 0x34, 0xF6, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void ACorrection_ChangesWhatIsBelow_AsFarAsItShows() {
    var builder = new ClipStudioBuilder(1, 1);
    var result = _Flat(builder, _Colored(builder, 1, 1, [100, 0, 255, 200]), builder.Layer(("LayerType", 4098L), ("LayerOpacity", 128L), ("FilterLayerInfo", ClipStudioBuilder.Correction(6))));

    Assert.That(result, Is.EqualTo(new byte[] { 128, 128, 128, 200 }));
  }

  [Test]
  [Category("Unit")]
  public void AGradient_FadesInAnSCurve_AndKeepsTheColourOfWhatCanBeSeen() {
    var builder = new ClipStudioBuilder(120, 1);
    var result = _Flat(builder, builder.Layer(("LayerType", 2L), ("LayerOffsetX", 10L), ("GradationFillInfo", ClipStudioBuilder.Gradient(0, false, false, 0x204060FF, 0xFFFFFF00, 0, 0, 100, 0))));

    Assert.Multiple(() => {
      Assert.That(result[..4], Is.EqualTo(new byte[] { 0x20, 0x40, 0x60, 255 }));
      Assert.That(result[(4 * 60)..(4 * 60 + 3)], Is.EqualTo(new byte[] { 0x20, 0x40, 0x60 }));
      Assert.That(result[4 * 60 + 3], Is.EqualTo(128).Within(3));
      Assert.That(result[4 * 35 + 3], Is.EqualTo(255 * (1 - 0.178)).Within(3));
      Assert.That(result[4 * 115 + 3], Is.Zero);
    });
  }

  // Ten pixels from black to white, then ten more.
  [TestCase(0u, 255, 255)]
  [TestCase(1u, 1, 254)]
  [TestCase(2u, 254, 1)]
  [TestCase(3u, -1, -1)]
  [Category("Unit")]
  public void BehindItsEnd_AGradientGoesOnAsItIsTold(uint beyond, int first, int last) {
    var builder = new ClipStudioBuilder(20, 1);
    var result = _Flat(builder, builder.Layer(("LayerType", 2L), ("GradationFillInfo", ClipStudioBuilder.Gradient(beyond, false, false, 0x000000FF, 0xFFFFFFFF, 0, 0, 10, 0))));

    Assert.That(result[4 * 10 + 3], Is.EqualTo(first < 0 ? 0 : 255));
    if (first >= 0) {
      Assert.That(result[4 * 10], Is.EqualTo(first).Within(6));
      Assert.That(result[4 * 19], Is.EqualTo(last).Within(6));
    }
  }

  [Test]
  [Category("Unit")]
  public void AFilledLayer_HasOneColour_AndACircularGradientStartsInItsMiddle() {
    var builder = new ClipStudioBuilder(3, 1);
    var filled = _Flat(builder, builder.Layer(("LayerType", 2L), ("GradationFillInfo", ClipStudioBuilder.Gradient(3, false, true, 0x102030FF, 0, 0, 0, 1, 0))));
    builder = new(21, 21);
    var circle = _Flat(builder, builder.Layer(("LayerType", 2L), ("GradationFillInfo", ClipStudioBuilder.Gradient(0, true, false, 0x000000FF, 0xFFFFFFFF, 10.5, 10.5, 20.5, 10.5))));

    Assert.That(filled, Is.EqualTo(Enumerable.Repeat(new byte[] { 0x10, 0x20, 0x30, 255 }, 3).SelectMany(static p => p)));
    Assert.That(new[] { circle[4 * (10 * 21 + 10)], circle[4 * (10 * 21 + 20)], circle[4 * 10], circle[0] }, Is.EqualTo(new byte[] { 0, 255, 255, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void ABorder_IsFullUpToItsWidth_AndFadesWithinOnePixel() {
    var builder = new ClipStudioBuilder(9, 9);
    byte[] body = [.. ClipStudioBuilder.Numbers(2), .. ClipStudioBuilder.Name("EffectEdge"), .. ClipStudioBuilder.Numbers(1), .. ClipStudioBuilder.Reals(1.75), .. ClipStudioBuilder.Numbers(0xFFFFFFFF, 0, 0)];
    var result = _Flat(builder, _Colored(builder, 1, 1, [0, 0, 255, 255], ("LayerOffsetX", 4L), ("LayerOffsetY", 4L), ("LayerEffectAttached", 1L), ("LayerEffectInfo", (byte[])[.. ClipStudioBuilder.Numbers((uint)body.Length + 4), .. body])));

    Assert.Multiple(() => {
      Assert.That(_At(4, 4), Is.EqualTo((0, 0, 255, 255)));
      Assert.That(_At(5, 4), Is.EqualTo((255, 0, 0, 255)));
      Assert.That(_At(6, 5), Is.EqualTo((255, 0, 0, 255)));
      Assert.That(_At(7, 4), Is.EqualTo((255, 0, 0, 64)));
      Assert.That(_At(6, 6), Is.EqualTo((255, 0, 0, 108)));
      Assert.That(_At(8, 4), Is.EqualTo((0, 0, 0, 0)));
    });

    (int, int, int, int) _At(int x, int y) => (result[4 * (9 * y + x)], result[4 * (9 * y + x) + 1], result[4 * (9 * y + x) + 2], result[4 * (9 * y + x) + 3]);
  }

  /// <summary>Settings of a text: where its picture stands, and which it is.</summary>
  private static byte[] _Text(int x, int y, long picture) => [.. new[] { 42, 16, x, y, x + 2, y + 1, 50, 4, (int)picture }.SelectMany(BitConverter.GetBytes)];

  [Test]
  [Category("Unit")]
  public void Texts_AreDrawnFromThePicturesTheApplicationMadeOfThem() {
    var builder = new ClipStudioBuilder(4, 1);
    var (one, two) = (_Text(1, 0, builder.Color(1, 1, 1, 2, 3, 255)), _Text(3, 0, builder.Color(1, 1, 4, 5, 6, 255)));
    var layer = builder.Layer(("LayerType", 0L), ("LayerOffsetX", -1L), ("TextLayerString", "Ein"u8.ToArray()), ("TextLayerAttributes", one),
      ("TextLayerStringArray", (byte[])[.. BitConverter.GetBytes(4), .. "Zwei"u8]), ("TextLayerAttributesArray", (byte[])[.. BitConverter.GetBytes(two.Length), .. two]));
    var file = ClipStudioReader.FromBytes(builder.Build(layer));

    Assert.Multiple(() => {
      Assert.That(file.Layers[0].Kind, Is.EqualTo(ClipStudioLayerKind.Text));
      Assert.That(file.Layers[0].Text, Is.EqualTo("Ein\nZwei"));
      Assert.That(file.UndrawnLayers, Is.Empty);
      Assert.That(file.Flatten().PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 255, 0, 0, 0, 0, 4, 5, 6, 255, 0, 0, 0, 0 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void APictureThatWasPutIn_IsDrawnWhereItsCornersLie() {
    // Two by one pixels, a quarter turn to the right and twice as large.
    var builder = new ClipStudioBuilder(4, 5);
    byte[] placement = [.. new byte[32], .. ClipStudioBuilder.Numbers(2, 1), .. new byte[80], .. ClipStudioBuilder.Reals(3, 1, 3, 5, 1, 1, 1, 5)];
    var result = _Flat(builder, builder.Layer(("LayerType", 0L), ("ResizableOriginalMipmap", builder.Mipmap(builder.Color(2, 1, 255, 0, 0, 255, 0, 0, 255, 255))), ("ResizableImageInfo", placement)));

    Assert.Multiple(() => {
      Assert.That(Enumerable.Range(0, 20).Where(i => result[4 * i + 3] > 0), Is.EqualTo(new[] { 5, 6, 9, 10, 13, 14, 17, 18 }));
      Assert.That(result[(4 * 5)..(4 * 5 + 4)], Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
      Assert.That(result[(4 * 18)..(4 * 18 + 4)], Is.EqualTo(new byte[] { 0, 0, 255, 255 }));
      Assert.That(result[4 * 9], Is.EqualTo(191).Within(1));
    });
  }

  [Test]
  [Category("Unit")]
  public void WhereSomethingCannotBeDrawn_TheSmallPictureOfTheApplicationIsShown() {
    var builder = new ClipStudioBuilder(4, 4, dpi: 200);
    var lines = builder.Layer(("LayerType", 0L), ("LayerName", "Lines"), ("VectorNormalStrokeIndex", 1L));
    builder.Row("VectorObjectList", ("LayerId", lines));
    var small = new RawImage { Width = 2, Height = 2, Format = PixelFormat.Rgba32, PixelData = [1, 2, 3, 255, 4, 5, 6, 255, 7, 8, 9, 255, 10, 11, 12, 255] };
    builder.Row("CanvasPreview", ("ImageData", FileFormat.Png.PngWriter.ToBytes(FileFormat.Png.PngFile.FromRawImage(small))));
    var file = ClipStudioReader.FromBytes(builder.Build(lines));
    var picture = ClipStudioFile.ToRawImage(file);

    Assert.Multiple(() => {
      Assert.That(file.UndrawnLayers.Select(static l => (l.Name, l.Kind)), Is.EqualTo(new[] { ("Lines", ClipStudioLayerKind.Vector) }));
      Assert.That((file.CanvasWidth, file.Width, picture.Width), Is.EqualTo((4, 2, 2)));
      Assert.That(picture.PixelData, Is.EqualTo(small.PixelData));
      Assert.That(picture.Metadata?.DpiX, Is.EqualTo(100));
      Assert.That(file.Flatten().Width, Is.EqualTo(4));
    });
  }

  [TestCase(1L, 2.54, 1.27)]
  [TestCase(2L, 25.4, 12.7)]
  [TestCase(3L, 1, 0.5)]
  [TestCase(5L, 72, 36)]
  [TestCase(0L, 100, 50)]
  [Category("Unit")]
  public void ACanvas_IsMeasuredInItsUnit(long unit, double width, double height) {
    var file = ClipStudioReader.FromBytes(new ClipStudioBuilder(width, height, unit, 100).Build());

    Assert.That((file.Width, file.Height), Is.EqualTo((100, 50)));
  }

  [Test]
  [Category("Unit")]
  public void DamagedDocuments_AreReadOrRefused() {
    var data = _Fixture("layers.clip");
    var random = new Random(1041);
    var database = data.AsSpan().IndexOf("SQLite format 3"u8);
    for (var i = 0; i < 300; ++i) {
      var copy = (byte[])data.Clone();
      for (var j = random.Next(1, 8); j > 0; --j)
        copy[random.Next(3) == 0 ? random.Next(copy.Length) : random.Next(database, copy.Length)] = (byte)random.Next(256);
      if (i % 5 == 0)
        copy = copy[..random.Next(copy.Length)];

      try {
        var file = ClipStudioReader.FromBytes(copy);
        _ = ClipStudioFile.ToRawImage(file);
        if (file.CanvasWidth * (long)file.CanvasHeight < 1 << 20)
          _ = file.Flatten();
      } catch (InvalidDataException) { }
    }
  }

  [Test]
  [Category("Unit")]
  public void WhatIsNoDocument_IsRefused() {
    var builder = new ClipStudioBuilder(1, 1);
    var loop = builder.Layer(("LayerNextIndex", 2L));

    Assert.Multiple(() => {
      Assert.That(() => ClipStudioReader.FromBytes(null!), Throws.ArgumentNullException);
      Assert.That(() => ClipStudioReader.FromBytes([]), Throws.TypeOf<InvalidDataException>());
      Assert.That(() => ClipStudioReader.FromBytes("CSFCHUNK"u8.ToArray()), Throws.TypeOf<InvalidDataException>());
      Assert.That(() => ClipStudioReader.FromBytes(builder.Build(loop)), Throws.TypeOf<InvalidDataException>());
      Assert.That(() => ClipStudioReader.FromBytes(new ClipStudioBuilder(200_000, 200_000).Build()), Throws.TypeOf<InvalidDataException>());
      Assert.That(ClipStudioFile.ReadImageInfo(_Fixture("layers.clip").AsSpan(0, 1000)), Is.Null);
    });
  }
}
