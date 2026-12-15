using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Q3;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Q3;

[TestFixture]
public sealed class Q3ContainerTests {

  internal static byte[] RawRecord() {
    var record = new byte[5 + 768 + 64];
    record[0] = 1;
    BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(1), 832);
    record[5 + 3] = 255;
    record.AsSpan(5 + 768).Fill(1);
    return record;
  }

  private static byte[] _Movie() => [
    65, 78, 73, 77, 3, 0, 8, 0, 8, 0, 0x34, 0x12,
    .. RawRecord(),
    0x10, 2, 0, 0, 0, 0, 2,
    0x02, 9, 0, 0, 0, 0x80, 0, 0, 0, 0, 0, 0, 0, 3,
  ];

  [Test]
  [Category("Unit")]
  public void GivenRawAndDeltaRecords_WhenDemuxed_ThenPacketsAndHeaderSurviveRemux() {
    var file = _Movie();
    var container = Q3Container.FromBytes(file);
    var stream = Q3Container.Streams(container).Single();
    var packets = Q3Container.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Q3));
      Assert.That(stream.CodecId, Is.EqualTo("q3"));
      Assert.That(stream.Width, Is.EqualTo(8));
      Assert.That(stream.Height, Is.EqualTo(8));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(3));
      Assert.That(stream.TimeBase, Is.EqualTo(Rational.Unknown));
      Assert.That(stream.ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 0x34, 0x12 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1, 2 }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(RawRecord()));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 0x10, 2, 0, 0, 0, 0, 2 }));
      Assert.That(Q3Container.ReadPackets(container, 1), Is.Empty);
      Assert.That(VideoIO.Mux<Q3Writer>([stream], packets), Is.EqualTo(file));
      Assert.That(VideoFormatRegistry.Mux(VideoFormat.Q3, [stream], packets), Is.EqualTo(file));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedLastRecord_WhenWalked_ThenEarlierPacketsRemainAvailable() {
    var file = _Movie()[..^1];
    using var packets = Q3Container.ReadPackets(Q3Container.FromBytes(file)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(RawRecord()));
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenOversizedRecordLength_WhenWalked_ThenItIsRejected() {
    var file = _Movie();
    file.AsSpan(13, 4).Fill(255);
    Assert.Throws<InvalidDataException>(() => Q3Container.ReadPackets(Q3Container.FromBytes(file)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenOtherSignature_WhenProbed_ThenQ3IsNotClaimed() {
    var file = _Movie();
    file[0] ^= 1;
    Assert.That(Q3Container.MatchesSignature(file), Is.Not.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.Not.EqualTo(VideoFormat.Q3));
    Assert.That(Q3Container.MatchesSignature("FORM1234ANIM"u8), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenExtraStream_WhenMuxed_ThenItIsRefused() {
    var stream = Q3Container.Streams(Q3Container.FromBytes(_Movie())).Single();
    var audio = new MediaStreamInfo { Index = 1, Kind = MediaStreamKind.Audio };
    Assert.Throws<NotSupportedException>(() => Q3Writer.Create([stream, audio], VideoMetadata.Empty));
    Assert.Throws<NotSupportedException>(() => Q3Writer.Create([audio], VideoMetadata.Empty));
  }
}
