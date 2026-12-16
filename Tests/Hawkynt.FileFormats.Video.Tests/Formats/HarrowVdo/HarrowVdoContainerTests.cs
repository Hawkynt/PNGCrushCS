using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.HarrowVdo;

namespace Hawkynt.FileFormats.Video.Tests;

[TestFixture]
public sealed class HarrowVdoContainerTests {

  private static byte[] _Fixture(ushort version) {
    var data = new byte[784 + 19 + 16];
    "Artform\0"u8.CopyTo(data);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), version);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 1);
    data[14] = 17;
    data[16 + 7] = 123;
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(788), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(790), 1);
    data[792] = 42;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(796), 3);
    data[800] = 1;
    data[801] = 2;
    data[802] = 3;
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(803), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(805), 1);
    BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(807), -2);
    BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(809), -1);
    return data;
  }

  [TestCase(0)]
  [TestCase(1)]
  [Category("Unit")]
  public void GivenRecords_WhenDemuxedAndRemuxed_ThenAllBytesArePreserved(int version) {
    var data = _Fixture((ushort)version);
    var container = HarrowVdoContainer.FromBytes(data);
    var streams = HarrowVdoContainer.Streams(container);
    var stream = streams.Single();
    var packets = HarrowVdoContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(stream.CodecId, Is.EqualTo("vdo"));
      Assert.That(stream.Width, Is.EqualTo(2));
      Assert.That(stream.Height, Is.EqualTo(1));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(8));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(data[16..784]));
      Assert.That(stream.ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { (byte)version, 0, 17, 0 }));
      Assert.That(packets.Length, Is.EqualTo(2));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(data[784..803]));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(data[803..]));
    });
    var writer = HarrowVdoWriter.Create(streams, HarrowVdoContainer.Metadata(container));
    foreach (var packet in packets)
      writer.WritePacket(packet);
    Assert.That(writer.Finish(), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncation_WhenWalkingPackets_ThenCompleteRecordsSurvive() {
    var data = _Fixture(1);
    using var packets = HarrowVdoContainer.ReadPackets(HarrowVdoContainer.FromBytes(data[..^1])).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(data[784..803]));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
    var truncatedPayload = data[..802];
    Assert.Throws<InvalidDataException>(() => HarrowVdoContainer.ReadPackets(HarrowVdoContainer.FromBytes(truncatedPayload)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenWrongSignatureOrVersion_WhenOpening_ThenRefuse() {
    var data = _Fixture(1);
    Assert.That(HarrowVdoContainer.FileExtensions, Is.EqualTo(new[] { ".vdo", ".vd" }));
    Assert.That(HarrowVdoContainer.MatchesSignature(data), Is.True);
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.HarrowVdo));
    data[0] ^= 1;
    Assert.That(HarrowVdoContainer.MatchesSignature(data), Is.Null);
    Assert.That(VideoFormatRegistry.Detect(data), Is.Not.EqualTo(VideoFormat.HarrowVdo));
    Assert.Throws<NotSupportedException>(() => HarrowVdoContainer.FromBytes(data));
    Assert.Throws<NotSupportedException>(() => HarrowVdoContainer.FromBytes(_Fixture(2)));
  }

  [Test]
  [Category("Unit")]
  public void GivenHeaderOnly_WhenRemuxedThroughRegistry_ThenHeaderSurvives() {
    var data = _Fixture(1)[..784];
    var streams = VideoFormatRegistry.ReadStreams(data);
    Assert.That(VideoFormatRegistry.ReadPackets(data), Is.Empty);
    Assert.That(VideoFormatRegistry.Mux(VideoFormat.HarrowVdo, streams,
      VideoFormatRegistry.ReadPackets(data), VideoFormatRegistry.ReadMetadata(data)), Is.EqualTo(data));
  }

  [TestCase(0u)]
  [TestCase(1u)]
  [TestCase(0x7FFFFFFFu)]
  [TestCase(uint.MaxValue)]
  [Category("Unit")]
  public void GivenDeclaredSize_WhenBeyondAvailableBytes_ThenRefuse(uint size) {
    var data = _Fixture(1)[..800];
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(796), size);
    var container = HarrowVdoContainer.FromBytes(data);
    var packets = HarrowVdoContainer.ReadPackets(container);
    if (size == 0) {
      Assert.That(packets.Single().Data.Length, Is.EqualTo(16));
      return;
    }
    Assert.Throws<InvalidDataException>(() => packets.ToArray());
    var writer = HarrowVdoWriter.Create(HarrowVdoContainer.Streams(container), VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, data.AsMemory(784))));
  }

  [Test]
  [Category("Unit")]
  public void GivenInvalidHeader_WhenOpening_ThenRefuse() {
    var data = _Fixture(1);
    Assert.Throws<InvalidDataException>(() => HarrowVdoContainer.FromBytes(data[..783]));
    data[10] = 0;
    Assert.Throws<InvalidDataException>(() => HarrowVdoContainer.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void GivenRegisteredStream_WhenEnumeratedTwice_ThenPacketOrderAndBytesArePreserved() {
    var data = _Fixture(0);
    var streams = VideoFormatRegistry.ReadStreams(data);
    var packets = VideoFormatRegistry.ReadPackets(data, 0);
    var first = packets.Select(p => p.Data.ToArray()).ToArray();
    Assert.That(packets.Select(p => p.Data.ToArray()).ToArray(), Is.EqualTo(first));
    Assert.That(VideoFormatRegistry.ReadPackets(data, 1), Is.Empty);
    Assert.That(VideoFormatRegistry.Mux(VideoFormat.HarrowVdo, streams, packets), Is.EqualTo(data));
    Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(streams.Single()));
  }

  [Test]
  [Category("Unit")]
  public void GivenWrongStreamOrPacket_WhenMuxing_ThenRefuse() {
    var container = HarrowVdoContainer.FromBytes(_Fixture(1));
    var streams = HarrowVdoContainer.Streams(container);
    var writer = HarrowVdoWriter.Create(streams, VideoMetadata.Empty);
    Assert.Throws<NotSupportedException>(() => HarrowVdoWriter.Create([], VideoMetadata.Empty));
    Assert.Throws<NotSupportedException>(() => HarrowVdoWriter.Create(streams, new VideoMetadata { Title = "unrepresentable" }));
    Assert.Throws<NotSupportedException>(() => HarrowVdoWriter.Create([streams[0], streams[0]], VideoMetadata.Empty));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[17])));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[15])));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(1, new byte[16])));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[16], PresentationTimestamp: 10)));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[16], IsKeyFrame: true)));
    writer.Finish();
    Assert.Throws<InvalidOperationException>(() => writer.WritePacket(new(0, new byte[16])));
    Assert.Throws<InvalidOperationException>(() => writer.Finish());
  }
}
