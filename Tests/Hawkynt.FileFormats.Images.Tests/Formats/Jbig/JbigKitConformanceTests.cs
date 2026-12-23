using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Jbig;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Jbig.Tests;

/// <summary>The JBIG1 codec held to jbigkit, the reference implementation of ITU-T T.82, used as an oracle only.</summary>
/// <remarks>
/// The fixtures are synthetic pictures made for these tests. pbmtojbg (jbigkit 2.x) encoded each
/// one as named below, and jbgtopbm (jbigkit 2.x) decoded the result to the <c>.pbm</c> beside it:
/// <list type="bullet">
/// <item><c>jbigkit-text-stripes</c>: <c>pbmtojbg -q -s 6</c>, three-line template, typical prediction, seven stripes.</item>
/// <item><c>jbigkit-twoline-sdrst</c>: <c>pbmtojbg -q -p 72 -r -s 5</c>, two-line template, typical prediction, every stripe ending in SDRST.</item>
/// <item><c>jbigkit-no-typical-prediction</c>: <c>pbmtojbg -q -p 0 -s 8</c>.</item>
/// <item><c>jbigkit-newlen-comment</c>: <c>pbmtojbg -q -Y 45 -C ...</c>, 30 lines announced as 45 and cut by NEWLEN, plus a COMMENT.</item>
/// <item><c>jbigkit-atmove</c>: <c>pbmtojbg -q -m 20 -s 16</c>, an ATMOVE to tx = 11 in the middle of the first stripe.</item>
/// <item><c>jbigkit-atmove-twoline-delayed</c>: <c>pbmtojbg -q -p 64 -m 20 -s 16 -c</c>, two-line template, ATMOVE at the start of a later stripe.</item>
/// </list>
/// </remarks>
[TestFixture]
public sealed class JbigKitConformanceTests {

  private static readonly string[] _Fixtures = [
    "jbigkit-text-stripes",
    "jbigkit-twoline-sdrst",
    "jbigkit-no-typical-prediction",
    "jbigkit-newlen-comment",
    "jbigkit-atmove",
    "jbigkit-atmove-twoline-delayed",
  ];

  [Test]
  [Category("Unit")]
  [TestCaseSource(nameof(_Fixtures))]
  public void DecodesWhatJbgtopbmDecodes(string name) {
    var (width, height, expected) = _Pbm(_Fixture(name + ".pbm"));

    var image = JbigReader.FromBytes(_Fixture(name + ".jbg"));

    Assert.That((image.Width, image.Height), Is.EqualTo((width, height)));
    Assert.That(_FirstDifferentRow(image.PixelData, expected, width, height), Is.EqualTo(-1));
  }

  [Test]
  [Category("Unit")]
  [TestCaseSource(nameof(_Fixtures))]
  public void ReencodesToTheSamePicture(string name) {
    var (width, height, expected) = _Pbm(_Fixture(name + ".pbm"));

    var image = JbigReader.FromBytes(JbigWriter.Assemble(expected, width, height));

    Assert.That(_FirstDifferentRow(image.PixelData, expected, width, height), Is.EqualTo(-1));
  }

  [Test]
  [Category("Unit")]
  public void WritesASingleLayerSinglePlaneHeader() {
    // DL = D = 0, P = 1, the size, stripes of 2 lines (a 35th of the height, at least 2), the
    // adaptive pixel never moved (MX = MY = 0), typical prediction on; and an SDNORM at the end.
    var bytes = JbigWriter.Assemble(new byte[2 * 4], 16, 4);

    Assert.That(bytes.AsSpan(0, JbigHeader.StructSize).ToArray(), Is.EqualTo(new byte[] {
      0, 0, 1, 0, 0, 0, 0, 16, 0, 0, 0, 4, 0, 0, 0, 2, 0, 0, 0, JbigHeader.OptionTPBON,
    }));
    Assert.That(bytes[^2..], Is.EqualTo(new byte[] { 0xFF, 0x02 }));
    Assert.That(JbigReader.FromBytes(bytes).PixelData, Is.All.EqualTo(0));
  }

