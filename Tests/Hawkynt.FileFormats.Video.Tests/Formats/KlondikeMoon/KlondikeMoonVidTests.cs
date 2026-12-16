using System;
using System.IO;
using System.Linq;
using FileFormat.KlondikeMoon;

namespace Hawkynt.FileFormats.Video.Tests.Formats.KlondikeMoon;

[TestFixture]
public sealed class KlondikeMoonVidTests {

  private const int _INITIAL_SIZE = 768 + 320 * 200;

  [Test]
  [Category("Unit")]
  public void InitialImageAndCompanionsAreRetainedVerbatim() {
    var vid = new byte[_INITIAL_SIZE];
    vid[0] = 63;
    vid[767] = 17;
    vid[768] = 255;
    vid[^1] = 42;
    byte[] seq = [1, 2, 3];
    byte[] sfx = [0, 128, 255];

    var clip = KlondikeMoonVid.FromBytes(vid, seq, sfx);
    Assert.Multiple(() => {
      Assert.That(clip.InitialPalette.ToArray(), Is.EqualTo(vid[..768]));
      Assert.That(clip.InitialIndices.ToArray(), Is.EqualTo(vid[768..]));
      Assert.That(clip.Sequence.ToArray(), Is.EqualTo(seq));
      Assert.That(clip.Sound.ToArray(), Is.EqualTo(sfx));
      Assert.That(clip.ReadUpdates(), Is.Empty);
    });
  }

  [Test]
  [Category("Unit")]
  public void UpdateWalkKeepsOffsetsRunsLiteralsAndTerminators() {
    byte[] first = [0x12, 0x34, 0x01, 0xFF, 0x23, 0xFF, 0xFF, 0xFF];
    byte[] second = [0xFF, 0xFF, 0xFE, 0xFF, 0xFF];
    var clip = KlondikeMoonVid.FromBytes(_Vid([..first, ..second]), [], []);

    Assert.That(clip.ReadUpdates().Select(x => x.ToArray()), Is.EqualTo(new[] { first, second }));
    Assert.That(clip.ReadUpdates().Select(x => x.ToArray()), Is.EqualTo(new[] { first, second }));
  }

  [Test]
  [Category("Unit")]
  public void MissingInitialPixelIsRejected() {
    Assert.Throws<InvalidDataException>(() => KlondikeMoonVid.FromBytes(new byte[_INITIAL_SIZE - 1], [], []));
  }

  [TestCase(new byte[] { 1 })]
  [TestCase(new byte[] { 1, 0 })]
  [TestCase(new byte[] { 1, 0, 0xFF })]
  [TestCase(new byte[] { 1, 0, 0xFF, 2 })]
  [TestCase(new byte[] { 1, 0, 7 })]
  [Category("Unit")]
  public void TruncatedUpdateIsRejectedAfterCompleteChunks(byte[] tail) {
    byte[] complete = [0, 0, 5, 0xFF, 0xFF];
    var clip = KlondikeMoonVid.FromBytes(_Vid([..complete, ..tail]), [], []);
    using var updates = clip.ReadUpdates().GetEnumerator();
    Assert.That(updates.MoveNext(), Is.True);
    Assert.That(updates.Current.ToArray(), Is.EqualTo(complete));
    Assert.Throws<InvalidDataException>(() => updates.MoveNext());
  }

  private static byte[] _Vid(byte[] updates) {
    var result = new byte[_INITIAL_SIZE + updates.Length];
    updates.CopyTo(result, _INITIAL_SIZE);
    return result;
  }
}
