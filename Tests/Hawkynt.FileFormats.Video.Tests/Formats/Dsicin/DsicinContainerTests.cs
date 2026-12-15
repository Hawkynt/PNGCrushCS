using System;
using System.IO;
using System.Buffers.Binary;
using System.Linq;
using FileFormat.Core;
using FileFormat.Dsicin;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Dsicin;

[TestFixture]
public sealed class DsicinContainerTests {

  internal static byte[] Fixture() => [
    0, 0, 0xAA, 0x55, 3, 0, 0, 0, 2, 0, 1, 0, 0x22, 0x56, 0, 0, 16, 0, 3, 0,
    9, 1, 2, 0, 3, 0, 0, 0, 3, 0, 0, 0, 0x55, 0xAA, 0x55, 0xAA,
    255, 0, 0, 0, 255, 0, 1, 0, 1, 0, 0, 0,
    34, 1, 255, 255, 3, 0, 0, 0, 1, 0, 0, 0, 0x55, 0xAA, 0x55, 0xAA,
    1, 0, 0, 255, 1, 0, 0, 0
  ];

  [Test]
  public void GivenBothPaletteForms_WhenDemuxed_ThenPacketsAndTimingMatch() {
    var file = Fixture();
    var container = DsicinContainer.FromBytes(file);
    var streams = DsicinContainer.Streams(container);
    var packets = DsicinContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Dsicin));
      Assert.That(FileFormat.Idcin.IdcinContainer.MatchesSignature(file), Is.Not.True);
      Assert.That(streams[0].CodecId, Is.EqualTo("dsicinvideo"));
      Assert.That(streams[0].Width, Is.EqualTo(2));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 12)));
      Assert.That(streams[1].CodecId, Is.EqualTo("dsicinaudio"));
      Assert.That(streams[1].SampleRate, Is.EqualTo(22050));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 1 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 0, 2, 0, 9, 255, 0, 0, 0, 255, 0, 1, 0, 1 }));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(new byte[] { 1, 1, 0, 34, 1, 0, 0, 255, 1, 0, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 1, 2 }));
      Assert.That(packets[1].Duration, Is.EqualTo(2));
      Assert.That(packets[3].Duration, Is.EqualTo(1));
    });
  }

  [Test]
  public void GivenDemuxedPackets_WhenRemuxed_ThenFramingSurvives() {
    var original = Fixture();
    var container = DsicinContainer.FromBytes(original);
    var remuxed = VideoIO.Mux<DsicinWriter>(DsicinContainer.Streams(container), DsicinContainer.ReadPackets(container));
    Assert.That(remuxed, Is.EqualTo(original));
  }

  [Test]
  public void GivenTruncatedLastRecord_WhenWalked_ThenFirstRecordSurvives() {
    var file = Fixture();
    var container = DsicinContainer.FromBytes(file[..^1]);
    using var packets = DsicinContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [TestCase(9)]
  [TestCase(34)]
  [TestCase(35)]
  [TestCase(36)]
  [TestCase(37)]
  [TestCase(38)]
  [TestCase(39)]
  public void EveryBitmapCodingIsPreservedWithoutInterpretation(int coding) {
    var file = Fixture();
    file[20] = (byte)coding;
    file[21] = 7; // opaque audio type
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), 123456);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(18), 42);
    var container = DsicinContainer.FromBytes(file);
    var packets = DsicinContainer.ReadPackets(container).ToArray();
    Assert.That(packets[0].Data.Span[3], Is.EqualTo(coding));
    Assert.That(packets[0].ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 7 }));
    Assert.That(VideoIO.Mux<DsicinWriter>(DsicinContainer.Streams(container), packets), Is.EqualTo(file));
  }

  [Test]
  public void MissingAudioInFirstRecordDoesNotConsumePredictorSeed() {
    var file = Fixture().Where((_, i) => i is < 45 or >= 48).ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(28), 0);
    // Last record's original one-byte audio payload cannot initialize DPCM.
    var container = DsicinContainer.FromBytes(file);
    Assert.Throws<InvalidDataException>(() => DsicinContainer.ReadPackets(container).ToArray());
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(53), 2);
    file = [..file, 0];
    container = DsicinContainer.FromBytes(file);
    var packets = DsicinContainer.ReadPackets(container).ToArray();
    Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 0, 1 }));
    Assert.That(packets[2].PresentationTimestamp, Is.Zero);
    Assert.That(packets[2].Duration, Is.EqualTo(1));
    Assert.That(VideoIO.Mux<DsicinWriter>(DsicinContainer.Streams(container), packets), Is.EqualTo(file));
  }

  [Test]
  public void OversizedLengthAndBadMarkerAreRejected() {
    var file = Fixture();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(24), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => DsicinContainer.ReadPackets(DsicinContainer.FromBytes(file)).ToArray());
    file = Fixture();
    file[32] ^= 1;
    Assert.Throws<InvalidDataException>(() => DsicinContainer.ReadPackets(DsicinContainer.FromBytes(file)).ToArray());
  }

  [Test]
  public void GivenWrongMagicOrIdCinHeader_WhenProbed_ThenNotClaimed() {
    var file = Fixture();
    file[0] ^= 1;
    Assert.That(DsicinContainer.MatchesSignature(file), Is.Not.True);
    Assert.That(DsicinContainer.MatchesSignature(new byte[] { 2, 0, 0, 0, 1, 0, 0, 0, 0x22, 0x56, 0, 0, 2, 0, 0, 0, 1, 0, 0, 0 }), Is.Not.True);
  }
}
