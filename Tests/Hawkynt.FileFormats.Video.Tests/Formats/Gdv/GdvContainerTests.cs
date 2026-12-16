using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Gdv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Gdv;

[TestFixture]
public sealed class GdvContainerTests {

  internal static byte[] Fixture(int soundFlags = 0) {
    var audioSize = soundFlags == 0 ? 0 : 4 * (1 + ((soundFlags >> 1) & 1)) * (1 + ((soundFlags >> 2) & 1)) / (1 + ((soundFlags >> 3) & 1));
    var file = new byte[24 + 768 + 2 * audioSize + 8 + 768 + 8];
    BinaryPrimitives.WriteUInt32LittleEndian(file, 0x29111994);
    void Put(int offset, int value) => BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(offset), (ushort)value);
    Put(6, 2);
    Put(8, 10);
    Put(10, soundFlags);
    Put(12, soundFlags == 0 ? 0 : 40);
    Put(14, 1);
    Put(16, 768);
    Put(20, 2);
    Put(22, 2);
    file[24 + 3] = 63;
    var at = 24 + 768 + audioSize;
    Put(at, 0x1305);
    Put(at + 2, 768);
    file[at + 4] = 0x41;
    file[at + 8] = 42;
    at += 8 + 768 + audioSize;
    Put(at, 0x1305);
    file[at + 4] = 3;
    return file;
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(7)]
  [TestCase(13)]
  [Category("Unit")]
  public void GivenTwoIntervals_WhenRemuxed_ThenPacketsAndHeaderSurvive(int flags) {
    var bytes = Fixture(flags);
    Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Gdv));
    var container = GdvContainer.FromBytes(bytes);
    var streams = GdvContainer.Streams(container);
    Assert.That(streams.Count, Is.EqualTo(flags == 0 ? 1 : 2));
    Assert.That(streams[0].Width, Is.EqualTo(2));
    Assert.That(streams[0].Height, Is.EqualTo(2));
    Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(10, 1)));
    Assert.That(streams[0].CodecPrivateData.Length, Is.EqualTo(768));
    var packets = GdvContainer.ReadPackets(container).ToArray();
    var video = packets.Where(p => p.StreamIndex == 0).ToArray();
    Assert.That(video.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
    Assert.That(video.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false }));
    Assert.That(video[0].Data.Length, Is.EqualTo(772));
    Assert.That(video[0].Data.Span[4], Is.EqualTo(42));
    if (flags != 0) {
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 1, 0 }));
      Assert.That(packets[2].PresentationTimestamp, Is.EqualTo(4L));
    }
    var remuxed = VideoFormatRegistry.Mux(VideoFormat.Gdv, streams, packets, GdvContainer.Metadata(container));
    Assert.That(remuxed, Is.EqualTo(bytes));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedSecondFrame_WhenEnumerated_ThenFirstPacketSurvives() {
    var container = GdvContainer.FromBytes(Fixture()[..^1]);
    using var packets = GdvContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.Length, Is.EqualTo(772));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenWrongMagic_WhenProbed_ThenGdvIsNotClaimed() {
    var bytes = Fixture();
    bytes[0] ^= 1;
    Assert.That(GdvContainer.MatchesSignature(bytes), Is.Not.True);
    Assert.That(VideoFormatRegistry.Detect(bytes), Is.Not.EqualTo(VideoFormat.Gdv));
  }
}
