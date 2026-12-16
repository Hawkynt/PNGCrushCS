using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Sbv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Sbv;

[TestFixture]
public sealed class SbvContainerTests {

  private static byte[] _Fixture() => [
    0x53, 0x42, 0x56, 0x30, 0x40, 1, 0, 0, 0xA0, 0, 0, 0, 3, 0, 0, 0,
    0, 0, 0, 0, 40, 0, 0, 0,
    37, 0, 0, 0, 43, 0, 0, 0,
    105, 0, 0, 0, 45, 0, 0, 0,
    1, 2, 3, 4, 5, 6, 7,
  ];

  [Test]
  [Category("Unit")]
  public void IndexedFramesExposeIndependentPacketsAndMillisecondTiming() {
    var file = _Fixture();
    var container = SbvContainer.FromBytes(file);
    var stream = SbvContainer.Streams(container).Single();
    var packets = SbvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(stream.CodecId, Is.EqualTo("sbv"));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("SBV0")));
      Assert.That(stream.Width, Is.EqualTo(320));
      Assert.That(stream.Height, Is.EqualTo(160));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(3));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 1000)));
      Assert.That(stream.FrameRate.IsKnown, Is.False);
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 37, 105 }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 37, 105 }));
      Assert.That(packets.All(p => p.IsKeyFrame), Is.True);
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [1, 2, 3], [4, 5], [6, 7] }));
      Assert.That(SbvContainer.ReadPackets(container, 1), Is.Empty);
      Assert.That(SbvContainer.ReadPackets(container).Count(), Is.EqualTo(3));
    });
  }

  [Test]
  [Category("Unit")]
  public void RegistryRecognizesSignatureAndIndexSupportsRandomAccess() {
    var file = _Fixture();
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Sbv));
    Assert.That(VideoFormatRegistry.ReadStreams(file).Single().CodecId, Is.EqualTo("sbv"));
    var container = SbvContainer.FromBytes(file);
    Assert.That(SbvContainer.ReadPacketAt(container, 2).Data.ToArray(), Is.EqualTo(new byte[] { 6, 7 }));
    Assert.That(SbvContainer.ReadPacketAt(container, 0).PresentationTimestamp, Is.Zero);
    Assert.Throws<ArgumentOutOfRangeException>(() => SbvContainer.ReadPacketAt(container, 3));
    file[0] ^= 1;
    Assert.That(VideoFormatRegistry.Detect(file), Is.Not.EqualTo(VideoFormat.Sbv));
  }

  [Test]
  [Category("Unit")]
  public void DecreasingTimestampAndUnsupportedMetadataAreRefused() {
    var file = _Fixture();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(32), 36);
    var container = SbvContainer.FromBytes(file);
    Assert.Throws<InvalidDataException>(() => SbvContainer.ReadPackets(container).ToArray());
    Assert.Throws<NotSupportedException>(() => SbvWriter.Create(SbvContainer.Streams(container), new VideoMetadata { Title = "unrepresentable" }));
  }

  [Test]
  [Category("Unit")]
  public void PacketCopyReproducesCanonicalIndexAndPayload() {
    var file = _Fixture();
    var container = SbvContainer.FromBytes(file);
    var output = VideoIO.Mux<SbvWriter>(SbvContainer.Streams(container), SbvContainer.ReadPackets(container));
    Assert.That(output, Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void SignatureAndTruncatedIndexAreHandled() {
    var file = _Fixture();
    Assert.That(SbvContainer.MatchesSignature(file), Is.True);
    file[0] ^= 1;
    Assert.That(SbvContainer.MatchesSignature(file), Is.Not.True);
    file[0] ^= 1;
    Assert.Throws<InvalidDataException>(() => SbvContainer.FromBytes(file[..39]));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => SbvContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedIndexedFrameDoesNotDiscardEarlierPackets() {
    var container = SbvContainer.FromBytes(_Fixture()[..44]);
    using var packets = SbvContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [TestCase(39)]
  [TestCase(40)]
  [TestCase(42)]
  [Category("Unit")]
  public void InvalidOffsetsAreRejected(int offset) {
    var file = _Fixture();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(28), (uint)offset);
    if (offset == 42) {
      // Decreasing third offset, not a shortened second packet.
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(36), 41);
    }
    Assert.Throws<InvalidDataException>(() => SbvContainer.ReadPackets(SbvContainer.FromBytes(file)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedStreamsAndPacketsAreRefused() {
    var stream = SbvContainer.Streams(SbvContainer.FromBytes(_Fixture())).Single();
    Assert.Throws<NotSupportedException>(() => SbvWriter.Create([stream, new() { Index = 1, Kind = MediaStreamKind.Audio }], VideoMetadata.Empty));
    Assert.Throws<NotSupportedException>(() => SbvWriter.Create([new() { Index = 0, Kind = MediaStreamKind.Video, Width = 320, Height = 160, Codec = CodecTag.FromCharacters("VP90"), TimeBase = new Rational(1, 1000) }], VideoMetadata.Empty));
    var writer = SbvWriter.Create([stream], VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new CodedPacket(0, new byte[] { 1 }, -1, -1, IsKeyFrame: true)));
  }
}
