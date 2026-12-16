using System;
using System.IO;
using FileFormat.BlackDiamondStr;

namespace Hawkynt.FileFormats.Video.Tests.Formats.BlackDiamondStr;

[TestFixture]
public sealed class BlackDiamondStrPrefixTests {

  [Test]
  [Category("Unit")]
  public void GivenExactTagsWhenInspectedThenChunkKindsAreIdentified() {
    Assert.Multiple(() => {
      Assert.That(BlackDiamondStrPrefix.GetChunkKind("MRFI"u8), Is.EqualTo(BlackDiamondStrChunkKind.Video));
      Assert.That(BlackDiamondStrPrefix.GetChunkKind([0xF8, 0xF8, 0xF7, 0xF7]), Is.EqualTo(BlackDiamondStrChunkKind.Audio));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenDamagedOrMisplacedTagsWhenInspectedThenTheyAreNotRecognized() {
    foreach (var tag in new byte[][] { "MRFI"u8.ToArray(), [0xF8, 0xF8, 0xF7, 0xF7] }) {
      for (var length = 0; length < tag.Length; ++length)
        Assert.That(BlackDiamondStrPrefix.GetChunkKind(tag.AsSpan(0, length)), Is.EqualTo(BlackDiamondStrChunkKind.Unknown));

      for (var bit = 0; bit < 8; ++bit) {
        var changed = (byte[])tag.Clone();
        changed[0] ^= (byte)(1 << bit);
        Assert.That(BlackDiamondStrPrefix.GetChunkKind(changed), Is.EqualTo(BlackDiamondStrChunkKind.Unknown));
      }

      Assert.That(BlackDiamondStrPrefix.GetChunkKind([0, .. tag]), Is.EqualTo(BlackDiamondStrChunkKind.Unknown));
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenCompletePrefixWhenInspectedThenSizeBytesArePreservedWithoutInterpretation() {
    Assert.Multiple(() => {
      Assert.That(BlackDiamondStrPrefix.ReadSizeField([.. "MRFI"u8, 0x01, 0x02, 0x03, 0x04, 0xFF]).ToArray(),
        Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
      Assert.That(BlackDiamondStrPrefix.ReadSizeField([0xF8, 0xF8, 0xF7, 0xF7, 0xFF, 0xFF, 0xFF, 0xFF]).ToArray(),
        Is.EqualTo(new byte[] { 255, 255, 255, 255 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedOrUnknownPrefixWhenSizeIsRequestedThenItIsRefused() {
    var prefix = (byte[])[.. "MRFI"u8, 0, 0, 0, 0];
    for (var length = 0; length < prefix.Length; ++length) {
      var truncated = prefix[..length];
      Assert.Throws<InvalidDataException>(() => BlackDiamondStrPrefix.ReadSizeField(truncated).ToArray());
    }

    Assert.Throws<InvalidDataException>(() => BlackDiamondStrPrefix.ReadSizeField(new byte[8]).ToArray());
  }
}
