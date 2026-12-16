using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.C93;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Formats.C93;

[TestFixture]
public sealed class C93ContainerTests {

  private static byte[] _Fixture() {
    var file = new byte[4096];
    file[0] = 1;
    file[2] = 1;
    file[3] = 2;
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(2048), 128);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(2052), 135);
    file[2176] = 1;
    file[2178] = 0xEE;
    file[2183] = 1;
    file[2185] = 0xFF;
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(2186), 768);
    file[2188] = 42;
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(2956), 26);
    "Creative Voice File"u8.CopyTo(file.AsSpan(2958));
    file[2977] = 0x1A;
    file[2978] = 26;
    return file;
  }

  [Test]
  [Category("Unit")]
  public void GivenIndexedFrames_WhenDemuxed_ThenPaletteAndSoundBelongToSecondFrame() {
    var file = _Fixture();
    Assert.That(C93Container.MatchesSignature(file), Is.True);
    var container = C93Container.FromBytes(file);
    var streams = C93Container.Streams(container);
    var packets = C93Container.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].Width, Is.EqualTo(320));
      Assert.That(streams[0].Height, Is.EqualTo(192));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(2, 25)));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(packets, Has.Length.EqualTo(3));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 2, 0xEE }));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[1].Data.Span[0], Is.EqualTo(1));
      Assert.That(packets[1].Data.Span[2], Is.EqualTo(42));
      Assert.That(packets[1].IsKeyFrame, Is.False);
      Assert.That(packets[2].StreamIndex, Is.EqualTo(1));
      Assert.That(packets[2].PresentationTimestamp, Is.EqualTo(1));
      Assert.That(packets[2].Data.Length, Is.EqualTo(26));
      Assert.That(C93Container.ReadFrame(container, 1).First().Data.ToArray(), Is.EqualTo(packets[1].Data.ToArray()));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenNativePackets_WhenRemuxed_ThenPayloadsAndTimingSurvive() {
    var original = C93Container.FromBytes(_Fixture());
    var packets = C93Container.ReadPackets(original).ToArray();
    var output = VideoIO.Mux<C93Writer>(C93Container.Streams(original), packets);
    var copy = C93Container.ReadPackets(C93Container.FromBytes(output)).ToArray();
    Assert.Multiple(() => {
      Assert.That(copy.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
      Assert.That(copy.Select(p => p.PresentationTimestamp), Is.EqualTo(packets.Select(p => p.PresentationTimestamp)));
      Assert.That(copy.Select(p => p.StreamIndex), Is.EqualTo(packets.Select(p => p.StreamIndex)));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedPalette_WhenWalking_ThenFirstFrameSurvives() {
    var container = C93Container.FromBytes(_Fixture()[..2200]);
    using var packets = C93Container.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenMoreThan32Frames_WhenMuxed_ThenIndexSpansMultipleBlocks() {
    var stream = C93Container.Streams(C93Container.FromBytes(_Fixture()))[0];
    var packets = Enumerable.Range(0, 33)
      .Select(i => new CodedPacket(0, new byte[] { (byte)(i == 0 ? 2 : 0), 0xEE }, i, i, 1, i == 0));
    var file = VideoIO.Mux<C93Writer>([stream], packets);
    var container = C93Container.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(file[3], Is.EqualTo(32));
      Assert.That(file[7], Is.EqualTo(1));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(4)), Is.EqualTo(2));
      Assert.That(C93Container.ReadFrame(container, 32).Single().PresentationTimestamp, Is.EqualTo(32));
      Assert.That(C93Container.ReadPackets(container).Count(), Is.EqualTo(33));
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.C93));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenPcmVoc_WhenDemuxed_ThenSampleClockAndPayloadArePreserved() {
    var file = _Fixture();
    // Two complete VOC files in two frames; move the second frame to make room.
    file.AsSpan(2183, 803).CopyTo(file.AsSpan(2220));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(2052), 172);
    _PcmVoc(file.AsSpan(2181), [1, 2, 3]);
    _PcmVoc(file.AsSpan(2993), [4, 5, 6, 7]);
    var container = C93Container.FromBytes(file);
    var streams = C93Container.Streams(container);
    var audio = C93Container.ReadPackets(container).Where(p => p.StreamIndex == 1).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams[1].Codec, Is.EqualTo(new CodecTag(1)));
      Assert.That(streams[1].SampleRate, Is.EqualTo(10000));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
      Assert.That(streams[1].BitsPerSample, Is.EqualTo(8));
      Assert.That(audio.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [1, 2, 3], [4, 5, 6, 7] }));
      Assert.That(audio.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 3 }));
      Assert.That(audio.Select(p => p.Duration), Is.EqualTo(new long?[] { 3, 4 }));
      Assert.That(C93Container.ReadFrame(container, 1).Last().PresentationTimestamp, Is.EqualTo(3));
    });
    var remux = VideoIO.Mux<C93Writer>(streams, C93Container.ReadPackets(container));
    var copy = C93Container.ReadPackets(C93Container.FromBytes(remux)).Where(p => p.StreamIndex == 1).ToArray();
    Assert.That(copy.Select(p => p.ContainerPrivateData.ToArray()), Is.EqualTo(audio.Select(p => p.ContainerPrivateData.ToArray())));
  }

  private static void _PcmVoc(Span<byte> field, ReadOnlySpan<byte> samples) {
    var length = 33 + samples.Length;
    BinaryPrimitives.WriteUInt16LittleEndian(field, (ushort)length);
    var voc = field.Slice(2, length);
    voc.Clear();
    "Creative Voice File"u8.CopyTo(voc);
    voc[19] = 0x1A;
    voc[20] = 26;
    BinaryPrimitives.WriteUInt16LittleEndian(voc[22..], 0x010A);
    BinaryPrimitives.WriteUInt16LittleEndian(voc[24..], 0x1129);
    voc[26] = 1;
    voc[27] = (byte)(samples.Length + 2);
    voc[30] = 156;
    samples.CopyTo(voc[32..]);
  }

  [Test]
  [Category("Unit")]
  public void GivenStereo16BitPcm_WhenMuxed_ThenNewVocHeaderAndSamplesRoundTrip() {
    var video = C93Container.Streams(C93Container.FromBytes(_Fixture()))[0];
    var audio = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1),
      SampleRate = 22050, Channels = 2, BitsPerSample = 16, TimeBase = new(1, 22050),
    };
    byte[] samples = [1, 2, 3, 4, 5, 6, 7, 8];
    var file = VideoIO.Mux<C93Writer>([video, audio], [
      new CodedPacket(0, new byte[] { 2, 0xEE }, 0, 0),
      new CodedPacket(1, samples, 0, 0, 2),
    ]);
    var result = C93Container.FromBytes(file);
    var info = C93Container.Streams(result)[1];
    var packet = C93Container.ReadPackets(result).Last();
    Assert.Multiple(() => {
      Assert.That(info.SampleRate, Is.EqualTo(22050));
      Assert.That(info.Channels, Is.EqualTo(2));
      Assert.That(info.BitsPerSample, Is.EqualTo(16));
      Assert.That(packet.Data.ToArray(), Is.EqualTo(samples));
      Assert.That(packet.Duration, Is.EqualTo(2));
      Assert.That(packet.ContainerPrivateData.Span[26], Is.EqualTo(9));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenDamagedIndex_WhenOpening_ThenRefused() {
    var file = _Fixture();
    file[0] ^= 1;
    Assert.That(C93Container.MatchesSignature(file), Is.Not.True);
    Assert.Throws<InvalidDataException>(() => C93Container.FromBytes(file));
  }
}
