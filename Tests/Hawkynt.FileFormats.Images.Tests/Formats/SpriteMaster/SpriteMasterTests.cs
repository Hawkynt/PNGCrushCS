using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.SpriteMaster.Tests;

[TestFixture]
public sealed class SpriteMasterTests {

  // Given a stored 3x2 sprite (width in bits, not pixels), with a zero trailer.
  private static byte[] _Sprite() => [0, 0, 24, 0, 2, 0, 0, 255, 2, 3, 4, 5, 0, 0];

  [Test]
  public void StoredSprite_DecodesIndicesAndHeaderInfo() {
    var data = _Sprite();
    var file = SpriteMasterReader.FromSpan(data);
    var raw = SpriteMasterFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That(raw.Width, Is.EqualTo(3));
      Assert.That(raw.Height, Is.EqualTo(2));
      Assert.That(raw.Format, Is.EqualTo(PixelFormat.Indexed8));
      Assert.That(raw.PixelData, Is.EqualTo(new byte[] { 0, 255, 2, 3, 4, 5 }));
      Assert.That(raw.PaletteCount, Is.EqualTo(256));
      Assert.That(raw.Palette![255 * 3], Is.EqualTo(255));
      Assert.That(SpriteMasterFile.ReadImageInfo(data.AsSpan(0, 6)),
        Is.EqualTo(new ImageInfo(3, 2, 8, "Indexed", "Stored")));
      Assert.That(SpriteMasterWriter.ToBytes(file), Is.EqualTo(data));
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.SpriteMaster));
    });
  }

  [Test]
  public void Palette_NamedCompanionOverridesShadeAndMissingPaletteUsesFallback() {
    var dir = Directory.CreateTempSubdirectory("sprite-master-");
    try {
      var sprite = new FileInfo(Path.Combine(dir.FullName, "picture.SPR"));
      File.WriteAllBytes(sprite.FullName, _Sprite());
      var shade = new byte[768];
      shade[255 * 3] = 63;
      File.WriteAllBytes(Path.Combine(dir.FullName, "SHADE.ARY"), shade);
      var palette = (byte[])shade.Clone();
      palette[255 * 3 + 1] = 42;
      File.WriteAllBytes(Path.Combine(dir.FullName, "PICTURE.ARY"), palette);

      var file = SpriteMasterReader.FromFile(sprite);
      Assert.That(file.Palette, Is.EqualTo(palette));
      Assert.That(SpriteMasterFile.ToRawImage(file).Palette!.AsSpan(255 * 3, 3).ToArray(),
        Is.EqualTo(new byte[] { 255, 170, 0 }));
      Assert.That(SpriteMasterWriter.PaletteBytes(file), Is.EqualTo(palette));

      File.Delete(Path.Combine(dir.FullName, "PICTURE.ARY"));
      Assert.That(SpriteMasterReader.FromFile(sprite).Palette, Is.EqualTo(shade));
      File.Delete(Path.Combine(dir.FullName, "SHADE.ARY"));
      Assert.That(SpriteMasterReader.FromFile(sprite).Palette, Is.Null);
    } finally {
      dir.Delete(recursive: true);
    }
  }

  [TestCase(1, 1)]
  [TestCase(3, 5)]
  [TestCase(320, 200)]
  public void NamedRoundTrip_PreservesRepresentableColorsAndIndices(int width, int height) {
    var pixels = new byte[width * height];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)(i % 2);
    var raw = new RawImage {
      Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = pixels,
      Palette = [255, 0, 0, 0, 170, 255], PaletteCount = 2,
    };
    var dir = Directory.CreateTempSubdirectory("sprite-master-");
    try {
      var target = new FileInfo(Path.Combine(dir.FullName, "image.spr"));
      FormatIO.WriteToFile<SpriteMasterFile>(raw, target);
      Assert.That(File.ReadAllBytes(Path.ChangeExtension(target.FullName, ".ary")), Has.Length.EqualTo(768));
      var restored = FormatIO.Decode<SpriteMasterFile>(target);
      Assert.That(restored.PixelData, Is.EqualTo(pixels));
      Assert.That(restored.Palette!.AsSpan(0, 6).ToArray(), Is.EqualTo(raw.Palette));
      Assert.That(restored.AlphaTable, Is.Null);
    } finally {
      dir.Delete(recursive: true);
    }
  }

  [Test]
  public void InvalidInputs_AreRefused() {
    var valid = _Sprite();
    Assert.Throws<InvalidDataException>(() => SpriteMasterReader.FromSpan(valid.AsSpan(0, 5)));
    Assert.Throws<InvalidDataException>(() => SpriteMasterReader.FromSpan(valid.AsSpan(0, valid.Length - 1)));
    var broken = (byte[])valid.Clone();
    broken[2] = 23;
    Assert.Throws<InvalidDataException>(() => SpriteMasterReader.FromSpan(broken));
    broken = (byte[])valid.Clone();
    broken[4] = 201;
    Assert.Throws<InvalidDataException>(() => SpriteMasterReader.FromSpan(broken));
    broken = (byte[])valid.Clone();
    broken[^1] = 1;
    Assert.Throws<InvalidDataException>(() => SpriteMasterReader.FromSpan(broken));
    broken = (byte[])valid.Clone();
    broken[0] = 1;
    Assert.That(() => SpriteMasterReader.FromSpan(broken), Throws.TypeOf<NotSupportedException>().With.Message.Contains("compression"));
    Assert.Throws<InvalidDataException>(() => SpriteMasterReader.ReadPalette(new byte[767]));
    var palette = new byte[768];
    palette[0] = 64;
    Assert.Throws<InvalidDataException>(() => SpriteMasterReader.ReadPalette(palette));
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Bmp)]
  public void OtherImageRenamedToSpr_IsNotClaimed(ImageFormat format) {
    var image = new RawImage { Width = 16, Height = 16, Format = PixelFormat.Rgb24, PixelData = new byte[768] };
    var data = FormatRegistry.Write(image, format)!;
    Assert.That(data, Is.Not.Null);
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.Not.EqualTo(ImageFormat.SpriteMaster));
    Assert.That(() => SpriteMasterReader.FromSpan(data), Throws.Exception);
    var dir = Directory.CreateTempSubdirectory("sprite-master-");
    try {
      var path = Path.Combine(dir.FullName, "renamed.spr");
      File.WriteAllBytes(path, data);
      Assert.That(FormatRegistry.DetectFromFile(new FileInfo(path)), Is.Not.EqualTo(ImageFormat.SpriteMaster));
    } finally {
      dir.Delete(recursive: true);
    }
  }

  [Test]
  public void OtherSprFormats_AreNotClaimed() {
    byte[] quakeHeader = [0x49, 0x44, 0x53, 0x50, 1, 0, 0, 0];
    Assert.That(FormatRegistry.DetectFromBytes(quakeHeader), Is.Not.EqualTo(ImageFormat.SpriteMaster));
    Assert.That(FormatRegistry.DetectFromBytes(new byte[32]), Is.Not.EqualTo(ImageFormat.SpriteMaster));
  }
}
