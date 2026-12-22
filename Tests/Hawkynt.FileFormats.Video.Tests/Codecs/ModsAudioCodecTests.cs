using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace FileFormat.Codecs.Tests;

/// <summary>The audio codecs found inside MODS records: FastAudio, DS IMA ADPCM and SX.</summary>
[TestFixture]
public sealed class ModsAudioCodecTests {

  // Three stereo FastAudio blocks of seeded random bytes. The digest is that of FFmpeg n9.1's own
  // fastaudio decoder for these bytes, interleaved and converted with lrintf(x * 32768) and
  // saturation; it was captured with a small libavcodec program because no container FFmpeg reads
  // carries FastAudio. Random coefficients drive the filter into saturation, so the clamp is covered too.
  private const string _FAST_AUDIO_BLOCKS =
    "843168cae281ec4618e294c2bf599bd5c001fa3aa0d752b5321d6e0593970fd97867134b59dc974d00fb50d7fb886016aef680cb6b0d1788fc1b3d78af25cdacb827a4c7e5863963ee094007d61d59f7097e9d962be942d9d129402d603644c0ad12346a01652382b805d298cf45ee6224980fbfae18d6df2894629350c515c2ff4c80bd1134d7511d35ca0615c1acf6d65c7c62b23c95f74c26d95e9aa5498d995b513e21af277afc8425656b16ef5cc4d75311fff78b60f1fb9a559989e02d3c35e6355b114da5a1fa2b61a741acbe94efc7939da3045fc41ca5bcb05c5e8e307334727d237663b686c0b6b2d52de9";

  [Test]
  public void FastAudio_RandomBlocks_MatchFFmpeg() {
    var decoder = new FastAudioDecoder(2);
    var planes = decoder.Decode(Convert.FromHexString(_FAST_AUDIO_BLOCKS));
    Assert.That(planes, Has.Length.EqualTo(2));
    Assert.That(planes[0], Has.Length.EqualTo(3 * FastAudioDecoder.SamplesPerBlock));

    var pcm = new byte[planes[0].Length * 4];
    for (var i = 0; i < planes[0].Length; ++i)
      for (var c = 0; c < 2; ++c)
        BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan((i * 2 + c) * 2), FastAudioDecoder.ToPcm16(planes[c][i]));
    Assert.That(Convert.ToHexStringLower(MD5.HashData(pcm)), Is.EqualTo("0eb5f138896c0c8f11c3daa3d52f1fb7"));
  }

  [Test]
  public void FastAudio_BlockSplitOverPackets_KeepsFilterState() {
    var blocks = Convert.FromHexString(_FAST_AUDIO_BLOCKS);
    var whole = new FastAudioDecoder(2).Decode(blocks);
    var split = new FastAudioDecoder(2);
    var first = split.Decode(blocks.AsSpan(0, 80));
    var rest = split.Decode(blocks.AsSpan(80));
    Assert.That(first[1].Concat(rest[1]), Is.EqualTo(whole[1]));
  }

  [TestCase(0)]
  [TestCase(33)]
  public void FastAudio_ImpossibleChannelCount_IsRefused(int channels)
    => Assert.Throws<NotSupportedException>(() => _ = new FastAudioDecoder(channels));

  [Test]
  public void FastAudio_PartialBlock_IsRefused()
    => Assert.Throws<InvalidDataException>(() => new FastAudioDecoder(2).Decode(new byte[79]));

  [TestCase(0f, (short)0)]
  [TestCase(1f, short.MaxValue)]
  [TestCase(-1f, short.MinValue)]
  [TestCase(4f, short.MaxValue)]
  [TestCase(0.5f / 32768, (short)0)]
  [TestCase(1.5f / 32768, (short)2)]
  [TestCase(float.NaN, short.MinValue)]
  public void FastAudio_ToPcm16_RoundsHalfToEvenAndSaturates(float sample, short expected)
    => Assert.That(FastAudioDecoder.ToPcm16(sample), Is.EqualTo(expected));

  [Test]
  public void ImaAdpcm_KeyPacket_PrimesAndExpandsLowNibbleFirst() {
    // Key word, step index 0, predictor 0, then one block starting 0x07 0x00.
    var packet = new byte[4 + 4 + ModsImaAdpcmDecoder.BlockBytes];
    packet[8] = 0x07;
    var decoder = new ModsImaAdpcmDecoder(1);
    var samples = decoder.Decode(packet)[0];

    // 7: 7/8 + 7 + 7/2 + 7/4 = 11, index 8 (step 16); 0: +16/8 = 13, index 7 (14);
    // 0: +14/8 = 14, index 6 (13); 0: +13/8 = 15.
    Assert.That(samples, Has.Length.EqualTo(ModsImaAdpcmDecoder.SamplesPerBlock));
    Assert.That(samples.Take(4), Is.EqualTo(new short[] { 11, 13, 14, 15 }));

    // Without a header the next packet continues: the step has decayed to 7, so zero nibbles hold.
    var next = decoder.Decode(new byte[ModsImaAdpcmDecoder.BlockBytes])[0];
    Assert.That(next, Is.All.EqualTo(samples[^1]));
  }

  [Test]
  public void ImaAdpcm_StepIndexAbove88_IsRefused() {
    var packet = new byte[4 + 4 + ModsImaAdpcmDecoder.BlockBytes];
    packet[4] = 89;
    Assert.Throws<InvalidDataException>(() => new ModsImaAdpcmDecoder(1).Decode(packet));
  }

  [Test]
  public void ImaAdpcm_NoCompleteBlock_IsRefused()
    => Assert.Throws<InvalidDataException>(() => new ModsImaAdpcmDecoder(2).Decode(new byte[100]));

  [TestCase(0)]
  [TestCase(3)]
  public void ImaAdpcm_ImpossibleChannelCount_IsRefused(int channels)
    => Assert.Throws<NotSupportedException>(() => _ = new ModsImaAdpcmDecoder(channels));

  [Test]
  public void Sx_MissingCodebooks_AreRefused()
    => Assert.Throws<InvalidDataException>(() => _ = new SxAudioDecoder(2, new byte[SxAudioDecoder.CodebookBytes]));

  [TestCase(0)]
  [TestCase(3)]
  public void Sx_ImpossibleChannelCount_IsRefused(int channels)
    => Assert.Throws<NotSupportedException>(() => _ = new SxAudioDecoder(channels, new byte[3 * SxAudioDecoder.CodebookBytes]));

  [Test]
  public void Sx_PacketWithoutFrameCount_IsRefused()
    => Assert.Throws<InvalidDataException>(() => new SxAudioDecoder(1, new byte[SxAudioDecoder.CodebookBytes]).Decode(new byte[3]));

  [Test]
  public void Sx_AbsurdFrameCount_IsRefusedBeforeAllocating() {
    var packet = new byte[16];
    BinaryPrimitives.WriteUInt32LittleEndian(packet, uint.MaxValue);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => new SxAudioDecoder(1, new byte[SxAudioDecoder.CodebookBytes]).Decode(packet));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  public void Sx_UnevenFramesPerChannel_AreRefused() {
    var packet = new byte[64];
    BinaryPrimitives.WriteUInt32LittleEndian(packet, 3);
    Assert.Throws<InvalidDataException>(() => new SxAudioDecoder(2, new byte[2 * SxAudioDecoder.CodebookBytes]).Decode(packet));
  }
}
