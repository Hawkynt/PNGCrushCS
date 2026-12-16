using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Fst.Tests;

[TestFixture]
[Category("Unit")]
public sealed class FstContainerTests {

  [Test]
  public void GivenTwoFrames_WhenDemuxed_ThenPacketsAndClocksMatchTheIndex() {
    var file = _Fixture();
    var container = FstContainer.FromBytes(file);
    var streams = FstContainer.Streams(container);
    var packets = FstContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].Codec.ToString(), Is.EqualTo("FSTV"));
      Assert.That(streams[0].Width, Is.EqualTo(4));
      Assert.That(streams[0].Height, Is.EqualTo(8));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 15)));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(streams[1].CodecId, Is.EqualTo("pcm_s16le"));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
      Assert.That(streams[1].BitsPerSample, Is.EqualTo(16));
      Assert.That(streams[1].TimeBase, Is.EqualTo(new Rational(1, 22050)));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 1 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 1, 2 }));
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { 1, 2, 1, 1 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 2, 0, 0 }));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
      Assert.That(packets[2].IsKeyFrame, Is.False);
      Assert.That(packets[3].Data.ToArray(), Is.EqualTo(new byte[] { 5, 6 }));
    });
  }

  [Test]
  public void GivenIndexedPackets_WhenRemuxed_ThenOriginalHeaderAndBytesSurvive() {
    var file = _Fixture();
    var container = FstContainer.FromBytes(file);
    var result = VideoIO.Mux<FstWriter>(FstContainer.Streams(container), FstContainer.ReadPackets(container), FstContainer.Metadata(container));
    Assert.That(result, Is.EqualTo(file));
  }

  [Test]
  public void GivenTruncatedSecondFrame_WhenWalking_ThenFirstFrameSurvivesBeforeError() {
    var container = FstContainer.FromBytes(_Fixture()[..^1]);
    using var packets = FstContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  public void GivenOversizedIndex_WhenOpening_ThenAControlledErrorIsReported() {
    var file = _Fixture();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => FstContainer.FromBytes(file));
  }

  [Test]
  public void GivenOversizedPayload_WhenWalking_ThenAControlledErrorIsReported() {
    var file = _Fixture();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(32), uint.MaxValue);
    var container = FstContainer.FromBytes(file);
    Assert.Throws<InvalidDataException>(() => FstContainer.ReadPackets(container).ToArray());
  }

  [Test]
  public void GivenSignature_WhenProbed_ThenOnlyTheUnmodifiedSignatureMatches() {
    var file = _Fixture();
    Assert.That(FstContainer.MatchesSignature(file), Is.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Fst));
    file[0] ^= 1;
    Assert.That(FstContainer.MatchesSignature(file), Is.Not.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.Not.EqualTo(VideoFormat.Fst));
    Assert.Throws<NotSupportedException>(() => FstContainer.FromBytes(file));
  }

  private static byte[] _Fixture() {
    // Independent wire fixture: 32-byte header, two 6-byte descriptors, then video/audio pairs.
    var file = new byte[56];
    "2TSF"u8.CopyTo(file);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), 8);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), 123);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), 15);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(24), 22050);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(28), 0x12340010);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(32), 3);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(36), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(38), 3);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(42), 2);
    new byte[] { 2, 0, 0, 1, 2, 3, 4, 2, 0, 0, 5, 6 }.CopyTo(file, 44);
    return file;
  }
}
