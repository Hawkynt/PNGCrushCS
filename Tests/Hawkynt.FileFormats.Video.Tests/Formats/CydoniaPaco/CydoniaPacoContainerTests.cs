using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.CydoniaPaco;

namespace Hawkynt.FileFormats.Video.Tests.Formats.CydoniaPaco;

[TestFixture]
public sealed class CydoniaPacoContainerTests {

  // Synthetic records, not a decodable movie or an oracle capture.
  private static byte[] _File() => [
    80, 97, 99, 111, 1, 7, 0, 0, 0, 128, 2, 64, 1, 2, 0, 1,
    4, 3, 0, 0, 0, 1, 2, 3,
    3, 2, 0, 0, 0, 10, 11,
    5, 2, 0, 0, 0, 12, 13,
    4, 3, 0, 0, 0, 4, 5, 6,
    20, 4, 0, 0, 0, 2, 0, 0, 0,
    50, 1, 0, 0, 0, 14,
    2, 1, 0, 0, 0, 15,
  ];

  [Test]
  [Category("Unit")]
  public void MixedChunksKeepTheirOrderAndRoundTripExactly() {
    var file = _File();
    var container = CydoniaPacoContainer.FromBytes(file);
    var streams = CydoniaPacoContainer.Streams(container);
    var packets = CydoniaPacoContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(CydoniaPacoContainer.MatchesSignature(file), Is.True);
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.CydoniaPaco));
      Assert.That(CydoniaPacoContainer.MatchesSignature(file.AsSpan(0, 8)), Is.Not.True);
      Assert.That(streams.Select(s => s.Kind), Is.EqualTo(new[] { MediaStreamKind.Video, MediaStreamKind.Audio, MediaStreamKind.Data }));
      Assert.That(streams[0].CodecId, Is.EqualTo("cydonia"));
      Assert.That(streams[0].Width, Is.EqualTo(640));
      Assert.That(streams[0].Height, Is.EqualTo(320));
      Assert.That(streams[0].BitsPerPixel, Is.EqualTo(8));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 2, 0, 1, 2, 1, 2, 0 }));
      Assert.That(packets.Select(p => p.ContainerPrivateData.Span[0]), Is.EqualTo(new byte[] { 4, 3, 5, 4, 20, 50, 2 }));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 10, 11 }));
      Assert.That(packets[6].PresentationTimestamp, Is.EqualTo(1));
      Assert.That(VideoIO.Mux<CydoniaPacoWriter>(streams, packets), Is.EqualTo(file));
    });
    file[0] ^= 1;
    Assert.That(CydoniaPacoContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void TruncatedLastChunkLeavesEarlierPacketsAvailable() {
    var container = CydoniaPacoContainer.FromBytes(_File()[..^1]);
    using var packets = CydoniaPacoContainer.ReadPackets(container).GetEnumerator();
    for (var i = 0; i < 6; ++i)
      Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void OversizedChunkIsRejectedWithoutAllocatingItsPayload() {
    var file = _File();
    file.AsSpan(17, 4).Fill(255);
    var container = CydoniaPacoContainer.FromBytes(file);
    Assert.Throws<InvalidDataException>(() => CydoniaPacoContainer.ReadPackets(container).ToArray());
  }

  [TestCase(22050, 11025, 1)]
  [TestCase(44100, 22050, 1)]
  [TestCase(88200, 22050, 2)]
  [TestCase(2, 0, 0)]
  [Category("Unit")]
  public void AudioGeometryUsesOnlyTheDocumentedFirstBlockHeuristic(int size, int rate, int channels) {
    var file = new byte[16 + 5 + size];
    _File().AsSpan(0, 16).CopyTo(file);
    file[16] = 5;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(17), (uint)size);
    var container = CydoniaPacoContainer.FromBytes(file);
    var streams = CydoniaPacoContainer.Streams(container);
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[1].SampleRate, Is.EqualTo(rate));
      Assert.That(streams[1].Channels, Is.EqualTo(channels));
      Assert.That(CydoniaPacoContainer.ReadPackets(container).Single().Data.Length, Is.EqualTo(size));
    });
  }

  [Test]
  [Category("Unit")]
  public void UnpalettedVideoAndUnknownControlRoundTripWithoutAudio() {
    byte[] file = [
      80, 97, 99, 111, 1, 7, 0, 0, 0, 128, 2, 64, 1, 1, 0, 0,
      3, 1, 0, 0, 0, 42,
      255, 0, 0, 0, 0,
    ];
    var container = CydoniaPacoContainer.FromBytes(file);
    var streams = CydoniaPacoContainer.Streams(container);
    var packets = CydoniaPacoContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Select(s => s.Kind), Is.EqualTo(new[] { MediaStreamKind.Video, MediaStreamKind.Data }));
      Assert.That(streams[0].BitsPerPixel, Is.EqualTo(16));
      Assert.That(packets[1].ContainerPrivateData.Span[0], Is.EqualTo(255));
      Assert.That(packets[1].Data.IsEmpty, Is.True);
      Assert.That(VideoIO.Mux<CydoniaPacoWriter>(streams, packets), Is.EqualTo(file));
      Assert.That(VideoFormatRegistry.Mux(VideoFormat.CydoniaPaco, streams, packets), Is.EqualTo(file));
    });
  }

  [TestCase(1, 0)]
  [TestCase(20, 1)]
  [Category("Unit")]
  public void RejectsDuplicateInitializationAndMalformedSilence(byte type, int length) {
    var file = new byte[16 + 5 + length];
    _File().AsSpan(0, 16).CopyTo(file);
    file[16] = type;
    file[17] = (byte)length;
    var container = CydoniaPacoContainer.FromBytes(file);
    Assert.Throws<InvalidDataException>(() => CydoniaPacoContainer.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void MuxRejectsMissingChunkIdentity() {
    var container = CydoniaPacoContainer.FromBytes(_File());
    var writer = CydoniaPacoWriter.Create(CydoniaPacoContainer.Streams(container), VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new CodedPacket(0, new byte[] { 1 })));
  }
}
