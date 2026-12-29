using System;
using FileFormat.Pict;

namespace FileFormat.Pict.Tests;

[TestFixture]
public sealed class DataTypeTests {

  [Test]
  [Category("Unit")]
  public void PictOpcode_HasExpectedValues() {
    Assert.That((ushort)PictOpcode.Version, Is.EqualTo(0x0011));
    Assert.That((ushort)PictOpcode.HeaderOp, Is.EqualTo(0x0C00));
    Assert.That((ushort)PictOpcode.PackBitsRect, Is.EqualTo(0x0098));
    Assert.That((ushort)PictOpcode.DirectBitsRect, Is.EqualTo(0x009A));
    Assert.That((ushort)PictOpcode.EndOfPicture, Is.EqualTo(0x00FF));
    Assert.That((ushort)PictOpcode.CompressedQuickTime, Is.EqualTo(0x8200));
    Assert.That((ushort)PictOpcode.ClipRegion, Is.EqualTo(0x0001));
    Assert.That((ushort)PictOpcode.Origin, Is.EqualTo(0x000C));
    Assert.That((ushort)PictOpcode.OldForegroundColor, Is.EqualTo(0x000E));
    Assert.That((ushort)PictOpcode.OldBackgroundColor, Is.EqualTo(0x000F));
    Assert.That((ushort)PictOpcode.ForegroundColor, Is.EqualTo(0x001A));
    Assert.That((ushort)PictOpcode.BackgroundColor, Is.EqualTo(0x001B));
    Assert.That((ushort)PictOpcode.BitsRect, Is.EqualTo(0x0090));
    Assert.That((ushort)PictOpcode.BitsRegion, Is.EqualTo(0x0091));
    Assert.That((ushort)PictOpcode.PackBitsRegion, Is.EqualTo(0x0099));
    Assert.That((ushort)PictOpcode.DirectBitsRegion, Is.EqualTo(0x009B));

    var values = Enum.GetValues<PictOpcode>();
    Assert.That(values, Has.Length.EqualTo(16));
  }
}
