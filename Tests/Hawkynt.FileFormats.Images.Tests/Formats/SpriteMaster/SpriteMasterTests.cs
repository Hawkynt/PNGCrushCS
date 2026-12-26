using System;
using System.IO;
using FileFormat.Core;
using FileFormat.SpriteMaster;
using Hawkynt.FileFormats.Images;

namespace FileFormat.SpriteMaster.Tests;

[TestFixture]
public sealed class SpriteMasterTests {

  // Given a stored 3x2 sprite (width in bits, not pixels), with a zero trailer.
  private static byte[] _Sprite() => [0, 0, 24, 0, 2, 0, 0, 255, 2, 3, 4, 5, 0, 0];

  // Given the same kind of sprite compressed: 8x2 pixels, array of 4 + 16 + 2 = 22 bytes = 11 words.
  // Stream: header 40 00 02 00, then 7,7,count 5 (five 7s), 1, 9,9,count 10 (ten 9s), 0,0,count 2 (closing word).
  private static byte[] _Compressed() => [11, 0, 64, 0, 2, 0, 7, 7, 5, 1, 9, 9, 10, 0, 0, 2];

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
      Assert.That(file.Compressed, Is.False);
      Assert.That(SpriteMasterFile.ReadImageInfo(data.AsSpan(0, 6)), Is.EqualTo(new ImageInfo(3, 2, 8, "Indexed", "Stored")));
      Assert.That(SpriteMasterWriter.ToBytes(file), Is.EqualTo(data));
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.SpriteMaster));
    });
  }

  [Test]
  public void CompressedSprite_ExpandsRunsAndWritesBackTheSameStream() {
    var data = _Compressed();
    var file = SpriteMasterReader.FromSpan(data);
    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height, file.Compressed, file.MissingBytes), Is.EqualTo((8, 2, true, 0)));
      Assert.That(file.PixelData, Is.EqualTo(new byte[] { 7, 7, 7, 7, 7, 1, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9 }));
      Assert.That(SpriteMasterFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(8, 2, 8, "Indexed", "RLE")));
      Assert.That(SpriteMasterWriter.ToBytes(file), Is.EqualTo(data));
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.SpriteMaster));
    });
  }

  [Test]
  public void CompressedSprite_ByteAfterARunCount_StartsAfresh() {
    // 2x2: header 10 00 02 00, then 5,5,count 2, then a single 5 that must not pair with the run before it.
    byte[] data = [5, 0, 16, 0, 2, 0, 5, 5, 2, 5, 6, 0, 0, 2];
    Assert.That(SpriteMasterReader.FromSpan(data).PixelData, Is.EqualTo(new byte[] { 5, 5, 5, 6 }));
  }

  [Test]
  public void CompressedSprite_HeaderInsideARun_IsDecodedBeforeItIsRead() {
    // 257 pixels wide is 2056 bits, 0x0808: the stream codes that header word as the pair 8,8,count 2.
    var pixels = new byte[257];
    var file = new SpriteMasterFile { Width = 257, Height = 1, PixelData = pixels, Compressed = true };
    var data = SpriteMasterWriter.ToBytes(file);
    Assert.That(data.AsSpan(2, 3).ToArray(), Is.EqualTo(new byte[] { 8, 8, 2 }));
    Assert.That(SpriteMasterFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(257, 1, 8, "Indexed", "RLE")));
    Assert.That(SpriteMasterReader.FromSpan(data).PixelData, Is.EqualTo(pixels));
  }

  [Test]
  public void CompressedSprite_StreamEndingEarlyAtAPacket_FillsZerosAndKeepsTheShortStream() {
    // As 3D45S: the array is 22 bytes but the stream stops after the pixels, leaving the closing word unwritten.
    byte[] data = [11, 0, 64, 0, 2, 0, 7, 7, 5, 1, 9, 9, 10];
    var file = SpriteMasterReader.FromSpan(data);
    Assert.That(file.MissingBytes, Is.EqualTo(2));
    Assert.That(SpriteMasterWriter.ToBytes(file), Is.EqualTo(data));
    Assert.Throws<InvalidDataException>(() => SpriteMasterReader.FromSpan(data.AsSpan(0, 7)), "cut among the pixel literals");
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
      Assert.That(SpriteMasterFile.ToRawImage(file).Palette!.AsSpan(255 * 3, 3).ToArray(), Is.EqualTo(new byte[] { 255, 170, 0 }));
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
  public void Writer_ChoosesTheSmallerOfStoredAndCompressed() {
    RawImage Picture(Func<int, byte> index) {
      var pixels = new byte[64 * 40];
      for (var i = 0; i < pixels.Length; ++i)
        pixels[i] = index(i);
      return new() { Width = 64, Height = 40, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = [0, 0, 0, 252, 252, 252], PaletteCount = 2 };
    }

    var flat = SpriteMasterFile.FromRawImage(Picture(i => (byte)(i / 640 % 2)));
    var noisy = SpriteMasterFile.FromRawImage(Picture(i => (byte)(i % 2)));
    Assert.Multiple(() => {
      Assert.That(flat.Compressed, Is.True);
      Assert.That(SpriteMasterWriter.ToBytes(flat).Length, Is.LessThan(100));
      Assert.That(noisy.Compressed, Is.False);
      Assert.That(SpriteMasterReader.FromSpan(SpriteMasterWriter.ToBytes(flat)).PixelData, Is.EqualTo(flat.PixelData));
    });
  }

  [Test]
  public void OddPixelCount_PadsTheArrayToWholeWords() {
    var file = new SpriteMasterFile { Width = 3, Height = 1, PixelData = [1, 2, 3] };
    var stored = SpriteMasterWriter.ToBytes(file);
    var compressed = SpriteMasterWriter.ToBytes(file with { Compressed = true });
    Assert.Multiple(() => {
      Assert.That(stored, Is.EqualTo(new byte[] { 0, 0, 24, 0, 1, 0, 1, 2, 3, 0, 0, 0 }));
      Assert.That(compressed[0], Is.EqualTo(5));
      Assert.That(SpriteMasterReader.FromSpan(stored).PixelData, Is.EqualTo(file.PixelData));
      Assert.That(SpriteMasterReader.FromSpan(compressed).PixelData, Is.EqualTo(file.PixelData));
    });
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

    var compressed = _Compressed();
    broken = (byte[])compressed.Clone();
    broken[0] = 12;
    Assert.Throws<InvalidDataException>(() => SpriteMasterReader.FromSpan(broken), "word count disagrees with the size");
    Assert.Throws<InvalidDataException>(() => SpriteMasterReader.FromSpan(compressed.AsSpan(0, compressed.Length - 1)), "ends inside a run");
    Assert.Throws<InvalidDataException>(() => SpriteMasterReader.FromSpan([.. compressed, 0]), "decodes past the array");
    broken = (byte[])compressed.Clone();
    broken[12] = 12;
    Assert.Throws<InvalidDataException>(() => SpriteMasterReader.FromSpan(broken), "run overruns the array");
    broken = (byte[])compressed.Clone();
    broken[8] = 1;
    Assert.Throws<InvalidDataException>(() => SpriteMasterReader.FromSpan(broken), "run shorter than its pair");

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
