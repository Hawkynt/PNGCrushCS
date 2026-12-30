using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using FileFormat.Core;
using FileFormat.Png;
using NUnit.Framework;

namespace FileFormat.Sai.Tests;

[TestFixture]
public sealed class SaiReaderTests {

  private static string _Fixture(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "SaiFixtures", name);

  private static byte[] _Pixel(RawImage picture, int x = 0, int y = 0) => picture.PixelData.AsSpan((y * picture.Width + x) * 4, 4).ToArray();

  private static byte[] _Mixed(params SaiBuilderLayer[] layers) => _Pixel(SaiReader.FromBytes(SaiBuilder.Build(1, 1, layers)).Flatten());

  /// <summary>The first two blocks of a real document: a table, and the header it has the checksum of.</summary>
  [Test]
  [Category("Unit")]
  public void TheBeginningOfARealDocument_IsDeciphered() {
    var data = File.ReadAllBytes(_Fixture("Head.bin"));
    var table = MemoryMarshal.Cast<byte, uint>(data.AsSpan(0, 4096)).ToArray();
    var header = MemoryMarshal.Cast<byte, uint>(data.AsSpan(4096)).ToArray();

    SaiCipher.DecryptTable(table, 0);
    SaiCipher.DecryptData(header, table[2]);

    Assert.Multiple(() => {
      Assert.That(table[0], Is.EqualTo(SaiCipher.Checksum(table.AsSpan(1))));
      Assert.That(table[2], Is.EqualTo(SaiCipher.Checksum(header)));
      Assert.That(MemoryMarshal.AsBytes(header.AsSpan(2, 2)).ToArray(), Is.EqualTo("VFS-0001"u8.ToArray()));
      Assert.That(SaiVolume.HasSignature(data), Is.True);
    });

    SaiCipher.EncryptTable(table, 0);
    Assert.That(MemoryMarshal.AsBytes(table.AsSpan()).SequenceEqual(data.AsSpan(0, 4096)), Is.True);
  }

