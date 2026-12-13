using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Iv8;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Iv8;

[TestFixture]
public sealed class Iv8ContainerTests {

  private static byte[] _Record(ushort type, ushort flags, int pts, byte[] payload) {
    var bytes = new byte[16 + payload.Length];
    BinaryPrimitives.WriteUInt16BigEndian(bytes, type);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)(12 + payload.Length));
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4), flags);
    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8), pts);
    payload.CopyTo(bytes, 16);
    return bytes;
  }

  [Test]
  public void KnownSignatureDetectsIv8ButRenamingDoesNot() {
    byte[] header = [1, 1, 3, 0xB8, 0x80, 0x60];
    Assert.That(Iv8Container.MatchesSignature(header), Is.True);
    Assert.That(VideoFormatRegistry.Detect(header), Is.EqualTo(VideoFormat.Iv8));
    Assert.That(Iv8Container.MatchesSignature(new byte[64]), Is.Not.True);
    Assert.That(VideoFormatRegistry.ByExtension(".iv8"), Does.Contain(VideoFormat.Iv8));
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Iv8)!.SupportsWrite, Is.False);
    Assert.That(() => VideoFormatRegistry.Mux(VideoFormat.Iv8, [], []), Throws.TypeOf<NotSupportedException>());
  }

  [Test]
  public void FragmentsAndSkippedRecordsProduceOnePacketWithFirstPts() {
    byte[] first = [0, 0, 1];
    byte[] second = [0xB6, 0x10, 0xAB];
    byte[] predicted = [0, 0, 1, 0xB6, 0x50];
    byte[] bytes = [.. _Record(257, 0x8060, 12345, first),
      .. _Record(258, 0x80E0, 77, [0xAB]),
      .. _Record(257, 0x80E0, 999, second),
      .. _Record(257, 0x80E0, 15945, predicted)];
    var container = Iv8Container.FromBytes(bytes);
    var stream = Iv8Container.Streams(container).Single();
    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("mp4v")));
    Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 90000)));
    var packets = Iv8Container.ReadPackets(container).ToArray();
    Assert.That(packets, Has.Length.EqualTo(2));
    Assert.That(packets[0].Data.ToArray(), Is.EqualTo(first.Concat(second).ToArray()));
    Assert.That(packets[0].PresentationTimestamp, Is.EqualTo(12345));
    Assert.That(packets[0].DecodeTimestamp, Is.Null);
    Assert.That(packets[0].Fragments, Is.EqualTo(new[] { 0, 3 }));
    Assert.That(packets[0].IsKeyFrame, Is.True);
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(predicted));
    Assert.That(packets[1].IsKeyFrame, Is.False);
    Assert.That(Iv8Container.ReadPackets(container, 1), Is.Empty);
    Assert.That(Iv8Container.ReadPackets(container).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 12345, 15945 }));
  }

  [Test]
  public void DamagedBoundaryDiscardsIncompleteFrameAndResynchronizes() {
    byte[] frame = [0, 0, 1, 0xB6, 0x10];
    byte[] bytes = [.. _Record(257, 0x8060, 5, [0, 0, 1]),
      .. new byte[4096], .. _Record(257, 0x80E0, 9000, frame)];
    var packet = Iv8Container.ReadPackets(Iv8Container.FromBytes(bytes)).Single();
    Assert.That(packet.Data.ToArray(), Is.EqualTo(frame));
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(9000));
  }

  [Test]
  public void InvalidSizeAndTruncationAreRefused() {
    Assert.That(() => Iv8Container.FromBytes(new byte[64]), Throws.TypeOf<InvalidDataException>());
    var valid = _Record(257, 0x80E0, 0, [0, 0, 1, 0xB6, 0x10]);
    Assert.That(() => Iv8Container.FromBytes(valid[..^1]), Throws.TypeOf<InvalidDataException>());
    byte[] unfinished = [.. valid, .. _Record(257, 0x8060, 5, [0])];
    var container = Iv8Container.FromBytes(unfinished);
    Assert.That(() => Iv8Container.ReadPackets(container).ToArray(), Throws.TypeOf<InvalidDataException>());
    var invalid = _Record(257, 0x80E0, 0, [1]);
    invalid[3] = 12;
    Assert.That(() => Iv8Container.FromBytes(invalid), Throws.TypeOf<InvalidDataException>());
  }
}
