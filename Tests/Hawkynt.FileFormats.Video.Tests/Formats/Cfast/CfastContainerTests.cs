using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Cfast;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Cfast;

[TestFixture]
public sealed class CfastContainerTests {

  // One plane, two literal bytes, one additional RGB entry and one 44-byte cycling record.
  private static readonly byte[] _FIRST = [0, 0, 0, 4, 0, 0, 0xAA, 0x55, 1, 0x12, 0x34, 0x56, 1, .. Enumerable.Range(0, 44).Select(i => (byte)i)];
  private static readonly byte[] _SECOND = [0, 0, 0, 4, 0, 0, 0x55, 0xAA, 0, 0];
  private static readonly byte[] _CONFIG = [1, 1, 2, 3, 4, 5, 6, 2, 0xAB, 0xCD];

  private static byte[] _File(string signature = "GUCF", int planes = 1, uint frameCount = 2) {
    var prefix = System.Text.Encoding.ASCII.GetBytes(signature);
    byte[] message = signature == "GUCF" ? [] : [0, 3, 65, 66, 67];
    var header = new byte[16];
    BinaryPrimitives.WriteUInt32BigEndian(header, 16);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 1);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), 320);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12), 200);
    var config = (byte[])_CONFIG.Clone();
    config[0] = (byte)planes;
    var count = new byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(count, frameCount);
    return [.. prefix, .. message, .. header, .. config, .. count, .. _FIRST, .. _SECOND];
  }

  [TestCase("GUCF")]
  [TestCase("STDY")]
  [TestCase("LOCK")]
  [Category("Unit")]
  public void GivenDocumentedVariant_WhenDemuxed_ThenPreservesConfigurationAndFrames(string signature) {
    var file = _File(signature);
    var container = CfastContainer.FromBytes(file);
    var stream = CfastContainer.Streams(container).Single();
    var packets = CfastContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Cfast));
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Cfast)!.SupportsWrite, Is.False);
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("GUCF")));
      Assert.That(stream.Handler, Is.EqualTo(CodecTag.FromCharacters(signature)));
      Assert.That(stream.CodecId, Is.EqualTo("cfast"));
      Assert.That(stream.Width, Is.EqualTo(16));
      Assert.That(stream.Height, Is.EqualTo(1));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(1));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 15)));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(15, 1)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(_CONFIG));
      Assert.That(stream.ContainerPrivateData.ToArray(), Is.EqualTo(file[..(signature == "GUCF" ? 20 : 25)]));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { _FIRST, _SECOND }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.All(p => p.Duration == 1 && p.IsKeyFrame && p.StreamIndex == 0), Is.True);
      Assert.That(CfastContainer.ReadPackets(container, 1), Is.Empty);
      Assert.That(VideoFormatRegistry.ReadPackets(file).Select(p => p.Data.ToArray()), Is.EqualTo(new[] { _FIRST, _SECOND }));
    });
    Array.Clear(file, 0, 16);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Unknown));
  }

  [Test]
  [Category("Unit")]
  public void GivenFivePlanes_WhenDemuxed_ThenAllPlaneRecordsStayInThePacket() {
    var file = _File(planes: 5, frameCount: 1);
    byte[] packet = [.. Enumerable.Range(0, 5).SelectMany(_ => new byte[] { 0, 0, 0, 4, 0, 0, 0x12, 0x34 }), 0, 0];
    byte[] withTrailer = [.. file[..34], .. packet, 99, 88, 77];
    var container = CfastContainer.FromBytes(withTrailer);
    Assert.That(CfastContainer.Streams(container).Single().BitsPerPixel, Is.EqualTo(5));
    Assert.That(CfastContainer.ReadPackets(container).Single().Data.ToArray(), Is.EqualTo(packet));
  }

  [TestCase(1)]
  [TestCase(2)]
  [TestCase(5)]
  [TestCase(8)]
  [TestCase(10)]
  [Category("Unit")]
  public void GivenTruncatedSecondFrame_WhenWalking_ThenFirstFrameSurvives(int cut) {
    var file = _File();
    var container = CfastContainer.FromBytes(file[..^cut]);
    using var packets = CfastContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(_FIRST));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [TestCase(0)]
  [TestCase(6)]
  [Category("Unit")]
  public void InvalidPlaneCountIsRejected(int planes)
    => Assert.Throws<InvalidDataException>(() => CfastContainer.FromBytes(_File(planes: planes)));

  [Test]
  [Category("Unit")]
  public void OversizedPlaneAndTruncatedHeaderAreRejectedWithoutAllocation() {
    var file = _File();
    Assert.Throws<InvalidDataException>(() => CfastContainer.FromBytes(file[..33]));
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(34), uint.MaxValue);
    var container = CfastContainer.FromBytes(file);
    Assert.Throws<InvalidDataException>(() => CfastContainer.ReadPackets(container).ToArray());
  }
}
