using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Hashing;
using System.Linq;
using System.Text;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Png.Tests;

/// <summary>
/// The reader held to Willem van Schaik's PngSuite, and to libpng's verdict on PLTE chunks that are
/// missing, misplaced, repeated or malformed.
/// </summary>
/// <remarks>
/// The PLTE verdicts are libpng 1.6's, as ImageMagick 7.1.2 reports them through it and as pngcheck
/// agrees: a palette picture without a PLTE before its first IDAT, a second PLTE, or a palette
/// picture's PLTE that is not 1 to 256 whole entries is an error ("Missing PLTE before IDAT",
/// "duplicate", "invalid"). A PLTE in a greyscale picture, where the specification forbids it, and
/// a PLTE after the image data in a truecolour one, where it is merely late, are warnings: libpng
/// ignores the chunk and decodes the picture.
/// </remarks>
[TestFixture]
public sealed class PngSuiteTests {

  private static string _SuiteDirectory => Path.Combine(TestContext.CurrentContext.TestDirectory, "PngSuite");

  private static IEnumerable<string> _Files(Func<string, bool> predicate)
    => Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "PngSuite"), "*.png")
      .Select(Path.GetFileName)
      .Where(name => predicate(name!))
      .OrderBy(name => name, StringComparer.Ordinal)!;

  private static IEnumerable<string> _InvalidFiles() => _Files(name => name.StartsWith('x'));

  // PngSuite.png is the suite's own logo, not one of its test files.
  private static IEnumerable<string> _ValidFiles() => _Files(name => !name.StartsWith('x') && name != "PngSuite.png");

  // Grey and truecolour pictures whose tRNS names a transparent colour. The colour key is not yet
  // applied when a picture is converted, so these are left out of the pixel comparison until it is.
  private static readonly HashSet<string> _ColourKeyed = [
    "tbbn0g04.png", "tbbn2c16.png", "tbgn2c16.png", "tbrn2c08.png", "tbwn0g16.png",
  ];

  private static IEnumerable<string> _ComparableFiles() => _ValidFiles().Where(name => !_ColourKeyed.Contains(name));

  private static byte[] _Read(string name) => File.ReadAllBytes(Path.Combine(_SuiteDirectory, name));

  [Test]
  [Category("Unit")]
  [TestCaseSource(nameof(_InvalidFiles))]
  public void InvalidSuiteFile_IsRefused(string name)
    => Assert.Throws<InvalidDataException>(() => PngReader.FromBytes(_Read(name)));

  [Test]
  [Category("Unit")]
  [TestCaseSource(nameof(_ValidFiles))]
  public void ValidSuiteFile_Decodes(string name) {
    var file = PngReader.FromBytes(_Read(name));

    // The "s" files are squares whose edge the next two digits give.
    if (name.StartsWith('s')) {
      var size = int.Parse(name.AsSpan(1, 2));
      Assert.That((file.Width, file.Height), Is.EqualTo((size, size)));
    }

    Assert.That(file.PixelData, Is.Not.Null);
    Assert.That(PngFile.ToRawImage(file).ToRgba32(), Has.Length.EqualTo(file.Width * file.Height * 4));
  }

  [Test]
  [Category("Integration")]
  [TestCaseSource(nameof(_ComparableFiles))]
  public void ValidSuiteFile_MatchesLibpngThroughImageMagick(string name) {
    var path = Path.Combine(_SuiteDirectory, name);
    using var magick = ExternalTool.StartOrIgnore("magick", $"\"{path}\" -depth 8 rgba:-");
    using var expectedStream = new MemoryStream();
    magick.StandardOutput.BaseStream.CopyTo(expectedStream);
    magick.WaitForExit();
    Assert.That(magick.ExitCode, Is.Zero, magick.StandardError.ReadToEnd());

    var expected = expectedStream.ToArray();
    var actual = PngFile.ToRawImage(PngReader.FromBytes(_Read(name))).ToRgba32();
    Assert.That(actual, Has.Length.EqualTo(expected.Length));

    // 16-bit samples narrow to 8 by rounding in ImageMagick and may truncate here: one step apart.
    for (var i = 0; i < expected.Length; ++i)
      if (Math.Abs(actual[i] - expected[i]) > 1)
        Assert.Fail($"byte {i} (pixel {i / 4}, channel {i % 4}): expected {expected[i]}, got {actual[i]}");
  }

  [Test]
  [Category("Unit")]
  public void PalettePicture_WithoutPlte_IsRefused() {
    var chunks = _Chunks(_Read("basn3p08.png"));
    chunks.RemoveAll(c => c.Type == "PLTE");
    Assert.Throws<InvalidDataException>(() => PngReader.FromBytes(_Build(chunks)));
  }

  [Test]
  [Category("Unit")]
  public void PalettePicture_WithPlteOnlyAfterIdat_IsRefused() {
    var chunks = _Chunks(_Read("basn3p08.png"));
    var plte = chunks.Single(c => c.Type == "PLTE");
    chunks.Remove(plte);
    chunks.Insert(chunks.FindIndex(c => c.Type == "IEND"), plte);
    Assert.Throws<InvalidDataException>(() => PngReader.FromBytes(_Build(chunks)));
  }

  [Test]
  [Category("Unit")]
  public void SecondPlte_IsRefused() {
    var chunks = _Chunks(_Read("basn3p08.png"));
    var index = chunks.FindIndex(c => c.Type == "PLTE");
    chunks.Insert(index + 1, chunks[index]);
    Assert.Throws<InvalidDataException>(() => PngReader.FromBytes(_Build(chunks)));
  }

  [Test]
  [Category("Unit")]
  [TestCase(0)]
  [TestCase(767)]
  [TestCase(771)]
  public void PalettePicture_WithMalformedPlte_IsRefused(int length) {
    var chunks = _Chunks(_Read("basn3p08.png"));
    var index = chunks.FindIndex(c => c.Type == "PLTE");
    var data = new byte[length];
    chunks[index].Data.AsSpan(0, Math.Min(length, chunks[index].Data.Length)).CopyTo(data);
    chunks[index] = ("PLTE", data);
    Assert.Throws<InvalidDataException>(() => PngReader.FromBytes(_Build(chunks)));
  }

  [Test]
  [Category("Unit")]
  [TestCase("basn0g08.png")]
  [TestCase("basn4a08.png")]
  [TestCase("basn0g16.png")]
  public void GreyscalePicture_WithPlte_IgnoresIt(string name) {
    var original = _Read(name);
    var chunks = _Chunks(original);
    chunks.Insert(chunks.FindIndex(c => c.Type == "IDAT"), _Chunks(_Read("basn3p08.png")).Single(c => c.Type == "PLTE"));

    var file = PngReader.FromBytes(_Build(chunks));

    Assert.That(file.Palette, Is.Null);
    Assert.That(file.PixelData, Is.EqualTo(PngReader.FromBytes(original).PixelData));
  }

  [Test]
  [Category("Unit")]
  public void TruecolourPicture_WithPlteBeforeIdat_KeepsItAsSuggestedPalette() {
    var chunks = _Chunks(_Read("basn2c08.png"));
    var plte = _Chunks(_Read("basn3p08.png")).Single(c => c.Type == "PLTE");
    chunks.Insert(chunks.FindIndex(c => c.Type == "IDAT"), plte);

    var file = PngReader.FromBytes(_Build(chunks));

    Assert.That(file.Palette, Is.EqualTo(plte.Data));
    Assert.That(file.PaletteCount, Is.EqualTo(plte.Data.Length / 3));
  }

  [Test]
  [Category("Unit")]
  public void TruecolourPicture_WithPlteAfterIdat_IgnoresIt() {
    var original = _Read("basn2c08.png");
    var chunks = _Chunks(original);
    chunks.Insert(chunks.FindIndex(c => c.Type == "IEND"), _Chunks(_Read("basn3p08.png")).Single(c => c.Type == "PLTE"));

    var file = PngReader.FromBytes(_Build(chunks));

    Assert.That(file.Palette, Is.Null);
    Assert.That(file.PixelData, Is.EqualTo(PngReader.FromBytes(original).PixelData));
  }

  [Test]
  [Category("Unit")]
  public void AncillaryChunk_WithBadCrc_IsDropped() {
    var chunks = _Chunks(_Read("basn2c08.png"));
    chunks.Insert(chunks.FindIndex(c => c.Type == "IDAT"), ("teXt", "a\0b"u8.ToArray()));
    var bytes = _Build(chunks);
    var textOffset = bytes.AsSpan().IndexOf("teXt"u8);
    bytes[textOffset + 4 + 3 + 3] ^= 0xFF; // damage the CRC

    var file = PngReader.FromBytes(bytes);

    var kept = (file.ChunksBeforePlte ?? []).Concat(file.ChunksBetweenPlteAndIdat ?? []).Concat(file.ChunksAfterIdat ?? []);
    Assert.That(kept.Select(c => c.Type), Has.None.EqualTo("teXt"));
  }

  private static List<(string Type, byte[] Data)> _Chunks(byte[] png) {
    var chunks = new List<(string, byte[])>();
    for (var offset = 8; offset < png.Length;) {
      var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset));
      chunks.Add((Encoding.ASCII.GetString(png, offset + 4, 4), png.AsSpan(offset + 8, length).ToArray()));
      offset += 12 + length;
    }

    return chunks;
  }

  private static byte[] _Build(IEnumerable<(string Type, byte[] Data)> chunks) {
    using var output = new MemoryStream();
    output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
    Span<byte> word = stackalloc byte[4];
    foreach (var (type, data) in chunks) {
      BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
      output.Write(word);
      var typeAndData = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
      output.Write(typeAndData);
      BinaryPrimitives.WriteUInt32BigEndian(word, Crc32.HashToUInt32(typeAndData));
      output.Write(word);
    }

    return output.ToArray();
  }
}
