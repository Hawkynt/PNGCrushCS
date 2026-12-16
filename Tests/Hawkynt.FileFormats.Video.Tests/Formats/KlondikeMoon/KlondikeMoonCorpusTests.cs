using System;
using System.IO;
using System.Security.Cryptography;
using FileFormat.KlondikeMoon;

namespace Hawkynt.FileFormats.Video.Tests.Formats.KlondikeMoon;

[TestFixture]
public sealed class KlondikeMoonCorpusTests {

  // Published sample identity checksums, not decoded-output vectors:
  // https://samples.ffmpeg.org/game-formats/klondike-moon-fmv/md5sum
  [TestCase("CRYSZONE", "0f828d240b3d196448004a0617dbe5fd", "533a1c1bd5e9f8413102e6187db730e9", "2480083fd89e945e058ba1e1ca59dd0f")]
  [TestCase("MAINMENU", "639a9650bd32d9a2db1dc12094a72452", "af28221275a9e088e10025f62335f019", "510752baf61a3c79e021fa8f037faf52")]
  [TestCase("VENDOR", "28c892811d5068a9d5ad2dc0daa6fbbd", "4a00ab705f2d0f91b615cf8d95c2104b", "0a5ad68fd99ac8f5a5b4fa130801bc2f")]
  [Category("Conformance")]
  public void OriginalTripletPreservesBytesAndExpandsCompleteUpdates(string name, string vidHash, string seqHash, string sfxHash) {
    var directory = Environment.GetEnvironmentVariable("KLONDIKE_MOON_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive("Set KLONDIKE_MOON_SAMPLES to the directory of original FFmpeg sample triplets.");

    var vid = _Read(directory!, name + ".VID", vidHash);
    var seq = _Read(directory!, name + ".SEQ", seqHash);
    var sfx = _Read(directory!, name + ".SFX", sfxHash);
    var clip = KlondikeMoonVid.FromFiles(
      new(Path.Combine(directory!, name + ".VID")),
      new(Path.Combine(directory!, name + ".SEQ")),
      new(Path.Combine(directory!, name + ".SFX")));

    Assert.Multiple(() => {
      Assert.That(clip.Sequence.ToArray(), Is.EqualTo(seq));
      Assert.That(clip.Sound.ToArray(), Is.EqualTo(sfx));
      Assert.That(clip.InitialPalette.Length, Is.EqualTo(768));
      Assert.That(clip.InitialIndices.Length, Is.EqualTo(64_000));
    });

    using var reconstructed = new MemoryStream(vid.Length);
    reconstructed.Write(clip.InitialPalette.Span);
    reconstructed.Write(clip.InitialIndices.Span);
    var pixels = new byte[KlondikeMoonVid.Width * KlondikeMoonVid.Height];
    var count = 0;
    foreach (var update in clip.ReadUpdates()) {
      reconstructed.Write(update.Span);
      var written = KlondikeMoonVid.DecodeUpdatePixels(update.Span, pixels);
      Assert.That(written, Is.InRange(0, pixels.Length));
      ++count;
    }

    Assert.Multiple(() => {
      Assert.That(count, Is.GreaterThan(0));
      Assert.That(reconstructed.ToArray(), Is.EqualTo(vid));
    });
  }

  private static byte[] _Read(string directory, string name, string expectedHash) {
    var path = Path.Combine(directory, name);
    Assert.That(File.Exists(path), Is.True, $"Missing original sample: {path}");
    var data = File.ReadAllBytes(path);
    Assert.That(Convert.ToHexString(MD5.HashData(data)), Is.EqualTo(expectedHash).IgnoreCase, name);
    return data;
  }
}
