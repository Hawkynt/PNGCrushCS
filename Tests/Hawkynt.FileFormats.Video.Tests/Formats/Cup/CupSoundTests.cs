using System;
using System.IO;
using System.Linq;
using FileFormat.Cup;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Cup;

[TestFixture]
public sealed class CupSoundTests {

  private static CupContainer _Movie(bool invalid = false) {
    var header = new byte[16];
    header[6] = 0x22;
    header[7] = 0x56;
    var plain = CupContainerTests.Chunk("DATA", [0, 128, 255]);
    var talk = CupContainerTests.Chunk("DATA", CupContainerTests.Chunk("TALK",
      CupContainerTests.Chunk("HSHD", header), CupContainerTests.Chunk("SDAT", [64, 192])));
    var bank = CupContainerTests.Chunk("SFXB", CupContainerTests.Chunk("WRAP",
      CupContainerTests.Chunk("OFFS", [16, 0, 0, 0, invalid ? (byte)255 : (byte)27, 0, 0, 0]), plain, talk));
    return CupContainer.FromBytes(CupContainerTests.Chunk("BEAN", CupContainerTests.Chunk("HEAD", [66, 0, 4, 0, 1, 0]),
      bank, CupContainerTests.Chunk("DATA")));
  }

  [Test]
  public void GivenRawAndTalkEffects_WhenEnumerated_ThenReturnsNativePcm() {
    var samples = CupContainer.ReadSoundEffects(_Movie()).ToArray();
    Assert.Multiple(() => {
      Assert.That(samples.Select(s => s.Number), Is.EqualTo(new[] { 1, 2 }));
      Assert.That(samples.Select(s => s.SampleRate), Is.EqualTo(new[] { 11025, 22050 }));
      Assert.That(samples[0].Samples.ToArray(), Is.EqualTo(new byte[] { 0, 128, 255 }));
      Assert.That(samples[1].Samples.ToArray(), Is.EqualTo(new byte[] { 64, 192 }));
    });
  }

  [Test]
  public void GivenBadOffset_WhenEnumerated_ThenRefuses() {
    Assert.Throws<InvalidDataException>(() => CupContainer.ReadSoundEffects(_Movie(true)).ToArray());
  }
}
