using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Avx;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Avx;

[TestFixture]
public sealed class AvxPictureCodingTests {

  [Test]
  [Category("Unit")]
  public void GivenRgb565Palette_WhenExpanded_ThenComponentsAreReplicated() {
    var packed = new byte[512];
    BinaryPrimitives.WriteUInt16LittleEndian(packed, 0xF800);
    BinaryPrimitives.WriteUInt16LittleEndian(packed.AsSpan(2), 0x07E0);
    BinaryPrimitives.WriteUInt16LittleEndian(packed.AsSpan(4), 0x001F);
    BinaryPrimitives.WriteUInt16LittleEndian(packed.AsSpan(6), 0xFFFF);
    BinaryPrimitives.WriteUInt16LittleEndian(packed.AsSpan(8), 0x8410);
    var rgb = new byte[768];
    AvxPictureCoding.ExpandPalette(packed, rgb);
    Assert.That(rgb[..15], Is.EqualTo(new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255, 132, 130, 132 }));
    Assert.That(rgb[15..], Is.All.Zero);
  }

  [Test]
  [Category("Unit")]
  public void GivenRgb24Palette_WhenUpdated_ThenAllBytesAreReplaced() {
    var rgb = new byte[768];
    var packed = new byte[768];
    packed[0] = 15;
    packed[767] = 42;
    AvxPictureCoding.ExpandPalette(packed, rgb);
    Assert.That(rgb, Is.EqualTo(packed));
    Array.Fill(packed, (byte)83);
    AvxPictureCoding.ExpandPalette(packed, rgb);
    Assert.That(rgb, Is.EqualTo(packed));
    Assert.Throws<InvalidDataException>(() => AvxPictureCoding.ExpandPalette(new byte[511], rgb));
  }

  [Test]
  [Category("Unit")]
  public void GivenRleWithSuffix_WhenExpanded_ThenOnlyPictureBytesAreConsumed() {
    byte[] packed = [1, 0xFF, 0xFF, 3, 5, 0xAA, 0xBB];
    var output = new byte[5];
    var consumed = AvxPictureCoding.ExpandRle(packed, output);
    Assert.Multiple(() => {
      Assert.That(consumed, Is.EqualTo(5));
      Assert.That(output, Is.EqualTo(new byte[] { 1, 255, 255, 255, 5 }));
    });
    Assert.That(AvxPictureCoding.ExpandRle(packed, Span<byte>.Empty), Is.Zero);
  }

  [TestCase(new byte[] { 0xFF })]
  [TestCase(new byte[] { 0xFF, 1 })]
  [TestCase(new byte[] { 0xFF, 1, 3 })]
  [TestCase(new byte[] { 1 })]
  [Category("Unit")]
  public void GivenInvalidRle_WhenExpanded_ThenItFailsBoundedly(byte[] packed)
    => Assert.Throws<InvalidDataException>(() => AvxPictureCoding.ExpandRle(packed, new byte[2]));

  [Test]
  [Category("Unit")]
  public void GivenZeroRleCount_WhenExpanded_ThenItIsRefused()
    => Assert.Throws<NotSupportedException>(() => AvxPictureCoding.ExpandRle(new byte[] { 0xFF, 1, 0 }, new byte[1]));

  [Test]
  [Category("Unit")]
  public void GivenInterPicture_WhenApplied_ThenOffsetSkipsAndZeroIndicesPreserveState() {
    byte[] indices = [9, 9, 9, 9, 9, 9, 9, 9];
    AvxPictureCoding.ApplySkipCopy(new byte[] { 1, 3, 2, 0, 4, 1, 1, 7 }, indices, 1);
    Assert.That(indices, Is.EqualTo(new byte[] { 9, 9, 2, 9, 4, 9, 7, 9 }));
  }

  [TestCase(new byte[] { 0 })]
  [TestCase(new byte[] { 0, 2, 1 })]
  [TestCase(new byte[] { 9, 0 })]
  [TestCase(new byte[] { 1, 2, 1, 2 })]
  [Category("Unit")]
  public void GivenMalformedSkipCopy_WhenApplied_ThenItFailsBoundedly(byte[] packed)
    => Assert.Throws<InvalidDataException>(() => AvxPictureCoding.ApplySkipCopy(packed, new byte[2], 0));

  [TestCase(-1)]
  [TestCase(3)]
  [Category("Unit")]
  public void GivenInvalidStartingOffset_WhenApplied_ThenItFails(int offset)
    => Assert.Throws<InvalidDataException>(() => AvxPictureCoding.ApplySkipCopy(Array.Empty<byte>(), new byte[2], offset));
}
