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
    Assert.That(Q3Container.MatchesSignature("ANIM\0\0\u0001\u002AAHDR\0\0\u0003\u0006"u8), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenExtraStream_WhenMuxed_ThenItIsRefused() {
    var stream = Q3Container.Streams(Q3Container.FromBytes(_Movie())).Single();
    var audio = new MediaStreamInfo { Index = 1, Kind = MediaStreamKind.Audio };
    Assert.Throws<NotSupportedException>(() => Q3Writer.Create([stream, audio], VideoMetadata.Empty));
    Assert.Throws<NotSupportedException>(() => Q3Writer.Create([audio], VideoMetadata.Empty));
  }
  [TestCase(768, true)]
  [TestCase(3, false)]
  [Category("Unit")]
  public void GivenExplicitPaletteUpdate_WhenDemuxed_ThenOnlyFullPaletteIsIndependent(int paletteSize, bool independent) {
    var first = RawRecord();
    var update = new byte[5 + 4 + paletteSize + 64];
    update[0] = 0x21;
    BinaryPrimitives.WriteUInt32LittleEndian(update.AsSpan(1), (uint)(update.Length - 5));
    BinaryPrimitives.WriteUInt32LittleEndian(update.AsSpan(5), (uint)paletteSize);
    update[9] = 123;
    byte[] file = [65, 78, 73, 77, 2, 0, 8, 0, 8, 0, 0, 0, ..first, ..update];
    var container = Q3Container.FromBytes(file);
    var packets = Q3Container.ReadPackets(container).ToArray();
    Assert.That(packets[1].IsKeyFrame, Is.EqualTo(independent));
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(update));
    Assert.That(VideoIO.Mux<Q3Writer>(Q3Container.Streams(container), packets), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenDeclaredCountMismatch_WhenWalked_ThenTrailingBytesAreRejected() {
    var file = _Movie();
    file[4] = 2;
    Assert.Throws<InvalidDataException>(() => Q3Container.ReadPackets(Q3Container.FromBytes(file)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenUnrepresentablePacket_WhenMuxed_ThenWriterRefusesWithoutChangingCount() {
    var stream = Q3Container.Streams(Q3Container.FromBytes(_Movie())).Single();
    var writer = Q3Writer.Create([stream], VideoMetadata.Empty);
    var record = RawRecord();
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, record[..^1])));
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(new(0, record, PresentationTimestamp: 4)));
    writer.WritePacket(new(0, record));
    var file = writer.Finish();
    Assert.That(Q3Container.ReadPackets(Q3Container.FromBytes(file)).Count(), Is.EqualTo(1));
  }

  [Test]
  [Category("ExternalTool")]
  public void OriginalHindCorpusRoundTripsByteForByte() {
    var directory = Environment.GetEnvironmentVariable("Q3_SAMPLE_DIR");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive("Set Q3_SAMPLE_DIR to a legally obtained Hind installation.");

    var paths = Directory.EnumerateFiles(directory!, "*", SearchOption.AllDirectories)
      .Where(static path => string.Equals(Path.GetExtension(path), ".q3", StringComparison.OrdinalIgnoreCase))
      .ToArray();
    Assert.That(paths, Is.Not.Empty, "No Q3 assets found in Q3_SAMPLE_DIR.");
    foreach (var path in paths) {
      var bytes = File.ReadAllBytes(path);
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Q3), path);
      var container = Q3Container.FromBytes(bytes);
      var streams = Q3Container.Streams(container);
      var remux = VideoIO.Mux<Q3Writer>(streams, Q3Container.ReadPackets(container), Q3Container.Metadata(container));
      Assert.That(remux, Is.EqualTo(bytes), path);
      bytes[0] ^= 1;
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.Not.EqualTo(VideoFormat.Q3), path);
    }
  }
}
