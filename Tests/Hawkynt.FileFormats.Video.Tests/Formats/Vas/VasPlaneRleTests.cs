using System;
using System.IO;

namespace FileFormat.Vas.Tests;

[TestFixture]
public sealed class VasPlaneRleTests {

  [Test]
  [Category("Unit")]
  public void IntraDecodesAllFourOperations() {
    byte[] result = new byte[8];
    VasPlaneRle.Decode(0, [0x01, 9, 0x41, 0x81, 0xC1, 5, 6], result, 3, 4);
    Assert.That(result, Is.EqualTo(new byte[] { 9, 9, 3, 3, 4, 4, 5, 6 }));
  }

  [Test]
  [Category("Unit")]
  public void DeltaSkipsAndXorsPreviousPlane() {
    byte[] result = [10, 20, 30, 40];
    VasPlaneRle.Decode(1, [0x01, 0x00, 0x01, 0x80, 0xFF, 0x01], result, 0, 0);
    Assert.That(result, Is.EqualTo(new byte[] { 10, 20, 225, 41 }));
  }

  [Test]
  [Category("Unit")]
  public void MaximumIntraRunFitsExactly() {
    var result = new byte[64];
    VasPlaneRle.Decode(0, [0x7F], result, 42, 0);
    Assert.That(result, Is.All.EqualTo((byte)42));
  }

  [Test]
  [Category("Unit")]
  public void MalformedCommandsAreRefused() {
    Assert.Throws<InvalidDataException>(() => VasPlaneRle.Decode(0, [0x00], new byte[1], 0, 0));
    Assert.Throws<InvalidDataException>(() => VasPlaneRle.Decode(0, [0xC1, 1], new byte[2], 0, 0));
    Assert.Throws<InvalidDataException>(() => VasPlaneRle.Decode(0, [0x41], new byte[1], 0, 0));
    Assert.Throws<InvalidDataException>(() => VasPlaneRle.Decode(0, [0x40], new byte[2], 0, 0));
    Assert.Throws<InvalidDataException>(() => VasPlaneRle.Decode(0, [0x40, 0x40], new byte[1], 0, 0));
    Assert.Throws<InvalidDataException>(() => VasPlaneRle.Decode(1, [0x00], new byte[1], 0, 0));
    Assert.Throws<InvalidDataException>(() => VasPlaneRle.Decode(1, [0x00, 0x80], new byte[1], 0, 0));
    Assert.Throws<InvalidDataException>(() => VasPlaneRle.Decode(1, [0x01, 0x00], new byte[1], 0, 0));
    Assert.Throws<NotSupportedException>(() => VasPlaneRle.Decode(2, [], new byte[1], 0, 0));
  }
}
