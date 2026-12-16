using System;
using System.IO;
using System.Linq;
using FileFormat.Cup;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Cup;

[TestFixture]
public sealed class CupAudioTests {

  private static byte[] _Sound(byte flags, short number) =>
    CupContainerTests.Chunk("SNDE", [flags, 0, 0, 0, (byte)number, (byte)(number >> 8), 0, 0, 0, 128]);

  private static CupContainer _Movie(params byte[][] blocks) {
    var header = new byte[16];
    header[6] = 0xe8;
    header[7] = 3;
    var effect = CupContainerTests.Chunk("DATA", CupContainerTests.Chunk("TALK",
      CupContainerTests.Chunk("HSHD", header), CupContainerTests.Chunk("SDAT", [129, 130, 131, 132])));
    var bank = CupContainerTests.Chunk("SFXB", CupContainerTests.Chunk("WRAP",
      CupContainerTests.Chunk("OFFS", [12, 0, 0, 0]), effect));
    return CupContainer.FromBytes(CupContainerTests.Chunk("BEAN", CupContainerTests.Chunk("HEAD", [2, 0, 4, 0, 1, 0]),
      bank, CupContainerTests.Chunk("DATA", blocks.Select(block => CupContainerTests.Chunk("BLOK", block)).ToArray())));
  }

  [Test]
  public void GivenStartsLoopAndStop_WhenRendered_ThenPcmMatchesTimeline() {
    var movie = _Movie(_Sound(0, 1), [], _Sound(1, 1), [], [], _Sound(0, -1));
    var blocks = CupContainer.RenderAudio(movie, 1000).ToArray();
    Assert.Multiple(() => {
      Assert.That(blocks.Select(block => block.StartSample), Is.EqualTo(new long[] { 0, 2, 4, 6, 8, 10 }));
      Assert.That(blocks.SelectMany(block => block.Samples.ToArray()), Is.EqualTo(new short[] {
        256, 512, 768, 1024, 256, 512, 768, 1024, 256, 512, 0, 0,
      }));
    });
  }

  [Test]
  public void GivenConcurrentSounds_WhenRestarted_ThenFirstMatchingVoiceRestarts() {
    var movie = _Movie(_Sound(0, 1).Concat(_Sound(0, 1)).ToArray(), _Sound(2, 1));
    Assert.That(CupContainer.RenderAudio(movie, 1000).SelectMany(block => block.Samples.ToArray()),
      Is.EqualTo(new short[] { 512, 1024, 1024, 1536 }));
  }

  [Test]
  public void GivenFractionalSamplePeriods_WhenRendered_ThenNoRoundingDrift() {
    var movie = _Movie([], [], [], [], []);
    var blocks = CupContainer.RenderAudio(movie, 11025).ToArray();
    Assert.That(blocks.Sum(block => block.Samples.Length), Is.EqualTo(110));
    Assert.That(blocks.All(block => block.Samples.ToArray().All(value => value == 0)), Is.True);
  }

  [Test]
  public void GivenUnknownSound_WhenRendered_ThenRefuses() {
    Assert.Throws<InvalidDataException>(() => CupContainer.RenderAudio(_Movie(_Sound(0, 2)), 1000).ToArray());
  }
}
