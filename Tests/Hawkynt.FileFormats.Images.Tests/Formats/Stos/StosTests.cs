using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Stos.Tests;

[TestFixture]
public sealed class StosTests {

  [Test]
  public void GivenTwoSprites_WhenRead_ThenFramesMaskAndNativeBytesSurvive() {
    // Two 16x1 low-res sprites, with different hotspots. The mask is the first word.
    var bank = new byte[18 + 22 + 16 + 36 + 20];
    "Lionpoubnk"u8.CopyTo(bank);
    bank[13] = 1;
    bank[14] = 0x81;
    bank[17] = (byte)(bank.Length - 18);
    var data = bank.AsSpan(18);
    BinaryPrimitives.WriteUInt32BigEndian(data, 0x19861987);
    data[7] = 18;
    data[17] = 2;
    data[25] = 52;
    data[26] = data[27] = 1;
    data[28] = 3;
    data[33] = 62;
    data[34] = data[35] = 1;
    data[36] = 7;
    "PALT"u8.CopyTo(data[38..]);
    data[44] = 7; // palette index one: red
    data[74] = 0x80; // first pixel transparent
    data[76] = 0x40; // second pixel red
    data[86] = 0x80; // first pixel of second sprite red
    var file = StosBankFile.FromSpan(bank);
    var first = StosBankFile.ToRawImage(file, 0).ToRgba32();
    var second = StosBankFile.ToRawImage(file, 1).ToRgba32();
    Assert.Multiple(() => {
      Assert.That(StosBankFile.ImageCount(file), Is.EqualTo(2));
      Assert.That(first[3], Is.Zero);
      Assert.That(first[4..8], Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
      Assert.That(second[..4], Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
      Assert.That(StosBankFile.ToBytes(file), Is.EqualTo(bank));
      Assert.That(StosBankFile.ReadImageInfo(bank)!.Value.FrameCount, Is.EqualTo(2));
      Assert.That(FormatRegistry.DetectFromBytes(bank), Is.EqualTo(ImageFormat.StosBank));
    });
  }

  [TestCase(StosPictureMode.Low, 32, 4)]
  [TestCase(StosPictureMode.Medium, 32, 2)]
  [TestCase(StosPictureMode.High, 32, 1)]
  [TestCase(StosPictureMode.Pp1, 32, 4)]
  [TestCase(StosPictureMode.Pp2, 32, 2)]
  [TestCase(StosPictureMode.Pp3, 32, 1)]
  [TestCase(StosPictureMode.Daj, 32, 2)]
  public void GivenRepresentableRaster_WhenCompressed_ThenPixelsAndInfoAgree(StosPictureMode mode, int width, int depth) {
    var image = _Image(width, 10);
    var picture = StosPicture.FromRawImage(image, mode);
    var restored = StosPicture.FromSpan(picture.ToBytes(), mode);
    Assert.Multiple(() => {
      Assert.That(restored.Image.ToRgb24(), Is.EqualTo(image.ToRgb24()));
      Assert.That(StosPicture.ReadImageInfo(picture.ToBytes(), mode)!.Value, Is.EqualTo(new ImageInfo(width, 10, depth, "Indexed", "STOS RLE")));
    });
    Assert.Throws<InvalidDataException>(() => StosPicture.FromSpan(picture.ToBytes()[..^1], mode));
  }

  [Test]
  public void GivenRunAndPointBits_WhenRead_ThenBothLevelsRepeat() {
    // Native low: one 16-pixel word, one line, four planes = eight bytes.
    // 0xaa switches the picture byte at bits 7,5,3,1; point bit zero reuses the initial run byte.
    var bytes = new byte[77];
    bytes[0] = 6; bytes[1] = 7; bytes[2] = 25; bytes[3] = 99;
    bytes[11] = bytes[13] = bytes[17] = 1;
    bytes[23] = 75; bytes[27] = 76;
    bytes[40] = 7; // palette 1 red
    bytes[70] = 0; bytes[71] = 0x80; bytes[72] = 0; bytes[73] = 0; bytes[74] = 0;
    bytes[75] = 0xaa;
    var picture = StosPicture.FromSpan(bytes, StosPictureMode.Low);
    var pixel = picture.Image.ToRgb24();
    Assert.That(pixel[..3], Is.EqualTo(new byte[] { 255, 0, 0 }));
    Assert.That(pixel[24..27], Is.EqualTo(new byte[] { 255, 0, 0 }));
    Assert.That(pixel[3..6], Is.EqualTo(new byte[3]));
  }

  [TestCase(new byte[] { 0x89, 0x50, 0x4e, 0x47 })]
  [TestCase(new byte[] { 0xff, 0xd8, 0xff, 0xe0 })]
  [TestCase(new byte[] { 0x42, 0x4d, 0, 0 })]
  public void GivenForeignMagic_WhenRead_ThenEveryVariantRefuses(byte[] bytes) {
    Assert.Throws<InvalidDataException>(() => StosBankFile.FromSpan(bytes));
    foreach (var mode in Enum.GetValues<StosPictureMode>())
      Assert.Throws<InvalidDataException>(() => StosPicture.FromSpan(bytes, mode));
  }

  [Test]
  public void GivenABareSpriteBank_WhenDetected_ThenItIsAStosBankAndReadsTheSame() {
    var bank = StosBankFile.ToBytes(StosBankWriter.Sprites([_Image(20, 3)]));
    var bare = bank[18..];
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(bare), Is.EqualTo(ImageFormat.StosBank));
      Assert.That(StosBankFile.FromSpan(bare).Header, Is.Empty);
      Assert.That(StosBankFile.ToRawImage(StosBankFile.FromSpan(bare), 0).ToRgba32(), Is.EqualTo(StosBankFile.ToRawImage(StosBankFile.FromSpan(bank), 0).ToRgba32()));
      Assert.That(StosBankFile.ToBytes(StosBankFile.FromSpan(bare)), Is.EqualTo(bare));
    });
  }

  [TestCase(".pac", ImageFormat.StosBank)]
  [TestCase(".PP1", ImageFormat.StosPp1)]
  [TestCase(".pp2", ImageFormat.StosPp2)]
  [TestCase(".pp3", ImageFormat.StosPp3)]
  [TestCase(".daj", ImageFormat.StosDaj)]
  public void GivenABarePackedScreen_WhenDetectedFromAFile_ThenItsExtensionNamesTheLayout(string extension, ImageFormat expected) {
    var mode = expected switch {
      ImageFormat.StosPp1 => StosPictureMode.Pp1, ImageFormat.StosPp2 => StosPictureMode.Pp2,
      ImageFormat.StosPp3 => StosPictureMode.Pp3, ImageFormat.StosDaj => StosPictureMode.Daj, _ => StosPictureMode.Low,
    };
    var data = StosPicture.FromRawImage(_Image(64, 8), mode).ToBytes();
    var dir = Directory.CreateTempSubdirectory("stos-");
    try {
      var path = new FileInfo(Path.Combine(dir.FullName, "screen" + extension));
      File.WriteAllBytes(path.FullName, data);
      Assert.That(FormatRegistry.DetectFromFile(path), Is.EqualTo(expected));
      Assert.That(FormatRegistry.Read(path)!.ToRgb24(), Is.EqualTo(_Image(64, 8).ToRgb24()));
    } finally {
      dir.Delete(recursive: true);
    }
  }

  [Test]
  public void GivenASpriteWithTransparency_WhenWrittenAsTheDefaultBank_ThenOpaqueColoursAndTheMaskSurvive() {
    var rgba = new byte[21 * 5 * 4];
    for (var p = 0; p < 21 * 5; ++p) {
      // Levels of the ST's three-bit channels, so the colours are exactly representable.
      ReadOnlySpan<byte> levels = [0, 36, 73, 109, 146, 182, 219, 255];
      rgba[p * 4] = levels[p % 3 * 3 + 1];
      rgba[p * 4 + 1] = levels[p % 5];
      rgba[p * 4 + 3] = (byte)(p % 4 == 0 ? 0 : 255);
    }

    var image = new RawImage { Width = 21, Height = 5, Format = PixelFormat.Rgba32, PixelData = rgba };
    var file = StosBankFile.FromRawImage(image);
    var restored = StosBankFile.ToRawImage(StosBankFile.FromSpan(StosBankFile.ToBytes(file)), 0).ToRgba32();
    Assert.Multiple(() => {
      Assert.That(file.Kind, Is.EqualTo(StosBankKind.Sprites));
      Assert.That(file.Sprites.Single().Width, Is.EqualTo(32), "rounded up to whole words");
      Assert.That(file.BankNumber, Is.EqualTo(1));
      for (var y = 0; y < 5; ++y)
      for (var x = 0; x < 32; ++x) {
        var at = (y * 32 + x) * 4;
        if (x >= 21) {
          Assert.That(restored[at + 3], Is.Zero, $"padding at {x},{y}");
          continue;
        }

        var source = (y * 21 + x) * 4;
        Assert.That(restored[at + 3], Is.EqualTo(rgba[source + 3]), $"alpha at {x},{y}");
        if (rgba[source + 3] != 0)
          Assert.That(restored.AsSpan(at, 3).ToArray(), Is.EqualTo(rgba.AsSpan(source, 3).ToArray()), $"colour at {x},{y}");
      }
    });
  }

  [Test]
  public void GivenIcons_WhenWrittenAndRead_ThenMaskAndMonochromeSurvive() {
    var rgba = new byte[16 * 16 * 4];
    for (var p = 0; p < 256; ++p) {
      var white = (p / 16 + p) % 3 == 0;
      rgba[p * 4] = rgba[p * 4 + 1] = rgba[p * 4 + 2] = white ? (byte)255 : (byte)0;
      rgba[p * 4 + 3] = p % 5 == 0 ? (byte)0 : (byte)255;
    }

    var icon = new RawImage { Width = 16, Height = 16, Format = PixelFormat.Rgba32, PixelData = rgba };
    var file = StosBankFile.FromSpan(StosBankFile.ToBytes(StosBankWriter.Icons([icon, icon])));
    var restored = StosBankFile.ToRawImage(file, 1).ToRgba32();
    Assert.Multiple(() => {
      Assert.That(StosBankFile.ImageCount(file), Is.EqualTo(2));
      Assert.That(StosBankFile.ReadImageInfo(StosBankFile.ToBytes(file)), Is.EqualTo(new ImageInfo(16, 16, 1, "Monochrome", "None", 2)));
      for (var p = 0; p < 256; ++p) {
        Assert.That(restored[p * 4 + 3], Is.EqualTo(rgba[p * 4 + 3]));
        if (rgba[p * 4 + 3] != 0)
          Assert.That(restored[p * 4], Is.EqualTo(rgba[p * 4]));
      }
    });
  }

  [Test]
  public void GivenAScreenBank_WhenWritten_ThenItIsDetectedAndItsResolutionKept() {
    var bytes = StosBankFile.ToBytes(StosBankWriter.PackedScreen(_Image(48, 9), StosPictureMode.High, bankNumber: 5));
    var file = StosBankFile.FromSpan(bytes);
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.StosBank));
      Assert.That((file.Kind, file.BankNumber, file.Screen!.Mode), Is.EqualTo((StosBankKind.PackedScreen, 5, StosPictureMode.High)));
      Assert.That(StosBankFile.ToRawImage(file).ToRgb24(), Is.EqualTo(_Image(48, 9).ToRgb24()));
      Assert.That(StosBankFile.ReadImageInfo(bytes), Is.EqualTo(new ImageInfo(48, 9, 1, "Indexed", "STOS RLE")));
    });
  }

  [Test]
  public void GivenAPacTarget_WhenWritten_ThenABarePackedScreenIsWritten() {
    var file = StosBankFile.FromRawImage(_Image(32, 4), new FileInfo("screen.PAC"));
    Assert.That(file.Header, Is.Empty);
    Assert.That(file.Kind, Is.EqualTo(StosBankKind.PackedScreen));
  }

  [Test]
  public void GivenBanksWithoutPictures_WhenRead_ThenTheyAreRefused() {
    var bank = StosBankFile.ToBytes(StosBankWriter.Sprites([_Image(16, 2)]));
    var set = (byte[])bank.Clone();
    set[13] = 0;
    Assert.That(() => StosBankFile.FromSpan(set), Throws.TypeOf<InvalidDataException>().With.Message.Contains("MBS"));
    var packed = (byte[])bank.Clone();
    packed[14] = 0x85;
    Assert.Throws<InvalidDataException>(() => StosBankFile.FromSpan(packed));
    var music = (byte[])bank.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(music.AsSpan(18), 0x13490157);
    Assert.Throws<InvalidDataException>(() => StosBankFile.FromSpan(music));
    Assert.That(FormatRegistry.DetectFromBytes(music), Is.Not.EqualTo(ImageFormat.StosBank));
  }

  [Test]
  public void GivenBrokenStreamsOrAnAmosHeader_WhenRead_ThenTheyAreRefused() {
    var data = StosPicture.FromRawImage(_Image(64, 8), StosPictureMode.Low).ToBytes();
    var swapped = (byte[])data.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(swapped.AsSpan(20), BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(24)) + 1);
    Assert.Throws<InvalidDataException>(() => StosPicture.FromSpan(swapped, StosPictureMode.Low));
    var shortRun = (byte[])data.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(shortRun.AsSpan(24), BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20)) + 1);
    Assert.Throws<InvalidDataException>(() => StosPicture.FromSpan(shortRun, StosPictureMode.Low));
    var amos = (byte[])data.Clone();
    amos[15] = 3;
    amos[19] = 8;
    Assert.Throws<InvalidDataException>(() => StosPicture.FromSpan(amos, StosPictureMode.Low));
  }

  [Test]
  public void GivenManyDescriptorsSharingOneLargeSprite_WhenRead_ThenTheBankIsRefusedBeforeDecodingThemAll() {
    const int count = 2000, words = 255, height = 255;
    var spriteAt = 22 + 8 * count + 40;
    var bank = new byte[spriteAt + words * 2 * height * 5];
    BinaryPrimitives.WriteUInt32BigEndian(bank, 0x19861987);
    BinaryPrimitives.WriteUInt32BigEndian(bank.AsSpan(4), 18);
    BinaryPrimitives.WriteUInt32BigEndian(bank.AsSpan(8), 18 + 8 * count);
    BinaryPrimitives.WriteUInt32BigEndian(bank.AsSpan(12), 18 + 8 * count);
    BinaryPrimitives.WriteUInt16BigEndian(bank.AsSpan(16), count);
    for (var k = 0; k < count; ++k) {
      var descriptor = 22 + 8 * k;
      BinaryPrimitives.WriteUInt32BigEndian(bank.AsSpan(descriptor), (uint)(spriteAt - 22));
      bank[descriptor + 4] = words;
      bank[descriptor + 5] = height;
    }
    Assert.Throws<InvalidDataException>(() => StosBankFile.FromSpan(bank));
  }

  [Test]
  public void GivenLumpsTimesLinesBeyondAnInt_WhenRead_ThenItIsRefusedAndHasNoInfo() {
    var data = StosPicture.FromRawImage(_Image(64, 8), StosPictureMode.Low).ToBytes();
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12), 0xFFFF);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(16), 0xFFFF);
    Assert.Throws<InvalidDataException>(() => StosPicture.FromSpan(data, StosPictureMode.Low));
    Assert.That(StosPicture.ReadImageInfo(data, StosPictureMode.Low), Is.Null);
  }

  [TestCase(StosPictureMode.Low, 24, 4)]
  [TestCase(StosPictureMode.Pp3, 48, 4)]
  [TestCase(StosPictureMode.Pp3, 64, 5)]
  [TestCase(StosPictureMode.Daj, 48, 4)]
  public void GivenAnUnrepresentableGeometry_WhenWritten_ThenItIsRefused(StosPictureMode mode, int width, int height) {
    Assert.Throws<InvalidDataException>(() => StosPicture.FromRawImage(_Image(width, height), mode));
  }

  private static RawImage _Image(int width, int height) {
    var rgb = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      if (((x / 3 + y) & 1) != 0)
        rgb.AsSpan((y * width + x) * 3, 3).Fill(255);
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }
}
