using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Cine;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Cine;

[TestFixture]
public sealed class CineContainerTests {

  [TestCase(0)]
  [TestCase(1)]
  [Category("Unit")]
  public void IndexedFramesKeepAnnotationsAndPrecision(int version) {
    var file = _Fixture(version);
    var cine = CineContainer.FromBytes(file);
    var stream = CineContainer.Streams(cine).Single();
    var packets = CineContainer.ReadPackets(cine).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Cine));
      Assert.That(stream.Width, Is.EqualTo(2));
      Assert.That(stream.Height, Is.EqualTo(2));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(16));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 1000)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.All(p => p.IsKeyFrame), Is.True);
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 1, 2, 255, 255, 0, 128 }));
      Assert.That(packets[0].ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 0x42, 0x99 }));
      Assert.That(cine.ReadFrame(1).Data.ToArray(), Is.EqualTo(packets[1].Data.ToArray()));
      Assert.That(cine.TaggedBlocks.Single().Type, Is.EqualTo(1003));
      Assert.That(cine.ReadExposureFraction(1), Is.EqualTo(0x20000000u));
    });
    var remux = VideoIO.Mux<CineWriter>([stream], packets, CineContainer.Metadata(cine));
    Assert.That(remux, Is.EqualTo(file));
  }

  [TestCase(8, 0)]
  [TestCase(16, 0)]
  [TestCase(8, 3)]
  [TestCase(16, 4)]
  [TestCase(16, 5)]
  [TestCase(16, 6)]
  [Category("Unit")]
  public void NewRawStreamWritesVersionOne(int depth, int cfa) {
    var stream = CineContainer.CreateRawStream(16, 2, depth, 1000, (uint)cfa);
    var pixels = Enumerable.Range(0, 16 * 2 * depth / 8).Select(i => (byte)(255 - i)).ToArray();
    var file = VideoIO.Mux<CineWriter>([stream], [new CodedPacket(0, pixels, 0, 0, IsKeyFrame: true)]);
    var cine = CineContainer.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(cine.Version, Is.EqualTo(1));
      Assert.That(cine.ColorFilterArray, Is.EqualTo(cfa));
      Assert.That(cine.ReadFrame(0).Data.ToArray(), Is.EqualTo(pixels));
      Assert.That(CineContainer.Streams(cine).Single().BitsPerPixel, Is.EqualTo(depth));
    });
  }

  [Test]
  [Category("Unit")]
  public void BadOffsetsAndTruncationAreRefused() {
    var file = _Fixture(1);
    var index = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(32));
    BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(index), ulong.MaxValue);
    Assert.Throws<InvalidDataException>(() => CineContainer.FromBytes(file).ReadFrame(0));
    var truncated = _Fixture(1)[..^1];
    Assert.Throws<InvalidDataException>(() => CineContainer.ReadPackets(CineContainer.FromBytes(truncated)).ToArray());
    var hugeCount = _Fixture(1);
    _U32(hugeCount, 20, uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => CineContainer.FromBytes(hugeCount));
  }

  private static byte[] _Fixture(int version) {
    const int setup = 84;
    const int setupLength = 900;
    const int tag = setup + setupLength;
    const int index = tag + 16;
    var entrySize = version == 0 ? 4 : 8;
    var first = index + 2 * entrySize;
    var second = first + 18;
    var data = new byte[second + 16];
    "CI"u8.CopyTo(data);
    _U16(data, 2, 44);
    _U16(data, 6, (ushort)version);
    _U32(data, 12, 2);
    _U32(data, 20, 2);
    _U32(data, 24, 44);
    _U32(data, 28, setup);
    _U32(data, 32, index);
    _U32(data, 44, 40);
    _U32(data, 48, 2);
    _U32(data, 52, 2);
    _U16(data, 56, 1);
    _U16(data, 58, 16);
    _U32(data, 64, 8);
    _U16(data, setup, 1000);
    _U16(data, setup + 140, 0x5453);
    _U16(data, setup + 142, setupLength);
    _U32(data, setup + 0x300, 1000);
    _U32(data, setup + 0x380, 16);
    _U32(data, tag, 16);
    _U16(data, tag + 4, 1003);
    _U32(data, tag + 8, 0x10000000);
    _U32(data, tag + 12, 0x20000000);
    _U32(data, index, (uint)first);
    _U32(data, index + entrySize, (uint)second);
    _U32(data, first, 10);
    data[first + 4] = 0x42;
    data[first + 5] = 0x99;
    _U32(data, first + 6, 8);
    new byte[] { 0, 0, 1, 2, 255, 255, 0, 128 }.CopyTo(data, first + 10);
    _U32(data, second, 8);
    _U32(data, second + 4, 8);
    new byte[] { 3, 4, 5, 6, 7, 8, 9, 10 }.CopyTo(data, second + 8);
    return data;
  }

  private static void _U16(byte[] data, int offset, ushort value)
    => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);

  private static void _U32(byte[] data, int offset, uint value)
    => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
}
