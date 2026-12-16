using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Video;

namespace FileFormat.AlienVirusAni.Tests;

[TestFixture]
public sealed class AlienVirusAniContainerTests {

  [TestCase(-1)]
  [TestCase(0)]
  [TestCase(1)]
  [Category("Unit")]
  public void UniqueSubchunkBoundaryIsNormalized(int discrepancy) {
    var data = _File(discrepancy);
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.AlienVirusAni));
    var packet = VideoFormatRegistry.ReadPackets(data).Single();
    Assert.That(packet.Data.ToArray(), Is.EqualTo(new byte[] { 6, 0, 0, 0, 13, 0, 10, 0, 0, 0, 16, 0, 1, 2, 3, 4 }));
    Assert.That(packet.Duration, Is.EqualTo(7));
    Assert.That(VideoFormatRegistry.DecodeFrames(data).Single().Image.PixelData.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
  }

  [Test]
  [Category("Unit")]
  public void UnrecoverableLengthIsRejectedLazily() {
    var container = AlienVirusAniContainer.FromBytes(_File(3));
    Assert.Throws<InvalidDataException>(() => AlienVirusAniContainer.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void TruncatedFrameIsRejectedLazily() {
    var data = _File(0);
    Array.Resize(ref data, data.Length - 1);
    var container = AlienVirusAniContainer.FromBytes(data);
    Assert.Throws<InvalidDataException>(() => AlienVirusAniContainer.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void ChangedMagicIsRejected() {
    var data = _File(0);
    data[4] ^= 1;
    Assert.That(AlienVirusAniContainer.MatchesSignature(data), Is.False);
  }

  private static byte[] _File(int discrepancy) {
    var data = new byte[160];
    BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)data.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), 0x3333);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(16), 7);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(128), 32);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(132), 0xF1FA);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(134), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(144), (uint)(6 + discrepancy));
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(148), 13);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(150), 10);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(154), 16);
    new byte[] { 1, 2, 3, 4 }.CopyTo(data, 156);
    return data;
  }
}
