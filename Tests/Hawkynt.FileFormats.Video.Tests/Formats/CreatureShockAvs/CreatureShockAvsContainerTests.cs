using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Codecs.Tests;
using FileFormat.Core;
using FileFormat.CreatureShockAvs;

namespace Hawkynt.FileFormats.Video.Tests;

[TestFixture]
public sealed class CreatureShockAvsContainerTests {
  private static byte[] Frame(params byte[][] blocks) {
    var payload = blocks.SelectMany(static b => b).ToArray();
    var frame = new byte[4 + payload.Length];
    frame[0] = 1;
    BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2), (ushort)frame.Length);
    payload.CopyTo(frame, 4);
    return frame;
  }

  private static CreatureShockAvsContainer Container(params byte[][] frames) {
    var header = new byte[16];
    header[0] = 0x77;
    header[1] = 0x57;
    header[2] = 16;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 318);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 198);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 15);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), (uint)frames.Length);
    return CreatureShockAvsContainer.FromBytes(header.Concat(frames.SelectMany(static b => b)).Concat(new byte[4]).ToArray());
  }

  private static byte[] Audio(params byte[] data) => CreatureShockAvsVideoDecoderTests.Block(0, 2, data);

  [Test]
  public void GivenVocSplitAcrossFramesWhenDemuxedThenPcmAndVideoRetainTheirOwnClocks() {
    var intra = CreatureShockAvsVideoDecoderTests.Intra();
    var container = Container(
      Frame(Audio(1, 6, 0), intra),
      Frame(Audio(0, 166, 0, 10, 20), intra),
      Frame(Audio(30, 40, 2, 2, 0, 0, 50, 60, 0)));
    var streams = CreatureShockAvsContainer.Streams(container);
    Assert.That(streams.Count, Is.EqualTo(2));
    Assert.That(streams[1].Kind, Is.EqualTo(MediaStreamKind.Audio));
    Assert.That(streams[1].SampleRate, Is.EqualTo(11111));
    Assert.That(streams[1].Channels, Is.EqualTo(1));
    Assert.That(streams[1].BitsPerSample, Is.EqualTo(8));
    var packets = CreatureShockAvsContainer.ReadPackets(container).ToArray();
    var audio = packets.Where(static p => p.StreamIndex == 1).ToArray();
    Assert.That(audio.SelectMany(static p => p.Data.ToArray()), Is.EqualTo(new byte[] { 10, 20, 30, 40, 50, 60 }));
    Assert.That(audio.Select(static p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 2, 4 }));
    Assert.That(audio.Select(static p => p.Duration), Is.EqualTo(new long?[] { 2, 2, 2 }));
    Assert.That(packets.Where(static p => p.StreamIndex == 0).Select(static p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
  }

  [Test]
  public void GivenNonPcmPackingWhenReadThenItIsRefused() {
    var container = Container(Frame(Audio(1, 3, 0, 0, 166, 1, 42)));
    Assert.Throws<NotSupportedException>(() => CreatureShockAvsContainer.Streams(container));
  }

  [Test]
  public void GivenTruncatedVocWhenReadThenItIsRefused() {
    var container = Container(Frame(Audio(1, 5, 0, 0, 166, 0, 42)));
    Assert.Throws<InvalidDataException>(() => CreatureShockAvsContainer.ReadPackets(container).ToArray());
  }
}
