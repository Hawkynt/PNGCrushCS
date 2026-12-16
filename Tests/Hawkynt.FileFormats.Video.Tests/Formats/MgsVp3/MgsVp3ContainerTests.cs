using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.MgsVp3;

namespace Hawkynt.FileFormats.Video.Tests.Formats.MgsVp3;

[TestFixture]
public sealed class MgsVp3ContainerTests {

  [Test]
  [Category("Unit")]
  public void PaddedFramesExposeTimingDimensionsAndCodecThroughRegistry() {
    var data = _File();
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.MgsVp3));
    var stream = VideoFormatRegistry.ReadStreams(data).Single();
    var packets = VideoFormatRegistry.ReadPackets(data).ToArray();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("VP31")));
      Assert.That(stream.Width, Is.EqualTo(320));
      Assert.That(stream.Height, Is.EqualTo(240));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(25, 2)));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(2, 25)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(VideoFormatRegistry.ReadMetadata(data).Duration, Is.EqualTo(TimeSpan.FromTicks(1_600_000)));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { new byte[] { 0x01, 2, 3 }, new byte[] { 0x80, 4 } }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { 1, 1 }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false }));
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.MgsVp3)!.Mux, Is.Null);
      Assert.That(MgsVp3Container.ReadPackets(MgsVp3Container.FromBytes(data), 1), Is.Empty);
    });
  }

  [Test]
  [Category("Unit")]
  public void ZeroedSignatureIsNotClaimed() {
    var data = _File();
    Array.Clear(data, 0, 16);
    Assert.That(MgsVp3Container.MatchesSignature(data), Is.Not.True);
    Assert.That(VideoFormatRegistry.Detect(data), Is.Not.EqualTo(VideoFormat.MgsVp3));
  }

  [TestCase(113)]
  [TestCase(129)]
  [TestCase(112)]
  [Category("Unit")]
  public void TruncatedSecondChunkReportsDamageAfterFirstFrame(int length) {
    var container = MgsVp3Container.FromBytes(_File()[..length]);
    using var packets = MgsVp3Container.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [TestCase(4, 0u)]
  [TestCase(4, 0xfffffff0u)]
  [TestCase(4, 31u)]
  [TestCase(12, 0xffffffffu)]
  [TestCase(0, 0u)]
  [Category("Unit")]
  public void MalformedChunkIsRejectedWithoutAllocatingItsDeclaredSize(int offset, uint value) {
    var data = _File();
    _Write(data, 112 + offset, value);
    using var packets = MgsVp3Container.ReadPackets(MgsVp3Container.FromBytes(data)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [TestCase(32, 0u)]
  [TestCase(32, 0x7f800000u)]
  [TestCase(36, 0u)]
  [TestCase(40, 0xffffffffu)]
  [Category("Unit")]
  public void InvalidHeaderIsRejected(int offset, uint value) {
    var data = _File();
    _Write(data, offset, value);
    Assert.Throws<InvalidDataException>(() => MgsVp3Container.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void UnknownCodecRemainsOpaque() {
    var data = _File();
    "DCBA"u8.CopyTo(data.AsSpan(56));
    var container = MgsVp3Container.FromBytes(data);
    Assert.That(MgsVp3Container.Streams(container).Single().Codec, Is.EqualTo(CodecTag.FromCharacters("ABCD")));
    Assert.That(MgsVp3Container.ReadPackets(container).First().IsKeyFrame, Is.False);
  }

  [Test]
  [Category("Unit")]
  public void EmptyFramePayloadRemainsAnOpaqueNonKeyPacket() {
    var data = _File();
    _Write(data, 124, 0);
    var packets = MgsVp3Container.ReadPackets(MgsVp3Container.FromBytes(data)).ToArray();
    Assert.That(packets, Has.Length.EqualTo(2));
    Assert.That(packets[1].Data.IsEmpty, Is.True);
    Assert.That(packets[1].IsKeyFrame, Is.False);
    Assert.That(packets[1].PresentationTimestamp, Is.EqualTo(1));
  }

  private static byte[] _File() {
    var data = new byte[144];
    _Write(data, 0, 14);
    _Write(data, 4, 80);
    _Write(data, 12, 52);
    _Write(data, 28, 2);
    _Write(data, 32, 0x41480000); // 12.5 fps
    _Write(data, 36, 320);
    _Write(data, 40, 240);
    "13PV"u8.CopyTo(data.AsSpan(56));
    _Write(data, 80, 14);
    _Write(data, 84, 32);
    _Write(data, 92, 3);
    new byte[] { 1, 2, 3 }.CopyTo(data, 96);
    _Write(data, 112, 14);
    _Write(data, 116, 32);
    _Write(data, 124, 2);
    new byte[] { 0x80, 4 }.CopyTo(data, 128);
    return data;
  }

  private static void _Write(byte[] data, int offset, uint value)
    => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
}
