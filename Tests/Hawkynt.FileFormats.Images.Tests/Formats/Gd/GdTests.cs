using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Png;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Gd.Tests;

/// <summary>libgd <c>.gd</c> images, held to what libgd itself reads from them.</summary>
/// <remarks>
/// The fixtures were made by libgd 2.3.x (commit 3e04b12, built with <c>-DENABLE_GD_FORMATS=1</c>):
/// <c>pngtogd</c> over small synthetic PNGs for the GD 2.x files, and GD 1.x files assembled by hand
/// from the layout in <c>gd_gd.c</c>. The expected pixels are what a harness around
/// <c>gdImageCreateFromGd</c> reported — red, green, blue and libgd's seven-bit alpha for every
/// pixel, plus the transparent colour or index libgd settled on. Set <c>GD_DUMP</c> to that harness
/// (see SPEC.md) and <see cref="WrittenFiles_ReadBackByLibGd"/> asks it about this writer as well.
/// </remarks>
[TestFixture]
public sealed class GdTests {

  // pngtogd of a 5x3 palette PNG: 6 colours, entry 2 alpha 128, entry 5 alpha 0 (libgd makes it the transparent index).
  private const string _PALETTE_GD_HEAD = "//8ABQADAAAGAAAABf8AAAAA/wAAAAD/P///AAAKFB4AyGQyfw==";

  // pngtogd of a 4x3 RGBA PNG with alpha 255, 0, 128, 1 per column.
  private const string _RGBA_GD = "//4ABAADAf////8AAAAAfzwAAD94AAB/tAAAAABQAH88UB4/eFA8f7RQWgAAoAB/PKA8P3igeH+0oLQ=";

  // The PNG it was made from.
  private const string _RGBA_PNG = "iVBORw0KGgoAAAANSUhEUgAAAAQAAAADCAYAAAC09K7GAAAANElEQVR4nA3IMQEAMAgEscNIlSCCuUp+RAoi8Nf+kiEAL42gFwLKUQdV9tZ1jGMSjXpn4wMrwg6VPSCfrAAAAABJRU5ErkJggg==";

  // pngtogd of a 3x2 RGB PNG whose tRNS names pure blue: libgd's transparent colour is 0x000000FF.
  private const string _TRNS_GD = "//4AAwACAQAAAP8AAAD/AAkIBwAAAP8AAQIDAAAA/wD6+/w=";

  // gdImageCreateFromGd's view of each fixture: R, G, B, seven-bit alpha per pixel.
  private const string _PALETTE_LIBGD = "/wAAAAD/AAAAAP8///8AAAoUHgAA/wAAAAD/P///AAAKFB4AyGQyfwAA/z///wAAChQeAMhkMn//AAAA";
  private const string _RGBA_LIBGD = "AAAAADwAAH94AAA/tAAAfwBQAAA8UB5/eFA8P7RQWn8AoAAAPKA8f3igeD+0oLR/";
  private const string _TRNS_LIBGD = "AAD/AAkIBwAAAP8AAQIDAAAA/wD6+/wA";
  private const string _GD1_LIBGD = "ChQeACgyPABGUFoAZG54AEZQWgAoMjwA";
  private const string _GD1_NONE_LIBGD = "ChQeACgyPABGUFoAChQeAA==";

  private static readonly byte[] _Gd1Colours = [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120];

  /// <summary>The palette file in full: the base64 above stops where the zero-filled palette entries begin.</summary>
  private static byte[] _PaletteGd() {
    var data = new byte[13 + 1024 + 15];
    Convert.FromBase64String(_PALETTE_GD_HEAD).CopyTo(data, 0);
    byte[] pixels = [0, 1, 2, 3, 4, 1, 2, 3, 4, 5, 2, 3, 4, 5, 0];
    pixels.CopyTo(data, 13 + 1024);
    return data;
  }

