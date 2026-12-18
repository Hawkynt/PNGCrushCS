using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Imd.Tests;

[TestFixture]
public sealed class ImdContainerTests {
  [Test]
  [Category("Unit")]
  public void SilentAnimationPreservesOpaqueFramesAndTiming() {
    var file = _File(2, 0, [1, 0, 2, 7, 8, 1, 0, 0x81, 9, 10]);
    var container = ImdContainer.FromBytes(file);
    var stream = ImdContainer.Streams(container).Single();
    Assert.That(stream.Width, Is.EqualTo(2));
    Assert.That(stream.Height, Is.EqualTo(1));
    Assert.That(stream.FrameRate, Is.EqualTo(new Rational(12, 1)));
    Assert.That(stream.CodecPrivateData.Span[18], Is.EqualTo(63));
    var packets = ImdContainer.ReadPackets(container).ToArray();
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
    Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 2, 7, 8 }));
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 0x81, 9, 10 }));
    Assert.That(packets[0].IsKeyFrame, Is.True);
    Assert.That(packets[1].IsKeyFrame, Is.False);
    Assert.That(VideoFormatRegistry.ByExtension(".imd"), Does.Contain(VideoFormat.Imd));
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Imd)!.Mux, Is.Not.Null);
  }

  [Test]
  [Category("Unit")]
  public void AudioSlicesAreSeparateAndMissingSliceIsSilence() {
    var file = _File(2, 0x40, [1, 0xFF, 1, 2, 3, 4, 1, 0, 2, 7, 8, 0, 0]);
    _Word(file, 786, 12000);
    _Word(file, 788, 2);
    _Word(file, 790, 2);
    var container = ImdContainer.FromBytes(file);
    var streams = ImdContainer.Streams(container);
    Assert.That(streams.Count, Is.EqualTo(2));
    Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(12000, 2)));
    var audio = ImdContainer.ReadPackets(container).Where(p => p.StreamIndex == 1).ToArray();
    Assert.That(audio[0].Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
    Assert.That(audio[1].Data.ToArray(), Is.EqualTo(new byte[] { 128, 128 }));
    Assert.That(audio[1].PresentationTimestamp, Is.EqualTo(4));
  }

  [Test]
  [Category("Unit")]
  public void VersionFourTablesRetainFramePositionsAndRectangles() {
    var file = _File(4, 0x80, [1, 0, 2, 7, 8, 1, 0, 1, 0x80, 9], extra: 24);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(788), 826);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(792), 834);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(826), 816);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(830), 821);
    _Word(file, 842, 1);
    _Word(file, 846, 1);
    var container = ImdContainer.FromBytes(file);
    Assert.That(container.FrameOffsets, Is.EqualTo(new[] { 816, 821 }));
    var packet = ImdContainer.ReadPackets(container).Last();
    Assert.That(BinaryPrimitives.ReadInt16LittleEndian(packet.ContainerPrivateData.Span), Is.EqualTo(1));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedPayloadIsRejectedDuringEnumeration() {
    var container = ImdContainer.FromBytes(_File(2, 0, [9, 0, 2]));
    Assert.Throws<InvalidDataException>(() => ImdContainer.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void DamagedIndexIsRejected() {
    var file = _File(4, 0, [0, 0]);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(788), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => ImdContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void IndexedJumpFollowsTargetWithoutDuplicatingAudio() {
    // First record jumps to the second index, whose audio belongs to the redirected picture.
    var file = _File(4, 0x40, [0xFD, 0xFF, 1, 0, 0, 0xFF, 9, 8, 1, 0, 2, 5, 6, 0, 0], extra: 8);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(788), 831);
    _Word(file, 792, 12000);
    _Word(file, 794, 2);
    _Word(file, 796, 1);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(831), 816);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(835), 820);
    var packets = ImdContainer.ReadPackets(ImdContainer.FromBytes(file)).ToArray();
    Assert.That(packets.Where(p => p.StreamIndex == 0).Select(p => p.Data.ToArray()),
      Is.EqualTo(new byte[][] { [2, 5, 6], [] }));
    Assert.That(packets.Where(p => p.StreamIndex == 1).Select(p => p.Data.ToArray()),
      Is.EqualTo(new byte[][] { [128, 128], [128, 128] }));
  }

  [TestCase(0)]
  [TestCase(2)]
  [TestCase(65535)]
  [Category("Unit")]
  public void CyclicOrOutOfRangeJumpFails(int target) {
    var file = _File(4, 0, [0xFD, 0xFF, 0, 0, 0, 0], extra: 8);
    _Word(file, 818, (ushort)target);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(788), 822);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(822), 816);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(826), 820);
    Assert.Throws<InvalidDataException>(() => ImdContainer.ReadPackets(ImdContainer.FromBytes(file)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void UnindexedJumpRepeatsAndConsumesOperand() {
    var file = _File(2, 0, [0xFD, 0xFF, 1, 0, 1, 0, 2, 7, 8]);
    var packets = ImdContainer.ReadPackets(ImdContainer.FromBytes(file)).ToArray();
    Assert.That(packets[0].Data.IsEmpty, Is.True);
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 2, 7, 8 }));
  }

  [Test]
  [Category("Unit")]
  public void ExtendedLengthAndPaletteCommandsRetainTheCompletePalette() {
    var payload = new byte[4 + 768 + 6 + 3 + 2];
    _Word(payload, 0, 0xFFF4);
    payload[4 + 3] = 63;
    _Word(payload, 772, 0xFFFC);
    BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(774), 1);
    payload[778] = 2;
    payload[779] = 1;
    payload[780] = 0;
    var file = _File(2, 0, payload);
    var packets = ImdContainer.ReadPackets(ImdContainer.FromBytes(file)).ToArray();
    Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 2, 1, 0 }));
    Assert.That(packets[0].ContainerPrivateData.Length, Is.EqualTo(784));
    Assert.That(packets[0].ContainerPrivateData.Span[19], Is.EqualTo(63));
    Assert.That(packets[1].Data.IsEmpty, Is.True);
  }

  [TestCase(0xFFF1)]
  [TestCase(0xFFF2)]
  [TestCase(0xFFF3)]
  [Category("Unit")]
  public void FlowBreakConsumesOnlyItsDeclaredBytes(int command) {
    byte[] prefix = command switch {
      0xFFF1 => [0xF1, 0xFF],
      0xFFF2 => [0xF2, 0xFF, 2, 0, 0xA1, 0xB2],
      _ => [0xF3, 0xFF, 2, 0, 0, 0, 0xA1, 0xB2],
    };
    var file = _File(2, 0, [0xF0, 0xFF, 0xAA, 0xBB, ..prefix, 1, 0, 2, 7, 8]);
    var packets = ImdContainer.ReadPackets(ImdContainer.FromBytes(file)).ToArray();
    Assert.That(packets[0].Data.IsEmpty, Is.True);
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 2, 7, 8 }));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void BufferHintsDoNotControlAllocation(bool extended) {
    var file = _File(2, 0x20, [1, 0, 2, 7, 8, 0, 0]);
    if (extended) {
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(788), uint.MaxValue);
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(792), uint.MaxValue);
    } else {
      _Word(file, 786, ushort.MaxValue);
      _Word(file, 788, ushort.MaxValue);
    }
    Assert.That(ImdContainer.ReadPackets(ImdContainer.FromBytes(file)).Count(), Is.EqualTo(2));
  }

  private static byte[] _File(byte version, byte features, byte[] payload, int extra = 0) {
    var file = new byte[816 + payload.Length + extra];
    file[2] = version;
    file[3] = features;
    _Word(file, 4, 2);
    _Word(file, 10, 2);
    _Word(file, 12, 1);
    _Word(file, 16, 816);
    file[18] = 63;
    payload.CopyTo(file, 816);
    return file;
  }

  private static void _Word(byte[] data, int offset, ushort value)
    => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);
}