  [TestCase("fa2b98cab5f5d8b073082c4d7c2fe06a")]
  [TestCase("1e0c74931bfaa89afb13f96330669de5")]
  [TestCase("b166145fc90e040f2766c819f50d5482")]
  [Category("Unit")]
  public void SixteenBytes_AreEnoughToKnowARealDocument(string start) {
    var bytes = Convert.FromHexString(start);

    Assert.That(SaiVolume.HasSignature(bytes), Is.True);
    for (var i = 0; i < bytes.Length; ++i) {
      if (i is 0 or 8)
        continue; // Of the two checksums only the lowest bit is known.
      var changed = (byte[])bytes.Clone();
      changed[i] ^= 0x10;
      Assert.That(SaiVolume.HasSignature(changed), Is.False, $"byte {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void ADocument_TellsOfItself() {
    var file = SaiReader.FromBytes(SaiBuilder.Build(70, 40, [
      new(3, "線画") { Opacity = 40, Mode = "mul ", IsOpacityKept = true, Owner = 5 },
      new(9, "Above") { IsClipped = true, IsVisible = false, Owner = 5, Fields = [("texn", [.. "Canvas"u8, 0, 7]), ("texp", [250, 0, 35]), ("peff", [1, 60, 4])] },
      new(5, "Set 1") { Kind = SaiLayerKind.Set, Mode = "pass" },
      new(2, "Top") { Mode = "what" }
    ], resolution: 100 << 16, resolutionUnit: 1));

    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height), Is.EqualTo((70, 40)));
      Assert.That(file.Dpi, Is.EqualTo(254).Within(1e-9));
      Assert.That(file.Layers.Select(static layer => layer.Name), Is.EqualTo(new[] { "Top", "Set 1" }));
      Assert.That(file.Layers[0].BlendMode, Is.EqualTo(SaiBlendMode.Unknown));
      Assert.That((file.Layers[1].Kind, file.Layers[1].BlendMode), Is.EqualTo((SaiLayerKind.Set, SaiBlendMode.PassThrough)));
      Assert.That(file.Layers[1].Children.Select(static layer => layer.Name), Is.EqualTo(new[] { "Above", "線画" }));
      Assert.That(file.Thumbnail, Is.Null);
    });

    var (above, lines) = (file.Layers[1].Children[0], file.Layers[1].Children[1]);
    Assert.Multiple(() => {
      Assert.That((above.Id, above.IsClipped, above.IsVisible, above.Texture, above.TextureScale, above.TextureStrength), Is.EqualTo((9u, true, false, "Canvas", 250, 35)));
      Assert.That((above.HasFringe, above.FringeOpacity, above.FringeWidth), Is.EqualTo((true, 60, 4)));
      Assert.That((lines.Opacity, lines.BlendMode, lines.IsOpacityKept, lines.Texture, lines.HasFringe), Is.EqualTo((40, SaiBlendMode.Multiply, true, (string?)null, false)));
    });
  }

  /// <summary>Pixels from all layers of two real drawings, with the colours of the pictures the application exported.</summary>
  [Test]
  [Category("Unit")]
  public void LayersOfRealDrawings_AreMixedAsTheApplicationDoes() {
    var lines = File.ReadAllLines(_Fixture("LayerStacks.tsv")).Select(static line => line.Split('\t')).ToArray();
    var starts = Enumerable.Range(0, lines.Length).Where(i => lines[i][0] == "document").Append(lines.Length).ToArray();
    Assert.That(starts, Has.Length.EqualTo(3));

    for (var document = 0; document < 2; ++document) {
      var (start, end) = (starts[document], starts[document + 1]);
      var layers = lines[(start + 1)..end].Where(static line => line[0] == "layer").ToArray();
      var pixels = lines[(start + 1)..end].Where(static line => line[0] != "layer").ToArray();
      var paint = pixels.Select(static line => line.Skip(1).Where(static text => text.Length > 0).Select(static text => text.Split(':')).ToDictionary(static pair => pair[0], static pair => pair[1])).ToArray();
      var built = layers.Reverse().Select(layer => new SaiBuilderLayer(uint.Parse(layer[1], CultureInfo.InvariantCulture) + 1, "Layer " + layer[1]) {
        Kind = Enum.Parse<SaiLayerKind>(layer[3]),
        Mode = SaiDocument.BlendTags.First(known => known.Mode == Enum.Parse<SaiBlendMode>(layer[4])).Tag,
        Opacity = int.Parse(layer[5], CultureInfo.InvariantCulture),
        IsVisible = layer[6] == "1",
        IsClipped = layer[7] == "1",
        Paint = (x, y) => y == 8 && x >= 8 && x - 8 < paint.Length && paint[x - 8].TryGetValue(layer[1], out var hex) ? (Part(hex, 0), Part(hex, 4), Part(hex, 8), Part(hex, 12)) : (0, 0, 0, 0)
      }).ToArray();
      var result = SaiFile.ToRawImage(SaiReader.FromBytes(SaiBuilder.Build(pixels.Length, 1, built))).PixelData;

      var (sum, most) = (0, 0);
      for (var i = 0; i < pixels.Length; ++i) {
        var expected = Convert.FromHexString(pixels[i][0]);
        for (var channel = 0; channel < 3; ++channel) {
          var opacity = result[i * 4 + 3];
          var difference = Math.Abs((result[i * 4 + channel] * opacity + 255 * (255 - opacity)) / 255 - expected[channel]);
          sum += difference;
          most = Math.Max(most, difference);
        }
      }

      Assert.That(most, Is.LessThanOrEqualTo(6), "greatest difference");
      Assert.That(sum / 3.0 / pixels.Length, Is.LessThan(1.2), "mean difference");
    }

    static int Part(string hex, int at) => int.Parse(hex.AsSpan(at, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
  }

  [Test]
  [Category("Unit")]
  public void AMovedLayer_LiesWhereItWasMoved() {
    var file = SaiReader.FromBytes(SaiBuilder.Build(40, 40, [
      new(2, "Dot") { Moved = (-3, 5), Paint = static (x, y) => (x, y) == (20, 20) ? (16383, 0, 0, 16383) : (0, 0, 0, 0) }
    ]));
    var picture = SaiFile.ToRawImage(file);

    Assert.That(Enumerable.Range(0, 1600).Where(i => picture.PixelData[i * 4 + 3] != 0), Is.EqualTo(new[] { (20 - 8 + 5) * 40 + 20 - 8 - 3 }));
    Assert.That(_Pixel(file.Draw(file.Layers[0]), 9, 17), Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void ASet_IsMixedAsOne_AndAPassThroughOneIsNot() {
    var ground = new SaiBuilderLayer(2, "Ground") { Paint = SaiBuilder.Fill(200, 100, 50) };
    var member = new SaiBuilderLayer(3, "Member") { Owner = 4, Mode = "mul ", Paint = SaiBuilder.Fill(128, 128, 128) };
    var set = new SaiBuilderLayer(4, "Set") { Kind = SaiLayerKind.Set };

    Assert.Multiple(() => {
      Assert.That(_Mixed(ground, member, set), Is.EqualTo(new byte[] { 128, 128, 128, 255 }).Within(1));
      Assert.That(_Mixed(ground, member, set with { Mode = "pass" }), Is.EqualTo(new byte[] { 100, 50, 25, 255 }).Within(1));
      Assert.That(_Mixed(ground, member, set with { Mode = "pass", Opacity = 50 }), Is.EqualTo(new byte[] { 150, 75, 37, 255 }).Within(1));
      Assert.That(_Mixed(ground, member, set with { IsVisible = false }), Is.EqualTo(new byte[] { 200, 100, 50, 255 }).Within(1));
    });
  }

  [Test]
  [Category("Unit")]
  public void AClippedLayer_ShowsOnlyWhereTheOneBelowHasPaint() {
    var half = new SaiBuilderLayer(2, "Half") { Paint = SaiBuilder.Fill(0, 0, 255, 128) };
    var clipped = new SaiBuilderLayer(3, "Clipped") { IsClipped = true, Paint = SaiBuilder.Fill(255, 0, 0) };

    Assert.Multiple(() => {
      Assert.That(_Mixed(half, clipped), Is.EqualTo(new byte[] { 255, 0, 0, 128 }).Within(1));
      Assert.That(_Mixed(half with { IsVisible = false }, clipped), Is.EqualTo(new byte[4]));
      Assert.That(_Mixed(half with { Paint = SaiBuilder.Fill(0, 0, 0, 0) }, clipped), Is.EqualTo(new byte[4]));
    });
  }

  private static IEnumerable<TestCaseData> _Undrawn() {
    var layer = new SaiBuilderLayer(7, "Odd one") { Paint = SaiBuilder.Fill(1, 2, 3) };
    yield return new TestCaseData(layer with { Kind = SaiLayerKind.Linework }, false, "strokes").SetArgDisplayNames("strokes");
    yield return new TestCaseData(layer with { Mode = "cbin" }, false, "BinaryColor").SetArgDisplayNames("binary");
    yield return new TestCaseData(layer with { Mode = "what" }, false, "Unknown").SetArgDisplayNames("mode");
    yield return new TestCaseData(layer with { Fields = [("texn", [65, 0])] }, false, "paper texture 'A'").SetArgDisplayNames("texture");
    yield return new TestCaseData(layer with { Fields = [("peff", [1, 100, 1])] }, false, "fringe").SetArgDisplayNames("fringe");
    yield return new TestCaseData(layer, true, "mask").SetArgDisplayNames("mask");
  }

  [TestCaseSource(nameof(_Undrawn))]
  [Category("Unit")]
  public void ALayerThatCannotBeDrawn_IsNamed_AndTheOthersStillAre(object odd, bool isMasked, string reason) {
    var ground = new SaiBuilderLayer(2, "Ground") { Paint = SaiBuilder.Fill(0, 255, 0) };
    SaiBuilderLayer[]? masks = isMasked ? [new(1, "") { Kind = SaiLayerKind.Mask, Owner = 7 }] : null;
    var file = SaiReader.FromBytes(SaiBuilder.Build(3, 3, [ground, (SaiBuilderLayer)odd], masks));
    var hidden = SaiReader.FromBytes(SaiBuilder.Build(3, 3, [ground, (SaiBuilderLayer)odd with { IsVisible = false }], masks));

    Assert.Multiple(() => {
      Assert.That(file.UndrawnLayers.Select(static layer => layer.Name), Is.EqualTo(new[] { "Odd one" }));
      Assert.That(() => SaiFile.ToRawImage(file), Throws.TypeOf<NotSupportedException>().With.Message.Contains("Odd one").And.Message.Contains(reason));
      Assert.That(file.Flatten().Width, Is.EqualTo(3));
      Assert.That(_Pixel(SaiFile.ToRawImage(hidden)), Is.EqualTo(new byte[] { 0, 255, 0, 255 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void WhatIsNoDocument_IsRefused() {
    var layer = new SaiBuilderLayer(2, "A");
    Assert.Multiple(() => {
      Assert.That(() => SaiReader.FromBytes(null!), Throws.ArgumentNullException);
      foreach (var other in new[] { [], new byte[16], new byte[8192], [.. "\u0089PNG\r\n\u001a\n"u8, .. new byte[9000]], [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[9000]], [.. "BM"u8, .. new byte[9000]] }) {
        Assert.That(() => SaiReader.FromBytes(other), Throws.TypeOf<InvalidDataException>());
        Assert.That(SaiVolume.HasSignature(other), Is.False);
        Assert.That(SaiFile.ReadImageInfo(other), Is.Null);
      }

      Assert.That(() => SaiReader.FromBytes(SaiBuilder.Build(0, 5, [layer])), Throws.TypeOf<InvalidDataException>());
      Assert.That(() => SaiReader.FromBytes(SaiBuilder.Build(5, 5, [layer], version: 2)), Throws.TypeOf<NotSupportedException>());
      Assert.That(() => SaiReader.FromBytes(SaiBuilder.Build(5, 5, [layer with { Owner = 99 }])), Throws.TypeOf<InvalidDataException>());
      Assert.That(() => SaiReader.FromBytes(SaiBuilder.Build(5, 5, [layer with { Kind = SaiLayerKind.Set, Owner = 3 }, new(3, "B") { Kind = SaiLayerKind.Set, Owner = 2 }])), Throws.TypeOf<InvalidDataException>());
      Assert.That(() => SaiReader.FromBytes(SaiBuilder.Build(5, 5, [layer, layer])), Throws.TypeOf<InvalidDataException>());
    });
  }

  [Test]
  [Category("Unit")]
  public void ACanvasFarLargerThanItsFile_IsRefused() {
    var files = new (string, byte[])[] { (SaiDocument.CanvasPath, SaiBuilder.Numbers(SaiDocument.CanvasVersion, 11000, 11000, 0)) };

    Assert.That(() => SaiReader.FromBytes(SaiVolumeWriter.Write(files, 0, 0)), Throws.TypeOf<InvalidDataException>());
  }

  /// <summary>Every block has a checksum, so no change goes by, and none may lead to another failure.</summary>
  [Test]
  [Category("Unit")]
  public void ADamagedDocument_IsRefused() {
    var data = SaiBuilder.Build(60, 60, [new(2, "A") { Paint = static (x, y) => (x * 100, y * 100, 0, 16383) }]);
    var random = new Random(3);
    for (var i = 0; i < 200; ++i) {
      var broken = (byte[])data.Clone();
      if (i % 4 == 0)
        broken = broken[..random.Next(broken.Length)];
      else
        broken[random.Next(4096 * 3)] ^= (byte)(1 << random.Next(8));

      try {
        _ = SaiFile.ToRawImage(SaiReader.FromBytes(broken));
      } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
        continue;
      }

      Assert.That(i % 4, Is.Zero, "a changed document was read");
    }
  }

  /// <summary>Packed tiles that end early or say too much, behind right checksums.</summary>
  [Test]
  [Category("Unit")]
  public void DamagedTiles_AreRefused() {
    var file = SaiReader.FromBytes(SaiBuilder.Build(60, 60, [new(2, "A") { Paint = static (x, y) => (x * 100, y * 100, 0, 16383) }]));
    var layer = file.Layers[0];
    var random = new Random(4);
    for (var i = 0; i < 500; ++i) {
      var body = layer.Body.ToArray();
      if (i % 2 == 0)
        body = body[..random.Next(body.Length)];
      else
        body[random.Next(body.Length)] ^= (byte)(1 << random.Next(8));

      var broken = new SaiLayer { Kind = SaiLayerKind.Raster, Left = -8, Top = -8, Columns = layer.Columns, Rows = layer.Rows, Body = body };
      try {
        _ = file.Draw(broken);
      } catch (InvalidDataException) {
        // That is what may happen.
      }
    }
  }

  /// <summary>Real drawings, which nobody gave away and which are therefore not kept here; see the README beside the fixtures.</summary>
  [TestCase("Eve", 9)]
  [TestCase("MeltAwayYourSorrowsFIN", 6)]
  [TestCase("tower", 2)]
  [TestCase("FLCLMOTO", 7)]
  [Category("Integration")]
  public void RealDrawings_LookAsTheApplicationExportedThem(string name, int most) {
    var folder = Environment.GetEnvironmentVariable("SAI_SAMPLES") ?? string.Empty;
    var path = Path.Combine(folder, name + ".sai");
    if (!File.Exists(path))
      Assert.Ignore("SAI_SAMPLES does not name the folder of the samples.");

    var picture = SaiFile.ToRawImage(SaiReader.FromFile(new(path)));
    var expected = PngFile.ToRawImage(PngReader.FromFile(new(Path.Combine(folder, name + ".png")))).ToRgba32();
    var greatest = 0;
    for (var i = 0; i < expected.Length; i += 4)
      for (var channel = 0; channel < 3; ++channel) {
        var opacity = picture.PixelData[i + 3];
        greatest = Math.Max(greatest, Math.Abs((picture.PixelData[i + channel] * opacity + 255 * (255 - opacity)) / 255 - expected[i + channel]));
      }

    Assert.That(greatest, Is.LessThanOrEqualTo(most));
  }
}
