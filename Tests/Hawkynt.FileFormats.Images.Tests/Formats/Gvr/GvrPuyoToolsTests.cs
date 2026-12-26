using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;
using FileFormat.Png;

namespace FileFormat.Gvr.Tests;

/// <summary>GVR files checked against PuyoTools (MIT), the converter the format's layout comes from.</summary>
/// <remarks>
/// Fixtures/: files PuyoTools' GvrTextureEncoder wrote from two synthetic gradients with alpha (32×32
/// and 24×16) in every format it encodes — I4, I8, IA4, IA8, RGB565, RGB5A3, ARGB8888, DXT1 (CMPR),
/// C4 and C8 with IA8, RGB565 and RGB5A3 palettes, internal and external (.gvp), GBIX, GCIX or no
/// index chunk, one DXT1 mipmap chain —, and files this repository's writer made (w_*): every direct
/// format with a full mipmap chain under GCIX, indexed textures with internal palettes, and
/// FromRawImage's lossless RGBA8. Beside each sits PuyoTools' GvrTextureDecoder output per level
/// (*.puyo.png; levels PuyoTools could not decode — it fails on levels smaller than one block — are
/// absent). The converter was built from PuyoTools master in the local oracle folder.
/// The decoders differ by design: GX hardware widens 3-, 4-, 5- and 6-bit channels by bit
/// replication, which this reader follows, while PuyoTools scales and truncates (one unit apart at
/// most); CMPR's interpolated colours round in Bc1Decoder and truncate in PuyoTools (two units).
/// </remarks>
[TestFixture]
public sealed class GvrPuyoToolsTests {

  private static string _Folder => Path.Combine(TestContext.CurrentContext.TestDirectory, "GvrFixtures");

  private static int _Tolerance(GvrFile file) => file.Format switch {
    GxTextureFormat.Cmpr => 2,
    GxTextureFormat.Rgb565 or GxTextureFormat.Rgb5A3 => 1,
    GxTextureFormat.C4 or GxTextureFormat.C8 => file.PaletteFormat == GxPaletteFormat.IA8 ? 0 : 1,
    _ => 0,
  };

  private static byte[] _Reference(string path) => RawImageConverter.Convert(PngFile.ToRawImage(PngReader.FromFile(new FileInfo(path))), PixelFormat.Rgba32).PixelData;

  private static IEnumerable<string> _Names() {
    var folder = Path.Combine(AppContext.BaseDirectory, "GvrFixtures");
    return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.gvr").Select(p => Path.GetFileNameWithoutExtension(p)!).Order() : [];
  }

  [Test]
  [Category("Unit")]
  public void Fixtures_ArePresent() => Assert.That(_Names().Count(), Is.EqualTo(44));

  [TestCaseSource(nameof(_Names))]
  [Category("Unit")]
  public void EveryLevel_DecodesLikePuyoTools(string name) {
    var file = GvrReader.FromFile(new FileInfo(Path.Combine(_Folder, name + ".gvr")));
    var tolerance = _Tolerance(file);
    var compared = 0;
    for (var level = 0; level <= file.MipMaps.Length; ++level) {
      var reference = Path.Combine(_Folder, name + (level == 0 ? "" : $".L{level}") + ".puyo.png");
      if (!File.Exists(reference))
        continue;

      var levelFile = level == 0 ? file : file with { TextureData = file.MipMaps[level - 1], Width = Math.Max(1, file.Width >> level), Height = Math.Max(1, file.Height >> level) };
      var ours = GvrFile.ToRawImage(levelFile).PixelData;
      var theirs = _Reference(reference);
      Assert.That(ours, Has.Length.EqualTo(theirs.Length), $"level {level}");
      var worst = 0;
      for (var i = 0; i < ours.Length; ++i)
        worst = Math.Max(worst, Math.Abs(ours[i] - theirs[i]));
      Assert.That(worst, Is.LessThanOrEqualTo(tolerance), $"level {level}");
      ++compared;
    }

    Assert.That(compared, Is.GreaterThan(0));
  }

  [TestCaseSource(nameof(_Names))]
  [Category("Unit")]
  public void ReadAndWritten_IsByteIdentical(string name) {
    var bytes = File.ReadAllBytes(Path.Combine(_Folder, name + ".gvr"));
    Assert.That(GvrWriter.ToBytes(GvrReader.FromBytes(bytes)), Is.EqualTo(bytes));
  }

  [Test]
  [Category("Unit")]
  public void HeaderFields_MatchWhatPuyoToolsWasAskedFor() {
    var mip = GvrReader.FromFile(new FileInfo(Path.Combine(_Folder, "Dxt1_32_mip.gvr")));
    var external = GvrReader.FromFile(new FileInfo(Path.Combine(_Folder, "Index8_Rgb5a3_32_ext.gvr")));
    var bare = GvrReader.FromBytes(File.ReadAllBytes(Path.Combine(_Folder, "Rgb565_24x16.gvr")));
    Assert.Multiple(() => {
      Assert.That((mip.GlobalIndexKind, mip.GlobalIndex, mip.Format, mip.MipMaps.Length), Is.EqualTo((GvrGlobalIndexKind.Gcix, 0x1234u, GxTextureFormat.Cmpr, 5)));
      Assert.That(external.Flags.HasFlag(GvrFlags.ExternalPalette), Is.True);
      Assert.That((external.PaletteFormat, external.PaletteData?.Length), Is.EqualTo((GxPaletteFormat.Rgb5A3, 512)));
      Assert.That((bare.GlobalIndexKind, bare.Width, bare.Height), Is.EqualTo((GvrGlobalIndexKind.None, 24, 16)));
    });
  }
}
