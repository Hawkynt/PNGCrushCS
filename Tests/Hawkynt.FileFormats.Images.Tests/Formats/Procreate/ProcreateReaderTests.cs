using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using FileFormat.Core;
using NUnit.Framework;

namespace FileFormat.Procreate.Tests;

[TestFixture]
public sealed class ProcreateReaderTests {

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "ProcreateFixtures", name));

  private static byte[] _Mask => _Fixture("Mask_Test_File.procreate");

  /// <summary>The greatest difference of two pictures in premultiplied colours, which is what the files hold.</summary>
  private static int _Difference(RawImage one, RawImage other, out int beyondTwo) {
    Assert.That((one.Width, one.Height), Is.EqualTo((other.Width, other.Height)));
    var (a, b) = (one.PixelData, other.PixelData);
    var most = beyondTwo = 0;
    for (var i = 0; i < a.Length; i += 4) {
      var difference = Math.Abs(a[i + 3] - b[i + 3]);
      for (var c = 0; c < 3; ++c)
        difference = Math.Max(difference, Math.Abs((a[i + c] * a[i + 3] + 127) / 255 - (b[i + c] * b[i + 3] + 127) / 255));
      most = Math.Max(most, difference);
      if (difference > 2)
        ++beyondTwo;
    }

    return most;
  }

  /// <summary>The mean difference to the small picture the application made, looked up at the middle of each of its dots.</summary>
  private static double _DifferenceToThumbnail(RawImage picture, RawImage thumbnail) {
    var small = thumbnail.ToRgba32();
    long sum = 0;
    for (var y = 0; y < thumbnail.Height; ++y)
      for (var x = 0; x < thumbnail.Width; ++x) {
        var from = ((2 * y + 1) * picture.Height / (2 * thumbnail.Height) * picture.Width + (2 * x + 1) * picture.Width / (2 * thumbnail.Width)) * 4;
        var at = (y * thumbnail.Width + x) * 4;
        sum += Math.Abs(picture.PixelData[from + 3] - small[at + 3]);
        for (var c = 0; c < 3; ++c)
          sum += Math.Abs(picture.PixelData[from + c] * picture.PixelData[from + 3] / 255 - small[at + c] * small[at + 3] / 255);
      }

    return sum / (4d * thumbnail.Width * thumbnail.Height);
  }

  [Test]
  [Category("Unit")]
  public void ADocument_TellsOfItself() {
    var file = ProcreateReader.FromBytes(_Mask);

    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height), Is.EqualTo((2048, 2048)));
      Assert.That(file.Name, Is.EqualTo("Mask Test File"));
      Assert.That(file.Author, Is.Null);
      Assert.That(file.Dpi, Is.EqualTo(300));
      Assert.That(file.TileSize, Is.EqualTo(256));
      Assert.That(file.Orientation, Is.EqualTo(ProcreateOrientation.Left));
      Assert.That(file.IsBackgroundHidden, Is.False);
      Assert.That(file.Layers, Has.Count.EqualTo(1));
      Assert.That(file.Layers[0].Name, Is.EqualTo("Layer 1"));
      Assert.That(file.Layers[0].Mask?.Name, Is.EqualTo("Layer Mask"));
      Assert.That(ProcreateFile.ToRawImage(file).Metadata?.IccProfileName, Is.EqualTo("Display P3"));
      Assert.That(ProcreateFile.ToRawImage(file).Metadata?.IccProfile, Has.Length.EqualTo(536));
    });
  }

  [Test]
  [Category("Unit")]
  public void ThePicture_StandsLikeTheSmallOneOfTheApplication() {
    var file = ProcreateReader.FromBytes(_Mask);

    Assert.That(_DifferenceToThumbnail(ProcreateFile.ToRawImage(file), file.Thumbnail!), Is.LessThan(0.3));
  }

  [Test]
  [Category("Unit")]
  public void TheLayersLaidOverEachOther_AreThePictureOfTheApplication() {
    var file = ProcreateReader.FromBytes(_Mask);

    Assert.That(_Difference(file.Flatten(), ProcreateFile.ToRawImage(file), out _), Is.LessThanOrEqualTo(1));
  }

  /// <summary>Real documents that are too large to be kept here; see the README beside the fixtures.</summary>
  [TestCase("Reference_Blend_File.procreate", 6)]
  [TestCase("Reference_Blend_File 2.procreate", 6)]
  [TestCase("reference.procreate", 6)]
  [TestCase("Deer.procreate", 0)]
  [Category("Integration")]
  public void LargeDocuments_AreAsTheApplicationFlattenedThem(string name, int ties) {
    var path = Path.Combine(Environment.GetEnvironmentVariable("PROCREATE_SAMPLES") ?? string.Empty, name);
    if (!File.Exists(path))
      Assert.Ignore("PROCREATE_SAMPLES does not name the folder of the samples.");

    var file = ProcreateReader.FromFile(new(path));
    var picture = ProcreateFile.ToRawImage(file);
    _ = _Difference(file.Flatten(), picture, out var beyondTwo);
    Assert.Multiple(() => {
      Assert.That(beyondTwo, Is.LessThanOrEqualTo(ties));
      Assert.That(_DifferenceToThumbnail(picture, file.Thumbnail!), Is.LessThan(2));
    });
  }

  /// <summary>Pixels of two layers and what Procreate made of them.</summary>
  [Test]
  [Category("Unit")]
  public void EveryBlendMode_MixesAsTheApplicationDoes() {
    var rows = File.ReadAllLines(Path.Combine(TestContext.CurrentContext.TestDirectory, "ProcreateFixtures", "BlendSamples.tsv")).Select(line => line.Split('\t')).ToArray();
    Assert.That(rows.Select(row => row[0].Split(' ')[0]).Distinct().Count(), Is.EqualTo(Enum.GetValues<ProcreateBlendMode>().Length));

    Assert.Multiple(() => {
      foreach (var row in rows) {
        var kind = row[0].Split(' ');
        var mode = (ProcreateBlendMode)int.Parse(kind[0], CultureInfo.InvariantCulture);
        var mixed = (kind.Length > 1 ? ProcreateBlending.MixClipped(mode, Read(row[1]), Read(row[2])) : ProcreateBlending.Mix(mode, Read(row[1]), Read(row[2]))) * 255;
        var difference = Vector4.Abs(new Vector4(MathF.Round(mixed.X), MathF.Round(mixed.Y), MathF.Round(mixed.Z), MathF.Round(mixed.W)) - Read(row[3]) * 255);
        Assert.That(Math.Max(Math.Max(difference.X, difference.Y), Math.Max(difference.Z, difference.W)), Is.LessThan(2.01f), string.Join(' ', row));
      }
    });

    static Vector4 Read(string text) {
      var bytes = Convert.FromHexString(text);
      return new Vector4(bytes[0], bytes[1], bytes[2], bytes[3]) / 255;
    }
  }

  // Two by three dots: the first row of a canvas is its lowest.
  private static readonly byte[] _Six = [.. new byte[] { 5, 6, 3, 4, 1, 2 }.SelectMany(static v => new byte[] { v, v, v, 255 })];

  [TestCase(1, false, false, 2, "123456")]
  [TestCase(2, false, false, 2, "654321")]
  [TestCase(3, false, false, 3, "246135")]
  [TestCase(4, false, false, 3, "531642")]
  [TestCase(1, true, false, 2, "214365")]
  [TestCase(1, false, true, 2, "563412")]
  [Category("Unit")]
  public void ACanvas_IsTurnedAndMirrored(int orientation, bool horizontally, bool vertically, int width, string expected) {
    var builder = new ProcreateBuilder(2, 3);
    builder.Root["orientation"] = orientation;
    builder.Root["flippedHorizontally"] = horizontally;
    builder.Root["flippedVertically"] = vertically;
    var picture = ProcreateFile.ToRawImage(ProcreateReader.FromBytes(builder.Build(builder.Layer(_Six))));

    Assert.That(picture.Width, Is.EqualTo(width));
    Assert.That(string.Concat(Enumerable.Range(0, 6).Select(i => picture.PixelData[i * 4])), Is.EqualTo(expected));
  }

  private static byte[] _Flat(ProcreateBuilder builder, params PropertyListUid[] layers) => ProcreateReader.FromBytes(builder.Build(layers)).Flatten().PixelData;

  [Test]
  [Category("Unit")]
  public void HiddenLayers_AreLeftOut() {
    var builder = new ProcreateBuilder(1, 1);

    Assert.That(_Flat(builder, builder.Layer([9, 9, 9, 255], ("hidden", true)), builder.Layer([10, 20, 30, 255])), Is.EqualTo(new byte[] { 10, 20, 30, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void AMask_HidesWhereItIsDark_AndNothingWhereItHasNoTile() {
    var builder = new ProcreateBuilder(1, 1);
    var dark = _Flat(builder, builder.Layer([10, 20, 30, 255], ("mask", builder.Layer([0]))));
    builder = new(1, 1);
    var missing = _Flat(builder, builder.Layer([10, 20, 30, 255], ("mask", builder.Layer(null))));

    Assert.Multiple(() => {
      Assert.That(dark, Is.EqualTo(new byte[4]));
      Assert.That(missing, Is.EqualTo(new byte[] { 10, 20, 30, 255 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void AClippedLayer_LeavesTheOpacityBelowItAsItIs() {
    var builder = new ProcreateBuilder(2, 1);
    var result = _Flat(builder, builder.Layer([255, 0, 0, 255, 255, 0, 0, 255], ("clipped", true)), builder.Layer([0, 0, 0, 0, 0, 100, 0, 100]));

    Assert.That(result, Is.EqualTo(new byte[] { 0, 0, 0, 0, 255, 0, 0, 100 }));
  }

  [Test]
  [Category("Unit")]
  public void TheOpacityOfAGroup_CountsForAllInItAsOne() {
    var builder = new ProcreateBuilder(1, 1);
    var result = _Flat(builder, builder.Group(0.5, builder.Layer([200, 0, 0, 255]), builder.Layer([0, 200, 0, 255])), builder.Layer([0, 0, 100, 255]));

    Assert.That(result, Is.EqualTo(new byte[] { 100, 0, 50, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void TheGround_ShowsUnlessItIsHidden() {
    var builder = new ProcreateBuilder(1, 1);
    builder.Root["backgroundHidden"] = false;
    builder.Root["backgroundColor"] = builder.Add(new float[] { 1, 0, 0.2f, 1 }.SelectMany(BitConverter.GetBytes).ToArray());

    Assert.That(ProcreateFile.ToRawImage(ProcreateReader.FromBytes(builder.Build())).PixelData, Is.EqualTo(new byte[] { 255, 0, 51, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void AnUnknownBlendMode_IsNamed_ButThePictureOfTheApplicationIsShown() {
    var builder = new ProcreateBuilder(1, 1);
    builder.Root["composite"] = builder.Layer([1, 2, 3, 255]);
    var file = ProcreateReader.FromBytes(builder.Build(builder.Layer([9, 9, 9, 255], ("blend", 77))));

    Assert.Multiple(() => {
      Assert.That(ProcreateFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 255 }));
      Assert.That(() => file.Flatten(), Throws.TypeOf<NotSupportedException>().With.Message.Contains("77"));
    });
  }

  [Test]
  [Category("Unit")]
  public void ANewerNameOfTheBlendMode_GoesBeforeTheOlder() {
    var builder = new ProcreateBuilder(1, 1);
    var file = ProcreateReader.FromBytes(builder.Build(builder.Layer(null, ("blend", 0), ("extendedBlend", 26)), builder.Layer(null, ("blend", 1), ("extendedBlend2", 99))));

    Assert.That(file.Layers.Select(layer => layer.BlendMode), Is.EqualTo(new[] { ProcreateBlendMode.Divide, ProcreateBlendMode.Multiply }));
  }

  [Test]
  [Category("Unit")]
  public void ALayer_CanBeDrawnAlone() {
    var builder = new ProcreateBuilder(1, 1);
    var file = ProcreateReader.FromBytes(builder.Build(builder.Group(0.5, builder.Layer([50, 0, 0, 100], ("opacity", 0.1)))));

    Assert.That(file.Draw(file.Layers[0].Children[0]).PixelData, Is.EqualTo(new byte[] { 128, 0, 0, 100 }));
  }

  [Test]
  [Category("Unit")]
  public void TilesOfTheWrongSizeOrPlace_AreRefused() {
    var shorter = new ProcreateBuilder(2, 2);
    var file = ProcreateReader.FromBytes(shorter.Build(shorter.Layer([1, 2, 3, 255])));
    Assert.That(() => ProcreateFile.ToRawImage(file), Throws.TypeOf<InvalidDataException>());

    var outside = new ProcreateBuilder(1, 1);
    var layer = outside.Layer([1, 2, 3, 255]);
    outside.Part("00000000-0000-4000-8000-000000000000/7~0.lz4", ProcreateBuilder.RawBlocks([1, 2, 3, 255]));
    file = ProcreateReader.FromBytes(outside.Build(layer));
    Assert.That(() => ProcreateFile.ToRawImage(file), Throws.TypeOf<InvalidDataException>().With.Message.Contains("outside"));
  }

  [TestCase("{0, 5}")]
  [TestCase("{-3, 5}")]
  [TestCase("{NaN, 5}")]
  [TestCase("{100000, 100000}")]
  [TestCase("{8000, 8000}")]
  [TestCase("large")]
  [Category("Unit")]
  public void ACanvasThatCannotBe_IsRefused(string size) {
    var builder = new ProcreateBuilder(1, 1) { Size = size };

    Assert.That(() => ProcreateReader.FromBytes(builder.Build()), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void AGroupInsideItself_IsRefused() {
    var builder = new ProcreateBuilder(1, 1);
    var members = new object[1];
    var group = builder.Add(new Dictionary<string, object> {
      ["$class"] = builder.Add(new Dictionary<string, object> { ["$classname"] = "SilicaGroup" }),
      ["children"] = builder.Add(new Dictionary<string, object> { ["NS.objects"] = members })
    });
    members[0] = group;

    Assert.That(() => ProcreateReader.FromBytes(builder.Build(group)), Throws.TypeOf<InvalidDataException>().With.Message.Contains("nested"));
  }

  /// <summary>Else a small file could ask for the same large tiles many thousand times.</summary>
  [Test]
  [Category("Unit")]
  public void LayersThatShareTheirPixels_AreRefused() {
    var builder = new ProcreateBuilder(1, 1);
    var layer = builder.Layer([1, 2, 3, 255]);

    Assert.That(() => ProcreateReader.FromBytes(builder.Build(layer, layer)).Flatten(), Throws.TypeOf<InvalidDataException>().With.Message.Contains("share"));
  }

  [Test]
  [Category("Unit")]
  public void ManyGroupsWithNothingInThem_CostNothing() {
    var builder = new ProcreateBuilder(4096, 4096);
    var groups = Enumerable.Range(0, 20000).Select(_ => builder.Group(0.5)).ToArray();
    var watch = System.Diagnostics.Stopwatch.StartNew();
    _ = ProcreateReader.FromBytes(builder.Build(groups)).Flatten();

    Assert.That(watch.Elapsed.TotalSeconds, Is.LessThan(20));
  }

  [Test]
  [Category("Unit")]
  public void OtherPackages_AreRefused() {
    Assert.Multiple(() => {
      Assert.That(() => ProcreateReader.FromBytes([]), Throws.TypeOf<InvalidDataException>());
      Assert.That(() => ProcreateReader.FromBytes("PK\u0003\u0004 and no more"u8.ToArray()), Throws.TypeOf<InvalidDataException>());
      Assert.That(() => ProcreateReader.FromBytes(ProcreateBuilder.Zip(("mimetype", [1]))), Throws.TypeOf<InvalidDataException>().With.Message.Contains("Document.archive"));
      Assert.That(() => ProcreateReader.FromBytes(ProcreateBuilder.Zip(("Document.archive", "<?xml version=\"1.0\"?><plist><dict></dict></plist>"u8.ToArray()))), Throws.TypeOf<InvalidDataException>().With.Message.Contains("XML"));
      Assert.That(() => ProcreateReader.FromFile(new("there-is-none.procreate")), Throws.TypeOf<FileNotFoundException>());
      Assert.That(ProcreateFile.ReadImageInfo([1, 2, 3]), Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void AFile_IsKnownByItsParts() {
    var file = _Mask;
    Assert.Multiple(() => {
      Assert.That(ProcreateReader.HasSignature(file.AsSpan(0, 128)), Is.True);
      Assert.That(ProcreateReader.HasSignature(ProcreateBuilder.Zip(("QuickLook/Thumbnail.png", [1]), ("Document.archive", [2]))), Is.True);
      Assert.That(ProcreateReader.HasSignature(ProcreateBuilder.Zip(("QuickLook/Thumbnail.png", [1]))), Is.False);
      Assert.That(ProcreateReader.HasSignature(ProcreateBuilder.Zip(("notes/0~0.chunk", [1]))), Is.False);
      Assert.That(Hawkynt.FileFormats.Images.FormatRegistry.DetectFromBytes(file).ToString(), Is.EqualTo("Procreate"));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheHeader_TellsWhatThePictureIs()
    => Assert.That(ProcreateFile.ReadImageInfo(_Mask), Is.EqualTo(new ImageInfo(2048, 2048, 32, "Rgba32", "LZ4", 1)));

  [Test]
  [Category("Unit")]
  public void DamagedDocuments_AreReadOrRefused() {
    var random = new Random(1044);
    var builder = new ProcreateBuilder(40, 30);
    var pixels = Enumerable.Range(0, 40 * 30 * 4).Select(static i => (byte)(i % 4 == 3 ? 255 : i / 9)).ToArray();
    var good = builder.Build(builder.Group(0.7, builder.Layer(pixels, ("blend", 15)), builder.Layer(pixels, ("mask", builder.Layer(new byte[1200])))), builder.Layer(pixels));
    for (var i = 0; i < 1500; ++i) {
      var bad = (byte[])good.Clone();
      for (var n = random.Next(1, 6); n > 0; --n)
        bad[random.Next(bad.Length)] = (byte)random.Next(256);
      if (i % 5 == 0)
        bad = bad[..random.Next(bad.Length)];

      try {
        _ = ProcreateFile.ToRawImage(ProcreateReader.FromBytes(bad));
      } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
        // Refused, which is as good.
      }
    }
  }

  /// <summary>Damages the list inside the package too, which the checksums of a package would else guard.</summary>
  [Test]
  [Category("Unit")]
  public void DamagedLists_AreReadOrRefused() {
    var random = new Random(7);
    var document = new ProcreatePackage(_Mask).ReadDocument();
    for (var i = 0; i < 3000; ++i) {
      var bad = (byte[])document.Clone();
      for (var n = random.Next(1, 5); n > 0; --n)
        bad[i % 2 == 0 ? bad.Length - 1 - random.Next(200) : random.Next(bad.Length)] = (byte)random.Next(256);

      try {
        _ = ProcreateDocument.Read(bad);
      } catch (InvalidDataException) {
        // Refused, which is as good.
      }
    }
  }
}