  private static byte[] _Gd1(int width, int height, int count, int transparent, byte[] pixels) {
    var data = new byte[7 + 768 + pixels.Length];
    BinaryPrimitives.WriteUInt16BigEndian(data, (ushort)width);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), (ushort)height);
    data[4] = (byte)count;
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(5), (ushort)transparent);
    _Gd1Colours.CopyTo(data, 7);
    pixels.CopyTo(data, 7 + 768);
    return data;
  }

  /// <summary>libgd's pixels as RGBA the way gd_png.c exports them, the transparent colour or index cleared.</summary>
  private static byte[] _AsRgba(byte[] libgd, Func<int, bool> isTransparent) {
    var rgba = new byte[libgd.Length];
    for (var i = 0; i < libgd.Length; i += 4) {
      libgd.AsSpan(i, 3).CopyTo(rgba.AsSpan(i));
      rgba[i + 3] = isTransparent(i / 4) ? (byte)0 : GdFile.ToEightBitAlpha(libgd[i + 3]);
    }

    return rgba;
  }

  private static void _AssertMatchesLibGd(byte[] data, string libgd, Func<int, bool> isTransparent) {
    var image = GdFile.ToRawImage(GdReader.FromSpan(data));
    Assert.That(image.ToRgba32(), Is.EqualTo(_AsRgba(Convert.FromBase64String(libgd), isTransparent)));
  }

  [Test]
  [Category("Conformance")]
  public void Gd2Palette_MatchesLibGd() {
    var data = _PaletteGd();
    var file = GdReader.FromSpan(data);
    Assert.Multiple(() => {
      Assert.That(file.Variant, Is.EqualTo(GdVariant.Gd2Palette));
      Assert.That((file.Width, file.Height, file.ColorsTotal, file.TransparentIndex), Is.EqualTo((5, 3, 6, 5)));
      Assert.That(file.Palette[2 * 4 + 3], Is.EqualTo(63));
    });
    byte[] indices = [0, 1, 2, 3, 4, 1, 2, 3, 4, 5, 2, 3, 4, 5, 0];
    _AssertMatchesLibGd(data, _PALETTE_LIBGD, i => indices[i] == 5);
    Assert.That(GdFile.ToRawImage(file).Format, Is.EqualTo(PixelFormat.Indexed8));
  }

  [Test]
  [Category("Conformance")]
  public void Gd2TrueColor_MatchesLibGd() => _AssertMatchesLibGd(Convert.FromBase64String(_RGBA_GD), _RGBA_LIBGD, _ => false);

  [Test]
  [Category("Conformance")]
  public void Gd2TrueColorTransparentColour_MatchesLibGd() {
    var data = Convert.FromBase64String(_TRNS_GD);
    Assert.That(GdReader.FromSpan(data).Transparent, Is.EqualTo(0x000000FF));
    int[] blue = [0, 2, 4];
    _AssertMatchesLibGd(data, _TRNS_LIBGD, blue.Contains);
  }

  [Test]
  [Category("Conformance")]
  public void Gd1_MatchesLibGd() {
    byte[] pixels = [0, 1, 2, 3, 2, 1];
    var data = _Gd1(3, 2, 4, 1, pixels);
    var file = GdReader.FromSpan(data);
    Assert.That((file.Variant, file.TransparentIndex), Is.EqualTo((GdVariant.Gd1Palette, 1)));
    _AssertMatchesLibGd(data, _GD1_LIBGD, i => pixels[i] == 1);
  }

  [Test]
  [Category("Conformance")]
  public void Gd1WithoutTransparency_MatchesLibGd() {
    var data = _Gd1(2, 2, 3, GdReader.Gd1NoTransparency, [0, 1, 2, 0]);
    Assert.That(GdReader.FromSpan(data).TransparentIndex, Is.EqualTo(-1));
    _AssertMatchesLibGd(data, _GD1_NONE_LIBGD, _ => false);
  }

  [Test]
  [Category("Conformance")]
  public void Writer_MatchesPngToGdByteForByte() {
    var png = PngFile.ToRawImage(PngReader.FromBytes(Convert.FromBase64String(_RGBA_PNG)));
    Assert.That(GdWriter.ToBytes(GdFile.FromRawImage(png)), Is.EqualTo(Convert.FromBase64String(_RGBA_GD)));
  }

  [Test]
  [Category("Unit")]
  public void EveryVariant_RewritesToTheSameBytes() {
    foreach (var data in new[] { _PaletteGd(), Convert.FromBase64String(_RGBA_GD), Convert.FromBase64String(_TRNS_GD), _Gd1(3, 2, 4, 1, [0, 1, 2, 3, 2, 1]), _Gd1(2, 2, 3, 257, [0, 1, 2, 0]) })
      Assert.That(GdWriter.ToBytes(GdReader.FromSpan(data)), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void Indexed_RoundTripsAsPalette() {
    var image = new RawImage {
      Width = 3, Height = 2, Format = PixelFormat.Indexed8, PixelData = [0, 1, 2, 2, 1, 0],
      Palette = [1, 2, 3, 4, 5, 6, 7, 8, 9], PaletteCount = 3, AlphaTable = [255, 0, 255],
    };
    var file = GdReader.FromSpan(GdWriter.ToBytes(GdFile.FromRawImage(image)));
    var back = GdFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That(file.Variant, Is.EqualTo(GdVariant.Gd2Palette));
      Assert.That(back.PixelData, Is.EqualTo(image.PixelData));
      Assert.That(back.Palette, Is.EqualTo(image.Palette));
      Assert.That(back.AlphaTable, Is.EqualTo(image.AlphaTable));
    });
  }

  [Test]
  [Category("Unit")]
  public void TrueColour_RoundTripsWithSevenBitAlpha() {
    var rgba = new byte[7 * 5 * 4];
    for (var i = 0; i < rgba.Length; ++i)
      rgba[i] = (byte)(i * 37);
    var image = new RawImage { Width = 7, Height = 5, Format = PixelFormat.Rgba32, PixelData = rgba };
    var back = GdFile.ToRawImage(GdReader.FromSpan(GdWriter.ToBytes(GdFile.FromRawImage(image)))).ToRgba32();
    for (var i = 0; i < rgba.Length; ++i)
      if (i % 4 == 3)
        Assert.That(back[i], Is.EqualTo(GdFile.ToEightBitAlpha(GdFile.ToGdAlpha(rgba[i]))), $"alpha at {i}");
      else
        Assert.That(back[i], Is.EqualTo(rgba[i]), $"colour at {i}");
  }

  [Test]
  [Category("Unit")]
  public void ImageInfo_AgreesWithDecode() {
    foreach (var data in new[] { _PaletteGd(), Convert.FromBase64String(_RGBA_GD), _Gd1(3, 2, 4, 1, [0, 1, 2, 3, 2, 1]) }) {
      var info = GdReader.ReadImageInfo(data.AsSpan(0, 16))!.Value;
      var file = GdReader.FromSpan(data);
      Assert.That((info.Width, info.Height, info.BitsPerPixel), Is.EqualTo((file.Width, file.Height, file.IsTrueColor ? 32 : 8)));
    }
  }

  [Test]
  [Category("Unit")]
  public void Registry_DetectsGd2BySignatureAndWrites() {
    Assert.That(FormatRegistry.DetectFromBytes(_PaletteGd()), Is.EqualTo(ImageFormat.Gd));
    Assert.That(FormatRegistry.DetectFromBytes(Convert.FromBase64String(_RGBA_GD)), Is.EqualTo(ImageFormat.Gd));
    Assert.That(FormatRegistry.DetectFromExtension(".gd"), Is.EqualTo(ImageFormat.Gd));
    Assert.That(FormatRegistry.SupportedWriteFormats.Select(e => e.Format), Does.Contain(ImageFormat.Gd));
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Bmp)]
  [Category("Unit")]
  public void ForeignPicture_IsNotClaimed(ImageFormat format) {
    var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[8 * 8 * 3] };
    var data = FormatRegistry.Write(picture, format)!;
    Assert.That(GdReader.MatchesGd2Header(data), Is.Null);
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.Not.EqualTo(ImageFormat.Gd));
  }

  [Test]
  [Category("Unit")]
  public void MalformedHeaders_AreRefused() {
    // libgd's crafted_num_colors.gd: a palette claiming 0xDEAD colours.
    var crafted = _PaletteGd();
    crafted[7] = 0xDE;
    crafted[8] = 0xAD;
    var contradiction = Convert.FromBase64String(_RGBA_GD);
    contradiction[6] = 0;
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => GdReader.FromSpan(crafted));
      Assert.Throws<InvalidDataException>(() => GdReader.FromSpan(contradiction));
      Assert.Throws<InvalidDataException>(() => GdReader.FromSpan([0xFF, 0xFE, 0, 0, 0, 1, 1, 0xFF, 0xFF, 0xFF, 0xFF]));
      Assert.Throws<InvalidDataException>(() => GdReader.FromSpan([0xFF, 0xFF, 0]));
      Assert.That(GdReader.MatchesGd2Header(crafted), Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefusedBeforeAllocating() {
    var full = Convert.FromBase64String(_RGBA_GD);
    for (var length = 0; length < full.Length; ++length)
      Assert.Throws<InvalidDataException>(() => GdReader.FromSpan(full.AsSpan(0, length)), $"length {length}");

    // 65535x65535 truecolour claims 16 GiB with nothing behind it.
    byte[] huge = [0xFF, 0xFE, 0xFF, 0xFF, 0xFF, 0xFF, 1, 0xFF, 0xFF, 0xFF, 0xFF, 0];
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => GdReader.FromSpan(huge));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void Gd1Width_ThatWouldReadAsASignature_IsRefusedByTheWriter() {
    var file = GdReader.FromSpan(_Gd1(2, 2, 3, 257, [0, 1, 2, 0])) with { Width = 0xFFFE, PixelData = new byte[0xFFFE * 2] };
    Assert.Throws<ArgumentException>(() => GdWriter.ToBytes(file));
  }

  [Test]
  [Category("Conformance")]
  public void WrittenFiles_ReadBackByLibGd() {
    var dump = Environment.GetEnvironmentVariable("GD_DUMP");
    if (string.IsNullOrWhiteSpace(dump) || !File.Exists(dump))
      Assert.Inconclusive("Set GD_DUMP to the gdImageCreateFromGd harness described in SPEC.md.");

    var rgba = new byte[9 * 4 * 4];
    for (var i = 0; i < rgba.Length; ++i)
      rgba[i] = (byte)(i * 53 + 7);
    var pictures = new[] {
      new RawImage { Width = 9, Height = 4, Format = PixelFormat.Rgba32, PixelData = rgba },
      new RawImage { Width = 3, Height = 2, Format = PixelFormat.Indexed8, PixelData = [0, 1, 2, 2, 1, 0], Palette = [1, 2, 3, 4, 5, 6, 7, 8, 9], PaletteCount = 3, AlphaTable = [255, 0, 128] },
    };

    var directory = Directory.CreateTempSubdirectory("gdoracle");
    try {
      foreach (var picture in pictures) {
        var written = GdWriter.ToBytes(GdFile.FromRawImage(picture));
        var input = Path.Combine(directory.FullName, "in.gd");
        var output = Path.Combine(directory.FullName, "out.raw");
        File.WriteAllBytes(input, written);
        using var process = Process.Start(new ProcessStartInfo(dump, [input, output]) { RedirectStandardOutput = true })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.Zero, "libgd refused what this writer produced");
        var ours = GdFile.ToRawImage(GdReader.FromSpan(written)).ToRgba32();
        Assert.That(ours, Is.EqualTo(_AsRgba(File.ReadAllBytes(output), _ => false)));
      }
    } finally {
      directory.Delete(true);
    }
  }
}
