using System;
using System.IO;
using System.Linq;

namespace FileFormat.Lfd.Tests;

[TestFixture]
public sealed class LfdSpriteTests {

  [Test]
  [Category("Unit")]
  public void RawAndCompressedRowsPreserveCoordinatesAndIndices() {
    byte[] data = [
      255, 255, 2, 0, 9, 0, 8, 0,
      6, 0, 255, 255, 2, 0, 0, 5, 6,
      11, 0, 3, 0, 4, 0, 7, 9, 4, 2, 3,
      0, 0, 0, 0, 0, 0,
    ];
    var sprite = LfdSprite.Parse(data);
    var rows = sprite.Rows().ToArray();
    Assert.Multiple(() => {
      Assert.That(sprite.Left, Is.EqualTo(-1));
      Assert.That(sprite.GeometryWord3, Is.EqualTo(9));
      Assert.That(sprite.Right, Is.EqualTo(9));
      Assert.That(sprite.Bottom, Is.EqualTo(8));
      Assert.That(sprite.Width, Is.EqualTo(11));
      Assert.That(sprite.Height, Is.EqualTo(7));
      Assert.That(rows[0].X, Is.EqualTo(-1));
      Assert.That(rows[0].Y, Is.EqualTo(2));
      Assert.That(rows[0].Indices.ToArray(), Is.EqualTo(new byte[] { 0, 5, 6 }));
      Assert.That(rows[1].Indices.ToArray(), Is.EqualTo(new byte[] { 9, 9, 9, 2, 3 }));
    });
  }

  [TestCase(0)]
  [TestCase(9)]
  [Category("Unit")]
  public void InvalidCompressedRunIsRejected(int control) {
    byte[] data = [0, 0, 0, 0, 0, 0, 0, 0, 5, 0, 0, 0, 0, 0, (byte)control, 7, 0, 0];
    Assert.Throws<InvalidDataException>(() => LfdSprite.Parse(data).Rows().ToArray());
  }

  [Test]
  [Category("Unit")]
  public void AnimationFramesAreBoundedPayloadWindows() {
    byte[] anim = [2, 0, 2, 0, 0, 0, 1, 2, 1, 0, 0, 0, 3];
    var frames = LfdSprite.AnimationFrames(anim).ToArray();
    Assert.That(frames.Select(x => x.Length), Is.EqualTo(new[] { 2, 1 }));
    anim[^1] = 4;
    Assert.That(frames[1].Span[0], Is.EqualTo(4));
    Assert.Throws<InvalidDataException>(() => LfdSprite.AnimationFrames(anim[..^1]).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void PaletteCycleTrailerIsValidatedAndExposed() {
    var palette = new byte[768];
    LfdSprite.ApplyPalette([2, 2, 1, 2, 3, 0], palette);
    Assert.That(palette[6..9], Is.EqualTo(new byte[] { 1, 2, 3 }));
    byte[] cycling = [2, 3, 1, 2, 3, 4, 5, 6, 1, 0x34, 0x12, 3, 2];
    var cycle = LfdSprite.PaletteCycles(cycling).Single();
    Assert.That(cycle, Is.EqualTo(new LfdPaletteCycle(0x1234, 3, 2)));
    Assert.Throws<NotSupportedException>(() => LfdSprite.ApplyPalette(cycling, palette));
    Assert.Throws<InvalidDataException>(() => LfdSprite.PaletteCycles(cycling[..^1]));
  }

  [Test]
  [Category("Unit")]
  public void PaletteRangeIsInclusiveAndPreservesUnspecifiedColors() {
    var palette = Enumerable.Repeat((byte)42, 768).ToArray();
    LfdSprite.ApplyPalette([2, 3, 1, 2, 3, 4, 5, 6], palette);
    Assert.That(palette[6..12], Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6 }));
    Assert.That(palette[5], Is.EqualTo(42));
    Assert.That(palette[12], Is.EqualTo(42));
    Assert.Throws<InvalidDataException>(() => LfdSprite.ApplyPalette([2, 1], palette));
    Assert.Throws<InvalidDataException>(() => LfdSprite.ApplyPalette([2, 3, 1], palette));
  }
}
