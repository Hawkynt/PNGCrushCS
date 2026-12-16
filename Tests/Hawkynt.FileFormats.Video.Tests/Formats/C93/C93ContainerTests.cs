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
  public void GivenDamagedIndex_WhenOpening_ThenRefused() {
    var file = _Fixture();
    file[0] ^= 1;
    Assert.That(C93Container.MatchesSignature(file), Is.Not.True);
    Assert.Throws<InvalidDataException>(() => C93Container.FromBytes(file));
  }
}
