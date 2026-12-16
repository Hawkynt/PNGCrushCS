using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.KnowledgeAdventure;

namespace Hawkynt.FileFormats.Video.Tests.Formats.KnowledgeAdventure;

[TestFixture]
public sealed class Lzh2FrameLocationTests {

  [Test]
  [Category("Unit")]
  public void SequentialFrameFollowsExtraHeader() {
    var file = _Header(0, 3, 19, 56);
    file.AsSpan(37).Fill(0xA7);
    var frame = Lzh2FrameLocation.FirstFrame(file);
    Assert.That(frame, Is.EqualTo(new Range(37, 56)));
  }

  [Test]
  [Category("Unit")]
  public void IndexedFrameUsesAbsoluteOffsetRatherThanIndexEnd() {
    var file = _Header(0x80, 2, 0, 90);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(36), 70);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(40), 20);
    var frame = Lzh2FrameLocation.FirstFrame(file);
    Assert.That(frame, Is.EqualTo(new Range(70, 90)));
  }

  [TestCase(0u, 20)]
  [TestCase(41u, 20)]
  [TestCase(70u, 21)]
  [TestCase(uint.MaxValue, 20)]
  [TestCase(70u, 16)]
  [Category("Unit")]
  public void InvalidIndexEntryIsRejected(uint offset, int size) {
    var file = _Header(0x80, 2, 0, 90);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(36), offset);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(40), (ushort)size);
    Assert.Throws<InvalidDataException>(() => Lzh2FrameLocation.FirstFrame(file));
  }

  [TestCase(33)]
  [TestCase(35)]
  [TestCase(41)]
  [Category("Unit")]
  public void TruncatedIndexedHeaderIsRejected(int length) {
    var file = _Header(0x80, 2, 0, 42);
    Assert.Throws<InvalidDataException>(() => Lzh2FrameLocation.FirstFrame(file.AsSpan(0, length)));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedSequentialPayloadIsRejected() {
    var file = _Header(0, 0, 20, 53);
    Assert.Throws<InvalidDataException>(() => Lzh2FrameLocation.FirstFrame(file));
  }

  [Test]
  [Category("Unit")]
  public void ZeroSizeWithoutIndexIsNotGuessed() {
    var file = _Header(0, 0, 0, 34);
    Assert.Throws<NotSupportedException>(() => Lzh2FrameLocation.FirstFrame(file));
  }

  [Test]
  [Category("Unit")]
  public void OtherMovieSignatureIsRejected() {
    var file = _Header(0, 0, 20, 54);
    "KAMv"u8.CopyTo(file);
    Assert.Throws<InvalidDataException>(() => Lzh2FrameLocation.FirstFrame(file));
  }

  private static byte[] _Header(ushort flags, ushort extraSize, ushort firstSize, int length) {
    var data = new byte[length];
    "LzH2"u8.CopyTo(data);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), flags);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28), extraSize);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(30), firstSize);
    return data;
  }
}
