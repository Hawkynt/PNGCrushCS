using System;
using System.IO;
using System.Linq;

namespace FileFormat.MaelstromAnm.Tests;

[TestFixture]
public sealed class MaelstromAnmPayloadTests {

  [Test]
  [Category("Unit")]
  public void BothSignatureMarkersMustMatchAtTheirDocumentedOffsets() {
    var header = "ANIM1234BPIC"u8.ToArray();
    Assert.That(MaelstromAnmPayload.MatchesSignature(header), Is.True);
    Assert.That(MaelstromAnmPayload.MatchesSignature(header.AsSpan(0, 11)), Is.False);
    header[8] ^= 1;
    Assert.That(MaelstromAnmPayload.MatchesSignature(header), Is.False);
    header[8] ^= 1;
    header[0] ^= 1;
    Assert.That(MaelstromAnmPayload.MatchesSignature(header), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void RawPictureCopiesExactlyTheSuppliedIndices() {
    var picture = new byte[4];
    MaelstromAnmPayload.DecodeIntra(0, [0, 255, 17, 2], picture);
    Assert.That(picture, Is.EqualTo(new byte[] { 0, 255, 17, 2 }));
  }

  [Test]
  [Category("Unit")]
  public void RleCombinesLiteralAndRepeatCommandsIncludingTheirLimits() {
    var literal = Enumerable.Range(0, 128).Select(i => (byte)i).ToArray();
    byte[] encoded = [127, ..literal, 128, 42, 255, 9, 0, 7];
    var picture = new byte[260];
    MaelstromAnmPayload.DecodeIntra(1, encoded, picture);
    byte[] expected = [..literal, ..Enumerable.Repeat((byte)42, 129), 9, 9, 7];
    Assert.That(picture, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void DeltaUpdatesColumnsWithoutChangingSkippedPixels() {
    byte[] picture = [1, 2, 3, 4, 5, 6, 7, 8, 9];
    // Column 0: skip one, repeat twice. Column 1: two literals. Column 2: unchanged.
    MaelstromAnmPayload.ApplyDelta([2, 1, 0, 2, 99, 1, 254, 21, 22, 0], 3, 3, picture);
    Assert.That(picture, Is.EqualTo(new byte[] { 1, 21, 3, 99, 22, 6, 99, 8, 9 }));
  }

  [Test]
  [Category("Unit")]
  public void DeltaLiteralCommand128Copies128Indices() {
    var values = Enumerable.Range(0, 128).Select(i => (byte)i).ToArray();
    var picture = new byte[128];
    MaelstromAnmPayload.ApplyDelta([1, 128, ..values], 1, 128, picture);
    Assert.That(picture, Is.EqualTo(values));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndOversizedIntraCommandsAreRefused() {
    Assert.Throws<InvalidDataException>(() => MaelstromAnmPayload.DecodeIntra(0, [1], new byte[2]));
    Assert.Throws<InvalidDataException>(() => MaelstromAnmPayload.DecodeIntra(0, [1, 2], new byte[1]));
    Assert.Throws<InvalidDataException>(() => MaelstromAnmPayload.DecodeIntra(1, [1, 4], new byte[2]));
    Assert.Throws<InvalidDataException>(() => MaelstromAnmPayload.DecodeIntra(1, [255], new byte[2]));
    Assert.Throws<InvalidDataException>(() => MaelstromAnmPayload.DecodeIntra(1, [255, 4], new byte[1]));
    Assert.Throws<InvalidDataException>(() => MaelstromAnmPayload.DecodeIntra(1, [0, 4], new byte[2]));
    Assert.Throws<NotSupportedException>(() => MaelstromAnmPayload.DecodeIntra(2, [], new byte[1]));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndOversizedDeltaCommandsAreRefused() {
    Assert.Throws<InvalidDataException>(() => MaelstromAnmPayload.ApplyDelta([], 1, 2, new byte[2]));
    Assert.Throws<InvalidDataException>(() => MaelstromAnmPayload.ApplyDelta([1, 0, 1], 1, 2, new byte[2]));
    Assert.Throws<InvalidDataException>(() => MaelstromAnmPayload.ApplyDelta([1, 0, 0, 7], 1, 2, new byte[2]));
    Assert.Throws<InvalidDataException>(() => MaelstromAnmPayload.ApplyDelta([1, 254, 7], 1, 2, new byte[2]));
    Assert.Throws<InvalidDataException>(() => MaelstromAnmPayload.ApplyDelta([1, 3], 1, 2, new byte[2]));
    Assert.Throws<InvalidDataException>(() => MaelstromAnmPayload.ApplyDelta([1, 0, 3, 7], 1, 2, new byte[2]));
    Assert.Throws<InvalidDataException>(() => MaelstromAnmPayload.ApplyDelta([1, 253, 1, 2, 3], 1, 2, new byte[2]));
    Assert.Throws<InvalidDataException>(() => MaelstromAnmPayload.ApplyDelta([0], 1, 2, new byte[1]));
    Assert.Throws<InvalidDataException>(() => MaelstromAnmPayload.ApplyDelta([0, 0], 1, 2, new byte[2]));
    Assert.Throws<InvalidDataException>(() => MaelstromAnmPayload.ApplyDelta([], int.MaxValue, int.MaxValue, []));
  }
}