  [Test]
  [Category("Unit")]
  public void RefusesDifferentialLayersByName() {
    var bytes = _Fixture("jbigkit-text-stripes.jbg");
    bytes[1] = 2;

    Assert.That(() => JbigReader.FromBytes(bytes), Throws.TypeOf<InvalidDataException>().With.Message.Contains("differential"));
  }

  [Test]
  [Category("Unit")]
  public void RefusesSeveralBitPlanesByName() {
    var bytes = _Fixture("jbigkit-text-stripes.jbg");
    bytes[2] = 2;

    Assert.That(() => JbigReader.FromBytes(bytes), Throws.TypeOf<InvalidDataException>().With.Message.Contains("bit plane"));
  }

  [Test]
  [Category("Unit")]
  public void RefusesAnAbortedStream() {
    var bytes = JbigWriter.Assemble(new byte[8 * 10], 64, 10);
    bytes[^1] = 0x04;

    Assert.That(() => JbigReader.FromBytes(bytes), Throws.TypeOf<InvalidDataException>().With.Message.Contains("ABORT"));
  }

  [Test]
  [Category("Unit")]
  public void RefusesACommentLongerThanTheFile() {
    var bytes = _Fixture("jbigkit-newlen-comment.jbg");
    var at = _IndexOf(bytes, 0xFF, 0x07);
    bytes[at + 2] = 0x7F;

    Assert.That(() => JbigReader.FromBytes(bytes), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void RefusesANewLengthThatGrowsThePicture() {
    var bytes = _Fixture("jbigkit-newlen-comment.jbg");
    var at = _IndexOf(bytes, 0xFF, 0x05);
    bytes[at + 2] = 0x01;

    Assert.That(() => JbigReader.FromBytes(bytes), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void RefusesAnAdaptivePixelMovedBeyondTheHeadersBound() {
    var bytes = _Fixture("jbigkit-atmove.jbg");
    bytes[16] = 10; // MX: the stream moves the pixel 11 columns.

    Assert.That(() => JbigReader.FromBytes(bytes), Throws.TypeOf<InvalidDataException>().With.Message.Contains("adaptive pixel"));
  }

  [Test]
  [Category("Unit")]
  public void RefusesAStreamThatStopsShort() {
    var bytes = _Fixture("jbigkit-text-stripes.jbg");

    Assert.That(() => JbigReader.FromBytes(bytes[..^2]), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => JbigReader.FromBytes(bytes[..40]), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void RefusesAHugePictureInAFewBytesBeforeAllocatingIt() {
    var bytes = _Fixture("jbigkit-text-stripes.jbg");
    bytes[4] = 0x01; // XD = 16 Mi pixels a row, for 40 rows.

    Assert.That(() => JbigReader.FromBytes(bytes), Throws.TypeOf<InvalidDataException>().With.Message.Contains("larger"));
  }

  [Test]
  [Category("Unit")]
  [TestCase("jbigkit-twoline-sdrst")]
  [TestCase("jbigkit-newlen-comment")]
  [TestCase("jbigkit-atmove")]
  public void DamagedStreamsDecodeOrThrowInvalidData(string name) {
    var original = _Fixture(name + ".jbg");
    byte[] damages = [0x01, 0x80, 0xFF];
    foreach (var damage in damages)
      for (var i = 0; i < original.Length; ++i) {
        var bytes = (byte[])original.Clone();
        bytes[i] ^= damage;
        _DecodesOrRefuses(bytes, $"byte {i} ^ {damage:X2}");
      }

    for (var length = 0; length < original.Length; ++length)
      _DecodesOrRefuses(original[..length], $"cut to {length} bytes");
  }

  [Test]
  [Category("Integration")]
  public void ReadsWhatPbmtojbgWrites() {
    // No single-line stripes with the three-line template: for the second line of such a picture
    // pbmtojbg reads the line "two above" from before its bitmap (the allocator's bookkeeping), and
    // jbgtopbm decodes the result only because its own buffer has the same bytes in front of it.
    // A decoder that treats lines above the image as blank, as T.82 says, cannot follow that.
    string[] optionSets = ["-q", "-q -p 0", "-q -p 8 -s 1000", "-q -p 64", "-q -p 72 -s 3", "-q -p 64 -s 1", "-q -s 2", "-q -s 7 -r", "-q -s 1 -r", "-q -m 127 -s 4", "-q -c -m 30 -s 9", "-q -C note -Y {0}"];
    foreach (var (pictureName, width, height, pixels) in _Pictures())
      foreach (var options in optionSets) {
        var arguments = string.Format(options, height + 17);
        var bie = _RunPbmtojbg(_ToPbm(width, height, pixels), arguments);
        var image = JbigReader.FromBytes(bie);
        Assert.That((image.Width, image.Height), Is.EqualTo((width, height)), $"{pictureName}, pbmtojbg {arguments}");
        Assert.That(_FirstDifferentRow(image.PixelData, pixels, width, height), Is.EqualTo(-1), $"{pictureName}, pbmtojbg {arguments}");
      }
  }

  [Test]
  [Category("Integration")]
  public void JbgtopbmReadsWhatThisWrites() {
    foreach (var (pictureName, width, height, pixels) in _Pictures()) {
      var (decodedWidth, decodedHeight, decoded) = _Pbm(_RunJbgtopbm(JbigWriter.Assemble(pixels, width, height)));
      Assert.That((decodedWidth, decodedHeight), Is.EqualTo((width, height)), pictureName);
      Assert.That(_FirstDifferentRow(decoded, pixels, width, height), Is.EqualTo(-1), pictureName);
    }
  }

  [Test]
  [Category("Integration")]
  public void WritesTheSameBitstreamAsPbmtojbgWithTheSameOptions() {
    // Same template, same typical prediction, same stripe height and no adaptive-pixel moves: the
    // coded data after the header has to be the very same bytes.
    foreach (var (pictureName, width, height, pixels) in _Pictures()) {
      var reference = _RunPbmtojbg(_ToPbm(width, height, pixels), "-q -m 0 -p 8 -o 0");
      var ours = JbigWriter.Assemble(pixels, width, height);
      Assert.That(ours[JbigHeader.StructSize..], Is.EqualTo(reference[JbigHeader.StructSize..]), pictureName);
    }
  }

  private static void _DecodesOrRefuses(byte[] bytes, string what) {
    try {
      _ = JbigReader.FromBytes(bytes);
    } catch (InvalidDataException) {
      // Refused, which is one of the two acceptable answers.
    } catch (Exception ex) {
      Assert.Fail($"{what}: {ex.GetType().Name}: {ex.Message}");
    }
  }

  /// <summary>Pictures that exercise the coder: noise, text-like strokes, blank runs, odd widths, many stripes.</summary>
  private static IEnumerable<(string Name, int Width, int Height, byte[] Pixels)> _Pictures() {
    var random = new Random(1234);
    yield return ("noise 203 x 77", 203, 77, _Make(203, 77, (_, _) => random.Next(2) == 1));
    var glyphs = new Dictionary<(int, int), long>();
    yield return ("text 517 x 300", 517, 300, _Make(517, 300, (x, y) => {
      var row = y % 24;
      if (row >= 14 || x / 9 % 7 == 6)
        return false;
      if (!glyphs.TryGetValue((x / 9, y / 24), out var glyph))
        glyphs[(x / 9, y / 24)] = glyph = random.NextInt64();
      return (glyph >> ((row * 9 + x % 9) % 63) & 1) == 1;
    }));
    yield return ("blank 1001 x 333", 1001, 333, _Make(1001, 333, (_, _) => false));
    yield return ("black 37 x 150", 37, 150, _Make(37, 150, (_, _) => true));
    yield return ("bands 90 x 200", 90, 200, _Make(90, 200, (x, y) => y / 40 % 2 == 0 && x % 11 < 4));
    yield return ("one pixel", 1, 1, _Make(1, 1, (_, _) => true));
    yield return ("periodic 300 x 48", 300, 48, _Make(300, 48, (x, y) => (y * 2654435761u >> (x % 11 + 3) & 1) == 1));
  }

  private static byte[] _Make(int width, int height, Func<int, int, bool> black) {
    var bytesPerRow = (width + 7) / 8;
    var pixels = new byte[bytesPerRow * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        if (black(x, y))
          pixels[y * bytesPerRow + (x >> 3)] |= (byte)(0x80 >> (x & 7));

    return pixels;
  }

  private static byte[] _RunPbmtojbg(byte[] pbm, string options) {
    var directory = Directory.CreateTempSubdirectory("jbig-oracle");
    try {
      var source = Path.Combine(directory.FullName, "in.pbm");
      var target = Path.Combine(directory.FullName, "out.jbg");
      File.WriteAllBytes(source, pbm);
      using (var process = ExternalTool.StartOrIgnore("pbmtojbg", $"{options} \"{source}\" \"{target}\"")) {
        var errors = process.StandardError.ReadToEndAsync();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.EqualTo(0), errors.Result);
      }

      return File.ReadAllBytes(target);
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static byte[] _RunJbgtopbm(byte[] bie) {
    var directory = Directory.CreateTempSubdirectory("jbig-oracle");
    try {
      var source = Path.Combine(directory.FullName, "in.jbg");
      var target = Path.Combine(directory.FullName, "out.pbm");
      File.WriteAllBytes(source, bie);
      using (var process = ExternalTool.StartOrIgnore("jbgtopbm", $"\"{source}\" \"{target}\"")) {
        var errors = process.StandardError.ReadToEndAsync();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.EqualTo(0), errors.Result);
      }

      return File.ReadAllBytes(target);
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static byte[] _Fixture(string name) {
    var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Jbig", name);
    Assert.That(File.Exists(path), Is.True, $"Test fixture missing: {path}");
    return File.ReadAllBytes(path);
  }

  private static int _IndexOf(byte[] data, byte first, byte second) {
    for (var i = 0; i + 1 < data.Length; ++i)
      if (data[i] == first && data[i + 1] == second)
        return i;

    Assert.Fail($"No {first:X2} {second:X2} in the fixture.");
    return -1;
  }

  private static byte[] _ToPbm(int width, int height, byte[] pixels) {
    var header = Encoding.ASCII.GetBytes($"P4\n{width} {height}\n");
    return [.. header, .. pixels];
  }

  /// <summary>Parses a binary PBM (P4), keeping its rows packed.</summary>
  private static (int Width, int Height, byte[] Pixels) _Pbm(byte[] data) {
    var position = 0;

    string Token() {
      while (char.IsWhiteSpace((char)data[position]))
        ++position;
      var start = position;
      while (!char.IsWhiteSpace((char)data[position]))
        ++position;
      return Encoding.ASCII.GetString(data, start, position - start);
    }

    Assert.That(Token(), Is.EqualTo("P4"));
    var width = int.Parse(Token());
    var height = int.Parse(Token());
    ++position;
    return (width, height, data[position..(position + (width + 7) / 8 * height)]);
  }

  /// <summary>The first row whose pixels differ, ignoring the padding bits past the width; -1 when none does.</summary>
  private static int _FirstDifferentRow(byte[] actual, byte[] expected, int width, int height) {
    var bytesPerRow = (width + 7) / 8;
    var lastMask = width % 8 == 0 ? 0xFF : 0xFF << (8 - width % 8) & 0xFF;
    for (var y = 0; y < height; ++y)
      for (var i = 0; i < bytesPerRow; ++i) {
        var mask = i == bytesPerRow - 1 ? lastMask : 0xFF;
        if ((actual[y * bytesPerRow + i] & mask) != (expected[y * bytesPerRow + i] & mask))
          return y;
      }

    return -1;
  }
}
