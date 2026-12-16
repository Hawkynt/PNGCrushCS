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
}
