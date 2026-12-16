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

  [Test]
  [Category("Unit")]
  public void DecodeUpdateExpandsLiteralsAndRunsWithoutInterpretingOffset() {
    byte[] chunk = [0xFF, 0xFF, 0, 0xFE, 0xFF, 17, 3, 0xFF, 42, 0, 0xFF, 9, 255, 0xFF, 0xFF];
    var destination = new byte[261];
    Array.Fill(destination, (byte)99);

    var written = KlondikeMoonVid.DecodeUpdatePixels(chunk, destination);
    Assert.Multiple(() => {
      Assert.That(written, Is.EqualTo(260));
      Assert.That(destination[..5], Is.EqualTo(new byte[] { 0, 0xFE, 17, 17, 17 }));
      Assert.That(destination[5..260], Is.All.EqualTo(9));
      Assert.That(destination[260], Is.EqualTo(99));
    });
  }

  [Test]
  [Category("Unit")]
  public void EmptyUpdateWritesNoPixels() {
    Assert.That(KlondikeMoonVid.DecodeUpdatePixels([0, 0, 0xFF, 0xFF], []), Is.Zero);
  }

  [TestCase(new byte[] { 0, 0, 0xFF, 3 })]
  [TestCase(new byte[] { 0, 0, 3 })]
  [TestCase(new byte[] { 0, 0, 0xFF, 0xFF, 3 })]
  [TestCase(new byte[] { 0, 0, 0xFF, 3, 3, 0xFF, 0xFF })]
  [Category("Unit")]
  public void DecodeUpdateRejectsMalformedOrOversizedOutput(byte[] chunk) {
    Assert.Throws<InvalidDataException>(() => KlondikeMoonVid.DecodeUpdatePixels(chunk, new byte[2]));
  }

  [Test]
  [Category("Unit")]
  public void DecodeUpdateRejectsMorePixelsThanAWholePicture() {
    var chunk = new byte[2 + 252 * 3 + 2];
    for (var i = 2; i < chunk.Length - 2; i += 3) {
      chunk[i] = 0xFF;
      chunk[i + 1] = 17;
      chunk[i + 2] = 255;
    }

    chunk[^2] = chunk[^1] = 0xFF;
    Assert.Throws<InvalidDataException>(() => KlondikeMoonVid.DecodeUpdatePixels(chunk, new byte[65_000]));
  }

  private static byte[] _Vid(byte[] updates) {
    var result = new byte[_INITIAL_SIZE + updates.Length];
    updates.CopyTo(result, _INITIAL_SIZE);
    return result;
  }
}
