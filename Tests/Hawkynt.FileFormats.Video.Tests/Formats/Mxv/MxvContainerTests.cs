using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mxv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mxv;

[TestFixture]
public sealed class MxvContainerTests {

  private static byte[] _Fixture() {
    // Two video records, one two-sample PCM second, three payloads.
    var data = new byte[75];
    "Archivo MXV.\u001a"u8.CopyTo(data);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(13), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(17), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(19), 1);
    data[21] = 8;
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(22), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28), 2);
    data[30] = 8;
    data[31] = 1;
    data[32] = 7;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(33), 71);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(37), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(41), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(45), 123);
    data[49] = 2;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(50), 74);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(54), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(58), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(62), 456);
    data[66] = 5;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(67), 72);
    data[71] = 42;
    data[72] = 10;
    data[73] = 20;
    data[74] = 43;
    return data;
  }

  [Test]
  [Category("Unit")]
  public void LegacyTablesPreservePayloadAndPrivateFields() {
    var container = MxvContainer.FromBytes(_Fixture());
    var streams = MxvContainer.Streams(container);
    var packets = MxvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].CodecId, Is.EqualTo("yo-mxv"));
      Assert.That(streams[0].Width, Is.EqualTo(2));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(2, 1)));
      Assert.That(streams[1].SampleRate, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0 }));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [42], [10, 20], [43] }));
      Assert.That(packets[2].PresentationTimestamp, Is.EqualTo(1));
      Assert.That(packets[2].ContainerPrivateData.Span[8], Is.EqualTo(5));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(packets[2].ContainerPrivateData.Span[4..]), Is.EqualTo(456));
      Assert.That(MxvContainer.ReadPackets(container, 1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 10, 20 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void PacketCopyPreservesTablesAndPayloads() {
    var original = MxvContainer.FromBytes(_Fixture());
    var packets = MxvContainer.ReadPackets(original).ToArray();
    var bytes = VideoIO.Mux<MxvWriter>(MxvContainer.Streams(original), packets);
    var copied = MxvContainer.FromBytes(bytes);
    var actual = MxvContainer.ReadPackets(copied).ToArray();
    Assert.Multiple(() => {
      Assert.That(actual.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
      Assert.That(actual.Select(p => p.ContainerPrivateData.ToArray()), Is.EqualTo(packets.Select(p => p.ContainerPrivateData.ToArray())));
      Assert.That(actual.Select(p => p.PresentationTimestamp), Is.EqualTo(packets.Select(p => p.PresentationTimestamp)));
      Assert.That(MxvContainer.Streams(copied)[0].ContainerPrivateData.ToArray(), Is.EqualTo(MxvContainer.Streams(original)[0].ContainerPrivateData.ToArray()));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedPayloadFailsOnlyWhenReached() {
    var container = MxvContainer.FromBytes(_Fixture()[..^1]);
    using var packets = MxvContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void SignatureAndTableBoundsAreChecked() {
    var data = _Fixture();
    Assert.That(MxvContainer.MatchesSignature(data), Is.True);
    data[0] ^= 1;
    Assert.That(MxvContainer.MatchesSignature(data), Is.Not.True);
    Assert.Throws<NotSupportedException>(() => MxvContainer.FromBytes(data));
    Assert.Throws<InvalidDataException>(() => MxvContainer.FromBytes(_Fixture()[..60]));
    Assert.Throws<NotSupportedException>(() => MxvContainer.FromBytes("Archivo MXV.\u001aFHDR"u8.ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void MissingPacketPrivateFieldsAreRefused() {
    var container = MxvContainer.FromBytes(_Fixture());
    var writer = MxvWriter.Create(MxvContainer.Streams(container), VideoMetadata.Empty);
    var packet = MxvContainer.ReadPackets(container).First();
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(packet with { ContainerPrivateData = default }));
  }

  [Test]
  [Category("Unit")]
  public void AudioOnlyUsesStreamZeroAndPreservesPcm() {
    var data = new byte[41];
    "Archivo MXV.\u001a"u8.CopyTo(data);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28), 1);
    data[30] = 16;
    data[31] = 2;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(33), 37);
    new byte[] { 1, 2, 3, 4 }.CopyTo(data, 37);
    var container = MxvContainer.FromBytes(data);
    var stream = MxvContainer.Streams(container).Single();
    var packet = MxvContainer.ReadPackets(container).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Audio));
      Assert.That(stream.Index, Is.Zero);
      Assert.That(stream.Channels, Is.EqualTo(2));
      Assert.That(stream.BitsPerSample, Is.EqualTo(16));
      Assert.That(packet.StreamIndex, Is.Zero);
      Assert.That(packet.Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
      Assert.That(VideoIO.Mux<MxvWriter>([stream], [packet]), Is.EqualTo(data));
    });
  }

  [Test]
  [Category("Unit")]
  public void RegistryRecognizesCaimanSignature() {
    Assert.That(VideoFormatRegistry.Detect(_Fixture()), Is.EqualTo(VideoFormat.Mxv));
  }

  [Test]
  [Category("Unit")]
  public void OffsetIntoHeaderAndHugeTableAreRejected() {
    var data = _Fixture();
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(33), 13);
    var container = MxvContainer.FromBytes(data);
    Assert.Throws<InvalidDataException>(() => MxvContainer.ReadPackets(container).First());
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(13), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => MxvContainer.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void IndexedAccessSkipsDamagedEarlierPayloadAndChecksBounds() {
    var data = _Fixture();
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(33), 13);
    var container = MxvContainer.FromBytes(data);
    Assert.Multiple(() => {
      Assert.That(MxvContainer.ReadPacket(container, 0, 1).Data.ToArray(), Is.EqualTo(new byte[] { 43 }));
      Assert.That(MxvContainer.ReadPacket(container, 0, 1).IsKeyFrame, Is.True);
      Assert.That(MxvContainer.ReadPacket(container, 1, 0).Data.ToArray(), Is.EqualTo(new byte[] { 10, 20 }));
      Assert.Throws<InvalidDataException>(() => MxvContainer.ReadPacket(container, 0, 0));
      Assert.Throws<ArgumentOutOfRangeException>(() => MxvContainer.ReadPacket(container, 0, -1));
      Assert.Throws<ArgumentOutOfRangeException>(() => MxvContainer.ReadPacket(container, 0, 2));
      Assert.Throws<ArgumentOutOfRangeException>(() => MxvContainer.ReadPacket(container, 2, 0));
    });
  }

  [TestCase(8, false)]
  [TestCase(16, true)]
  [TestCase(24, false)]
  [Category("Unit")]
  public void KeyframeClaimsAreLimitedToDocumentedIntraLayouts(int depth, bool keyframe) {
    var data = _Fixture();
    data[21] = (byte)depth;
    var container = MxvContainer.FromBytes(data);
    Assert.That(MxvContainer.ReadPacket(container, 0, 0).IsKeyFrame, Is.EqualTo(keyframe));
  }

  [Test]
  [Category("Unit")]
  public void MetadataReportsLongerNominalStreamDuration() {
    var data = _Fixture();
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(22), 1);
    var container = MxvContainer.FromBytes(data);
    Assert.That(MxvContainer.Metadata(container).Duration, Is.EqualTo(TimeSpan.FromSeconds(2)));
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(22), 4);
    container = MxvContainer.FromBytes(data);
    Assert.That(MxvContainer.Metadata(container).Duration, Is.EqualTo(TimeSpan.FromSeconds(1)));
  }
}
