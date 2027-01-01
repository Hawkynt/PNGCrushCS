using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Png;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Sng.Tests;

/// <summary>Scriptable Network Graphics, held to what <c>sng</c> 1.1.2 makes of the same texts.</summary>
[TestFixture]
public sealed class SngFileTests {

  private static string _PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "SngFixtures", name);

  private static PngFile _Parse(string text) => SngReader.FromBytes(Encoding.Latin1.GetBytes("#SNG:\n" + text)).Picture;

  private static string _Write(PngFile picture) => Encoding.Latin1.GetString(SngWriter.ToBytes(new() { Picture = picture }));

  /// <summary>A picture of one grey pixel with this block before it.</summary>
  private static PngFile _WithBlock(string block) => _Parse($"IHDR {{width 1 height 1 bitdepth 8}} {block} IMAGE {{pixels hex 80}}");

  private static string _Hex(byte[]? data) => Convert.ToHexStringLower(data ?? []);

  private static IEnumerable<PngChunk> _ChunksOf(PngFile picture)
    => new[] { picture.ChunksBeforePlte, picture.ChunksBetweenPlteAndIdat, picture.ChunksAfterIdat }.SelectMany(static chunks => chunks ?? []);

  /// <summary>Chunks in a stable order; those with a compressed part, which every program packs its own way, only by name.</summary>
  private static string[] _Described(PngFile picture, params string[] without)
    => [.. _ChunksOf(picture).Where(chunk => !without.Contains(chunk.Type)).Select(static chunk => chunk.Type + (chunk.Type is "zTXt" or "iCCP" ? "" : " " + _Hex(chunk.Data))).Order(StringComparer.Ordinal)];

  private static void _AssertSame(PngFile actual, PngFile expected) {
    Assert.That((actual.Width, actual.Height, actual.BitDepth, actual.ColorType), Is.EqualTo((expected.Width, expected.Height, expected.BitDepth, expected.ColorType)));
    if (expected.ColorType == PngColorType.Palette)
      Assert.That(actual.Palette, Is.EqualTo(expected.Palette));
    Assert.That(actual.Transparency, Is.EqualTo(expected.Transparency));
    Assert.That(PngFile.ToRawImage(actual).PixelData, Is.EqualTo(PngFile.ToRawImage(expected).PixelData));
  }

  // ---- against sng ----

  [TestCase("all-chunks")]
  [TestCase("basn3p08-trns")]
  [TestCase("forms")]
  [Category("Conformance")]
  public void GivenAText_WhenRead_ThenItIsThePictureSngMakes(string name) {
    var actual = SngReader.FromFile(new(_PathOf(name + ".sng"))).Picture;
    var expected = PngReader.FromFile(new(_PathOf(name + ".png")));
    _AssertSame(actual, expected);
    Assert.That(actual.InterlaceMethod, Is.EqualTo(expected.InterlaceMethod));

    // For sRGB the program puts the gamma of sRGB in place of the stated one. libpng stores .002 for 0.002.
    string[] without = name == "all-chunks" ? ["gAMA", "sCAL"] : [];
    Assert.That(_Described(actual, without), Is.EqualTo(_Described(expected, without)));
  }

  [Test]
  [Category("Conformance")]
  public void GivenPngSuite_WhenWritten_ThenSngMakesTheSamePictures() {
    var folder = Directory.CreateTempSubdirectory("sng");
    try {
      var expected = new Dictionary<string, PngFile>();
      foreach (var path in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "PngSuite"), "*.png").Where(static path => Path.GetFileName(path)[0] != 'x')) {
        var name = Path.GetFileNameWithoutExtension(path);
        expected[name] = PngReader.FromFile(new(path));
        File.WriteAllText(Path.Combine(folder.FullName, name + ".sng"), _Write(expected[name]), Encoding.Latin1);
      }

      Assert.That(expected, Has.Count.GreaterThan(100));
      var output = new StringBuilder();
      foreach (var part in expected.Keys.Chunk(50)) {
        using var process = ExternalTool.StartOrIgnore("sng", string.Join(' ', part.Select(name => $"\"{Path.Combine(folder.FullName, name + ".sng")}\"")));
        output.Append(process.StandardError.ReadToEnd());
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.Zero, output.ToString());
      }

      Assert.Multiple(() => {
        foreach (var (name, picture) in expected) {
          var actual = PngReader.FromFile(new(Path.Combine(folder.FullName, name + ".png")));
          _AssertSame(actual, picture);
          Assert.That(_Described(actual), Is.EqualTo(_Described(picture)), name);
        }
      });
    } finally {
      folder.Delete(true);
    }
  }

  // ---- the text ----

  [Test]
  [Category("Unit")]
  public void GivenStrings_WhenRead_ThenTheirEscapesAreTheBytesSngReads()
    => Assert.That(_Hex(_WithBlock("""private "abCd" { "\x41\101\0101\n\65c\t\q" 'z"' "\^A" }""").ChunksBeforePlte![0].Data), Is.EqualTo("416508310a416309717a2201"));

  [TestCase("base64 019AZaz+/", "0001090a23243d3e3f")]
  [TestCase("hex 0 1 # comment 77\n aB;", "01ab")]
  [TestCase("\"a;}#\" \"b\"", "613b7d2362")]
  [Category("Unit")]
  public void GivenData_WhenRead_ThenItHasTheseBytes(string data, string expected)
    => Assert.That(_Hex(_WithBlock($"private abCd {{{data}}}").ChunksBeforePlte![0].Data), Is.EqualTo(expected));

  [TestCase("red", 0xFF0000)]
  [TestCase("dark slate gray", 0x2F4F4F)]
  [TestCase("DarkSlateGray1", 0x97FFFF)]
  [TestCase("darkslategray4", 0x528B8B)]
  [TestCase("gray50", 0x7F7F7F)]
  [TestCase("web green", 0x008000)]
  [TestCase("violet red", 0xD02090)]
  [Category("Unit")]
  public void GivenTheNameOfAColour_WhenRead_ThenItIsThatOfX11(string name, int expected)
    => Assert.That(_Hex(_Parse($"IHDR {{width 1 height 1 bitdepth 8 using color palette}} PLTE {{\"{name}\"}} IMAGE {{pixels hex 00}}").Palette), Is.EqualTo(expected.ToString("x6")));

  // ---- pixels ----

  [TestCase("P3 2 1 255 1 2 3 4 5 255", 8, "0102030405ff")]
  [TestCase("P3 2 1 65535 1 2 3 4 5 60000", 16, "00010002000300040005ea60")]
  [Category("Unit")]
  public void GivenPixelsInNumbers_WhenRead_ThenTheyAreStoredAsTheyStand(string data, int depth, string expected)
    => Assert.That(_Hex(_Parse($"IHDR {{width 2 height 1 bitdepth {depth} using color}} IMAGE {{pixels {data}}}").PixelData![0]), Is.EqualTo(expected));

  [TestCase(1, "base64 1010101011", "aac0")]
  [TestCase(1, "P1 10 1 1010101011", "aac0")]
  [TestCase(1, "hex aac0", "aac0")]
  [TestCase(2, "base64 0123012301", "1b1b10")]
  [TestCase(2, "hex 1b1b10", "1b1b10")]
  [TestCase(4, "base64 0123456789", "0123456789")]
  [TestCase(4, "hex 0123456789", "0123456789")]
  [Category("Unit")]
  public void GivenPixelsBelowEightBits_WhenRead_ThenTheyMayBePackedOrNot(int depth, string data, string expected)
    => Assert.That(_Hex(_Parse($"IHDR {{width 10 height 1 bitdepth {depth} using grayscale}} IMAGE {{pixels {data}}}").PixelData![0]), Is.EqualTo(expected));

  [TestCase("01 00 01", "80 00 80")]
  [TestCase("80 00 80", "80 00 80")]
  [Category("Unit")]
  public void GivenAPictureOnePixelWide_WhenRead_ThenTheValuesTellWhetherItIsPacked(string data, string expected)
    => Assert.That(string.Join(' ', _Parse($"IHDR {{width 1 height 3 bitdepth 1}} IMAGE {{pixels hex {data}}}").PixelData!.Select(_Hex)), Is.EqualTo(expected));

  // The expected bytes are those of png_write_png in libpng 1.6.59.
  [TestCase("color", 8, "red 5 green 6 blue 5", "bgr", "010203 040506", "030201060504")]
  [TestCase("color", 8, "red 5 green 6 blue 5", "shift+bgr", "010203 040506", "180808311421")]
  [TestCase("color alpha", 8, "", "swap_alpha invert_alpha", "01020304 a0b0c0d0", "020304feb0c0d05f")]
  [TestCase("color alpha", 16, "", "swap_endian", "0102030405060708 a0b0c0d0e0f01122", "0201040306050807b0a0d0c0f0e02211")]
  [TestCase("grayscale alpha", 8, "", "invert_mono", "0102 a0b0", "fe025fb0")]
  [TestCase("color", 8, "", "strip_filler", "01020304 a0b0c0d0", "020304b0c0d0")]
  [TestCase("grayscale", 4, "gray 1", "packswap invert_mono shift", "10", "f0")]
  [TestCase("grayscale", 4, "", "identity", "12", "12")]
  [Category("Unit")]
  public void GivenOptions_WhenRead_ThenThePixelsAreTransformedAsLibpngDoes(string kind, int depth, string significant, string options, string data, string expected) {
    var bits = significant.Length == 0 ? "" : $"sBIT {{{significant}}}";
    Assert.That(_Hex(_Parse($"IHDR {{width 2 height 1 bitdepth {depth} using {kind}}} {bits} IMAGE {{options {options} pixels hex {data}}}").PixelData![0]), Is.EqualTo(expected));
  }

  [TestCase("basn3p04.png")]
  [TestCase("basi6a16.png")]
  [Category("Unit")]
  public void GivenCompressedRows_WhenRead_ThenTheyAreThoseOfThePng(string name) {
    var data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "PngSuite", name));
    var expected = PngReader.FromBytes(data);
    var text = new StringBuilder(_Write(expected));
    var blocks = new StringBuilder();
    for (var at = 8; at < data.Length;) {
      var length = data[at + 2] << 8 | data[at + 3];
      if (data.AsSpan(at + 4, 4).SequenceEqual("IDAT"u8))
        blocks.Append("IDAT { hex ").Append(Convert.ToHexString(data, at + 8, length)).Append(" }\n");
      at += length + 12;
    }

    var whole = text.ToString();
    var image = whole.IndexOf("IMAGE {", StringComparison.Ordinal);
    var actual = SngReader.FromBytes(Encoding.Latin1.GetBytes(whole[..image] + blocks)).Picture;
    Assert.That(actual.InterlaceMethod, Is.EqualTo(expected.InterlaceMethod));
    _AssertSame(actual, expected);
  }

  // ---- chunks ----

  [TestCase("gIFg {disposal 1 input 0 delay 0.29}", "gIFg 0100001d")]
  [TestCase("gIFx {identifier \"NETSCAPE\" code \"2.0\" data hex 010000}", "gIFx 4e45545343415045322e30010000")]
  [TestCase("oFFs {xoffset -5 yoffset 7 unit micrometers}", "oFFs fffffffb0000000701")]
  [TestCase("pHYs {xpixels 1 ypixels 2}", "pHYs 000000010000000200")]
  [TestCase("pHYs {xpixels: 1; ypixels: 2; per: meter;}", "pHYs 000000010000000201")]
  [TestCase("sPLT {name \"n\" depth 16 \"red\" 1 2 (3,4,5) 6 7}", "sPLT 6e0010ffff000000000001000200030004000500060007")]
  [TestCase("iTXt {language \"de\" keyword \"k\" translated \"\\xc3\\x9c\" text \"t\"}", "iTXt 6b000000646500c39c0074")]
  [TestCase("sBIT {gray 5}", "sBIT 05")]
  [TestCase("sBIT {}", "")]
  [TestCase("tEXt {keyword \"k\"}", "")]
  [Category("Unit")]
  public void GivenABlock_WhenRead_ThenItIsThisChunk(string block, string expected)
    => Assert.That(string.Join('|', _ChunksOf(_WithBlock(block)).Select(static chunk => $"{chunk.Type} {_Hex(chunk.Data)}")), Is.EqualTo(expected));

  [Test]
  [Category("Unit")]
  public void GivenTextsAProfileAndAResolution_WhenRead_ThenTheyAreTheMetadataOfThePicture() {
    var picture = SngFile.ToRawImage(new() {
      Picture = _WithBlock("pHYs {xpixels 11811 ypixels 11811 per meter} zTXt {keyword \"Author\" text \"\\xe4\"} iCCP {name \"p\" profile hex 010203}"),
    });
    Assert.That(picture.Metadata!.DpiX, Is.EqualTo(300).Within(0.01));
    Assert.That(picture.Metadata.IccProfile, Is.EqualTo(new byte[] { 1, 2, 3 }));
    Assert.That(picture.Metadata.TextEntries.Single(), Is.EqualTo(new TextMetadataEntry("Author", "ä", PreferCompression: true)));
  }

  // ---- writing ----

  [Test]
  [Category("Unit")]
  public void GivenChunksOfEveryKind_WhenWrittenAndRead_ThenNoneChanges() {
    static PngChunk Chunk(string type, string hex) => new(type, Convert.FromHexString(hex));

    var picture = _WithBlock("") with {
      ChunksBeforePlte = [
        Chunk("gAMA", "0000b18f"), Chunk("sRGB", "00"), Chunk("sBIT", "05"), Chunk("cHRM", "00007a26000080840000fa00000080e8000075300000ea6000003a9800001770"),
        Chunk("bKGD", "004d"), Chunk("oFFs", "fffffffb0000000001"), Chunk("oFFs", "000000050000000700"), Chunk("pCAL", "6300000000000000ffff00024b0030003165"), Chunk("sCAL", "0131652d350032"),
        Chunk("sPLT", "650008"), Chunk("eXIf", "49492a00"), Chunk("gAMA", "00"),
      ],
      ChunksAfterIdat = [
        Chunk("tEXt", "6b00"), Chunk("tEXt", "6b00e4220a015c"), Chunk("iTXt", "584d4c00000000003c783e"), Chunk("zTXt", "6b0000ffff"),
        Chunk("tIME", "07eb01010f0000"), Chunk("tIME", "07eb00000f0000"), Chunk("gIFx", "4e45545343415045322e30010000"), Chunk("juNk", ""),
      ],
    };
    var text = _Write(picture);
    var actual = SngReader.FromBytes(Encoding.Latin1.GetBytes(text)).Picture;
    Assert.That(_Described(actual), Is.EqualTo(_Described(picture)), text);

    // What sng would refuse stands in a private block.
    Assert.That(text, Does.Contain("private \"iTXt\"").And.Contain("private \"oFFs\"").And.Contain("private \"sCAL\""));
    Assert.That(text, Does.Contain("text: \"\\xe4\\\"\\n\\x01\\\\\";"));
  }

  [TestCase(PixelFormat.Indexed1)]
  [TestCase(PixelFormat.Indexed4)]
  [TestCase(PixelFormat.Indexed8)]
  [TestCase(PixelFormat.Gray8)]
  [TestCase(PixelFormat.Gray16)]
  [TestCase(PixelFormat.GrayAlpha16)]
  [TestCase(PixelFormat.Rgb24)]
  [TestCase(PixelFormat.Rgba32)]
  [TestCase(PixelFormat.Rgb48)]
  [TestCase(PixelFormat.Rgba64)]
  [Category("Integration")]
  public void GivenAPicture_WhenWrittenAndRead_ThenItIsTheSame(PixelFormat format) {
    const int width = 11, height = 5;
    var pixels = new byte[(width * height * RawImage.BitsPerPixel(format) + 7) / 8];
    new Random(1028).NextBytes(pixels);
    var isIndexed = format is PixelFormat.Indexed1 or PixelFormat.Indexed4 or PixelFormat.Indexed8;
    var colors = format switch { PixelFormat.Indexed1 => 2, PixelFormat.Indexed4 => 16, _ => 256 };
    var palette = new byte[colors * 3];
    new Random(3).NextBytes(palette);
    var image = new RawImage {
      Width = width, Height = height, Format = format, PixelData = pixels,
      Palette = isIndexed ? palette : null, PaletteCount = isIndexed ? colors : 0, AlphaTable = isIndexed ? [0, 128] : null,
    };
    var data = SngWriter.ToBytes(SngFile.FromRawImage(image));
    var actual = SngFile.ToRawImage(SngReader.FromBytes(data));
    Assert.That(PixelConverter.Convert(actual, PixelFormat.Rgba64).PixelData, Is.EqualTo(PixelConverter.Convert(image, PixelFormat.Rgba64).PixelData));
    Assert.That((SngFile.ReadImageInfo(data)?.Width, SngFile.ReadImageInfo(data)?.Height), Is.EqualTo((width, height)));
    if (format == PixelFormat.Indexed4)
      Assert.That(Encoding.ASCII.GetString(data), Does.Match("pixels base64\n(?:[0-9A-F]{11}\n){5}}"));
  }

  [Test]
  [Category("Unit")]
  public void GivenTheFirstBytes_WhenDetected_ThenItIsSng()
    => Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(_PathOf("forms.sng"))), Is.EqualTo(ImageFormat.Sng));

  // ---- what is no picture ----

  [TestCase("")]
  [TestCase("IMAGE {pixels hex 00}")]
  [TestCase("IHDR {width 1 height 1 bitdepth 8}")]
  [TestCase("IHDR {width 1 height 1 bitdepth 8")]
  [TestCase("IHDR {width 1 height 1 bitdepth 3} IMAGE {pixels hex 00}")]
  [TestCase("IHDR {width 0 height 1 bitdepth 8} IMAGE {pixels hex 00}")]
  [TestCase("IHDR {width 1 height 1 bitdepth 8 using color palette alpha} IMAGE {pixels hex 00}")]
  [TestCase("IHDR {width 1 height 1 bitdepth 8 using color palette} IMAGE {pixels hex 00}")]
  [TestCase("IHDR {width 2147483647 height 2147483647 bitdepth 16 using color alpha} IMAGE {pixels hex 00}")]
  [TestCase("IHDR {width 2 height 1 bitdepth 8} IMAGE {pixels hex 00}")]
  [TestCase("IHDR {width 2 height 1 bitdepth 8} IMAGE {pixels P1 1 2 00}")]
  [TestCase("IHDR {width 1 height 1 bitdepth 8} IMAGE {pixels hex 00")]
  [TestCase("IHDR {width 1 height 1 bitdepth 8} IMAGE {pixels \"0")]
  [TestCase("IHDR {width 1 height 1 bitdepth 8} IMAGE {pixels \"0\n\"}")]
  [TestCase("IHDR {width 1 height 1 bitdepth 8} IMAGE {pixels hex 0g}")]
  [TestCase("IHDR {width 1 height 1 bitdepth 8} IMAGE {pixels hex 00} IMAGE {pixels hex 00}")]
  [TestCase("IHDR {width 1 height 1 bitdepth 8} IMAGE {pixels hex 00} IDAT {hex 00}")]
  [TestCase("IHDR {width 1 height 1 bitdepth 8} gAMA {red} IMAGE {pixels hex 00}")]
  [TestCase("IHDR {width 1 height 1 bitdepth 8} private")]
  [TestCase("IHDR {width 1 height 1 bitdepth 8} abcd {} IMAGE {pixels hex 00}")]
  [Category("Unit")]
  public void GivenATextThatIsNoPicture_WhenRead_ThenItIsRefused(string text)
    => Assert.Throws<InvalidDataException>(() => _Parse(text));
}
