using System;
using System.IO;
using System.Linq;
using FileFormat.Bal;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Bal;

[TestFixture]
public sealed class BalSyntaxTests {

  [Test]
  [Category("Unit")]
  public void SignatureRequiresBothTagsAtTheirExactOffsets() {
    byte[] header = [.. "INAE"u8, 2, 0, .. "RLOC"u8];
    Assert.That(BalSyntax.MatchesSignature(header), Is.True);
    for (var length = 0; length < header.Length; ++length)
      Assert.That(BalSyntax.MatchesSignature(header.AsSpan(0, length)), Is.False);

    foreach (var offset in new[] { 0, 1, 2, 3, 6, 7, 8, 9 }) {
      var corrupt = (byte[])header.Clone();
      corrupt[offset] ^= 1;
      Assert.That(BalSyntax.MatchesSignature(corrupt), Is.False);
    }
    Assert.That(BalSyntax.MatchesSignature("INAE00xRLOC"u8), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void IntraCopiesLiteralIndicesAndRepeatsRuns() {
    byte[] commands = [3, 1, 2, 3, 253, 9, 1, 0];
    var pixels = new byte[7];
    Assert.That(BalSyntax.ApplyRle(commands, pixels, false), Is.EqualTo(7));
    Assert.That(pixels, Is.EqualTo(new byte[] { 1, 2, 3, 9, 9, 9, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void IntraSupportsExtremeSignedCommandsAndLiteralTagBytes() {
    var literal = Enumerable.Range(0, 127).Select(i => (byte)i).ToArray();
    "TCIP"u8.CopyTo(literal.AsSpan(20));
    byte[] commands = [127, .. literal, 128, 77, 255, 88];
    byte[] expected = [.. literal, .. Enumerable.Repeat((byte)77, 128), 88];
    var pixels = new byte[expected.Length];
    Assert.That(BalSyntax.ApplyRle(commands, pixels, false), Is.EqualTo(expected.Length));
    Assert.That(pixels, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void InterSkipsRetainPreviousPixelsAndUntouchedSuffix() {
    byte[] pixels = [10, 11, 12, 13, 14, 15, 16, 17, 18];
    byte[] commands = [0, 2, 2, 90, 91, 0, 1, 254, 99];
    Assert.That(BalSyntax.ApplyRle(commands, pixels, true), Is.EqualTo(7));
    Assert.That(pixels, Is.EqualTo(new byte[] { 10, 11, 90, 91, 14, 99, 99, 17, 18 }));
  }

  [Test]
  [Category("Unit")]
  public void InterSkipLengthIsUnsignedAndEmptyUpdatesPreservePixels() {
    var pixels = Enumerable.Repeat((byte)37, 256).ToArray();
    Assert.That(BalSyntax.ApplyRle([0, 255, 1, 9], pixels, true), Is.EqualTo(256));
    Assert.That(pixels.Take(255), Is.All.EqualTo(37));
    Assert.That(pixels[255], Is.EqualTo(9));
    Assert.That(BalSyntax.ApplyRle([], pixels, true), Is.Zero);
    Assert.That(pixels[255], Is.EqualTo(9));
  }

  [Test]
  [Category("Unit")]
  public void MalformedCommandsAndIncompleteIntraFailWithControlledError() {
    var pixels = new byte[4];
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyRle([3, 1, 2], pixels, true));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyRle([255], pixels, true));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyRle([0], pixels, true));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyRle([0, 4], pixels, false));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyRle([5, 1, 2, 3, 4, 5], pixels, true));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyRle([251, 9], pixels, true));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyRle([0, 5], pixels, true));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyRle([1, 9], pixels, false));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyRle([], pixels, false));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyRle([252, 9, 1, 8], pixels, true));
  }

  [TestCase(true)]
  [TestCase(false)]
  [Category("Unit")]
  public void DifferentialRowsPreserveUnmentionedPixels(bool littleEndian) {
    byte[] payload = [1, 0, 1, 0, 2, 0, 254, 90, 0, 0, 4, 0, 0, 2, 1, 80];
    if (!littleEndian)
      foreach (var offset in new[] { 0, 2, 4, 8, 10 })
        (payload[offset], payload[offset + 1]) = (payload[offset + 1], payload[offset]);

    byte[] pixels = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];
    BalSyntax.ApplyInterRows(payload, pixels, 4, 4, littleEndian);
    Assert.That(pixels, Is.EqualTo(new byte[] { 0, 1, 2, 3, 4, 90, 90, 7, 8, 9, 80, 11, 12, 13, 14, 15 }));
  }

  [Test]
  [Category("Unit")]
  public void DifferentialRowsAcceptEmptyUpdatesAndZeroLengthRows() {
    byte[] pixels = [1, 2, 3, 4];
    BalSyntax.ApplyInterRows([2, 0], pixels, 2, 2, true);
    BalSyntax.ApplyInterRows([0, 0, 2, 0, 0, 0], pixels, 2, 2, true);
    Assert.That(pixels, Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
  }

  [Test]
  [Category("Unit")]
  public void DifferentialRowsRejectMalformedPayloadAndGeometry() {
    var pixels = new byte[4];
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyInterRows([], pixels, 2, 2, true));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyInterRows([0], pixels, 2, 2, true));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyInterRows([3, 0], pixels, 2, 2, true));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyInterRows([2, 0, 0, 0, 0, 0], pixels, 2, 2, true));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyInterRows([0, 0, 0, 0, 1], pixels, 2, 2, true));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyInterRows([0, 0, 3, 0, 0, 0], pixels, 2, 2, true));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyInterRows([0, 0, 0, 0, 3, 0, 255, 7], pixels, 2, 2, true));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyInterRows([0, 0, 1, 0, 2, 0, 254, 7], pixels, 2, 2, true));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyInterRows([0, 0, 0, 0, 1, 0, 255], pixels, 2, 2, true));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyInterRows([0, 0], pixels, 0, 2, true));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyInterRows([0, 0], pixels, 2, 3, true));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyInterRows([0, 0], pixels, int.MaxValue, int.MaxValue, true));
  }

  [Test]
  [Category("Unit")]
  public void IntraPrefixReportsCompressedExtentWithoutConsumingNextRecord() {
    byte[] commands = [2, 1, 2, 253, 9, .. "TCIP"u8, 0];
    var pixels = new byte[5];
    Assert.That(BalSyntax.ApplyIntraPrefix(commands, pixels), Is.EqualTo(5));
    Assert.That(pixels, Is.EqualTo(new byte[] { 1, 2, 9, 9, 9 }));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyRle(commands, pixels, false));
    Assert.That(BalSyntax.ApplyIntraPrefix(commands, Span<byte>.Empty), Is.Zero);
  }

  [Test]
  [Category("Unit")]
  public void IntraPrefixRejectsTruncationAndCommandsCrossingImageBoundary() {
    var pixels = new byte[3];
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyIntraPrefix([2, 1], pixels));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyIntraPrefix([253], pixels));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyIntraPrefix([2, 1, 2], pixels));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyIntraPrefix([252, 7], pixels));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyIntraPrefix([4, 1, 2, 3, 4], pixels));
    Assert.Throws<InvalidDataException>(() => BalSyntax.ApplyIntraPrefix([0, 3], pixels));
  }
}
