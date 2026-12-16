using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Hvqm;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Hvqm;

[TestFixture]
public sealed class HvqmContainerTests {

  [TestCase("HVQM4 1.3")]
  [TestCase("HVQM4 1.5")]
  [Category("Unit")]
  public void GopPreservesDecodeOrderDisplayOrderAndAudio(string version) {
    var file = _H4(version);
    var container = HvqmContainer.FromBytes(file);
    var streams = HvqmContainer.Streams(container);
    var packets = HvqmContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Hvqm));
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Hvqm)!.Mux, Is.Null);
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].CodecId, Is.EqualTo(version));
      Assert.That(streams[0].Width, Is.EqualTo(320));
      Assert.That(streams[0].Height, Is.EqualTo(240));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(40000, 1000000)));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(3));
      Assert.That(streams[1].SampleRate, Is.EqualTo(32000));
      Assert.That(streams[1].Channels, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 0 }));
      Assert.That(packets.Where(p => p.StreamIndex == 0).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 2, 1 }));
      Assert.That(packets.Where(p => p.StreamIndex == 0).Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 1, 2 }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, true, false, false }));
      Assert.That(packets[1].Duration, Is.EqualTo(8));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 2, 0x55 }));
      Assert.That(packets[2].ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 0, 0x20 }));
    });
    Assert.That(HvqmContainer.ReadPackets(container).Count(), Is.EqualTo(4));
  }

  [Test]
  [Category("Unit")]
  public void FlatHvqm2PreservesEmptyHoldAndAdpcmSampleClock() {
    var file = new byte[60 + 12 + 16 + 8 + 16];
    "HVQM2 1.0"u8.CopyTo(file);
    _U32(file, 16, (uint)file.Length);
    _U16(file, 20, 320);
    _U16(file, 22, 240);
    file[24] = 2;
    file[25] = 1;
    _U32(file, 28, 2);
    _U32(file, 32, 50000);
    file[44] = 1;
    file[45] = 1;
    file[46] = 4;
    _U32(file, 48, 2);
    _U32(file, 52, 22050);
    _Record(file, 60, 1, 0, [1, 2, 3, 4]);
    _Record(file, 72, 0, 0, [0, 0, 0, 4, 1, 2, 3, 4]);
    _Record(file, 88, 1, 2, []);
    _Record(file, 96, 0, 1, [0, 0, 0, 6, 1, 2, 3, 4]);
    var container = HvqmContainer.FromBytes(file);
    var packets = HvqmContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[2].Data.IsEmpty, Is.True);
      Assert.That(packets[2].PresentationTimestamp, Is.EqualTo(1));
      Assert.That(packets[2].ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 0, 2 }));
      Assert.That(packets[3].PresentationTimestamp, Is.EqualTo(4));
      Assert.That(packets[3].Duration, Is.EqualTo(6));
      Assert.That(packets[3].IsKeyFrame, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void RecordCannotCrossGopBoundary() {
    var file = _H4("HVQM4 1.5");
    _U32(file, 92, uint.MaxValue);
    var container = HvqmContainer.FromBytes(file);
    Assert.Throws<InvalidDataException>(() => HvqmContainer.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void UnknownVersionIsRefusedByName() {
    var file = new byte[68];
    "HVQM3 1.0"u8.CopyTo(file);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Hvqm));
    Assert.That(Assert.Throws<NotSupportedException>(() => HvqmContainer.FromBytes(file))!.Message, Does.Contain("HVQM3"));
  }

  [Test]
  [Category("Unit")]
  public void DeclaredBodyCannotExtendBeyondFile() {
    var file = _H4("HVQM4 1.5");
    _U32(file, 20, uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => HvqmContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void GopCannotExtendBeyondDeclaredBodyEvenWithTrailingBytes() {
    var file = _H4("HVQM4 1.3");
    _U32(file, 20, (uint)(file.Length - 69));
    var container = HvqmContainer.FromBytes(file);
    Assert.Throws<InvalidDataException>(() => HvqmContainer.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void ExtraFilePaddingIsNotInterpretedAsAnotherRecord() {
    var file = _H4("HVQM4 1.5");
    Array.Resize(ref file, file.Length + 32);
    Assert.That(HvqmContainer.ReadPackets(HvqmContainer.FromBytes(file)).Count(), Is.EqualTo(4));
  }

  [TestCase("HVQM4 1.3")]
  [TestCase("HVQM4 1.5")]
  [Category("Unit")]
  public void StereoImaTracksHaveIndependentPacketsAndSharedClock(string version) {
    var file = _TwoTrackH4(version);
    var container = HvqmContainer.FromBytes(file);
    var streams = HvqmContainer.Streams(container);
    var packets = HvqmContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Select(s => s.Index), Is.EqualTo(new[] { 0, 1, 2 }));
      Assert.That(streams.Skip(1).Select(s => s.Channels), Is.EqualTo(new[] { 2, 2 }));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 2, 1, 2 }));
      Assert.That(packets.Skip(1).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 2, 2 }));
      Assert.That(packets.Skip(1).Select(p => p.Duration), Is.EqualTo(new long?[] { 2, 2, 3, 3 }));
      Assert.That(packets.Skip(1).Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, true, false, false }));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 2, 0, 1, 0, 0, 2, 0, 0x12, 0 }));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 2, 0, 3, 0, 0, 4, 0, 0x34, 0 }));
      Assert.That(packets[3].Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 3, 0x11, 0x22, 0x33 }));
      Assert.That(packets[4].Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 3, 0x44, 0x55, 0x66 }));
      Assert.That(packets[4].ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 0, 2 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void InconsistentTrackSampleCountIsRejected() {
    var file = _TwoTrackH4("HVQM4 1.5");
    _U32(file, 109, 3);
    var container = HvqmContainer.FromBytes(file);
    Assert.Throws<InvalidDataException>(() => HvqmContainer.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void UnknownMultitrackProfileIsRefusedByName() {
    var file = _TwoTrackH4("HVQM4 1.5");
    file[62] = 4;
    Assert.That(Assert.Throws<NotSupportedException>(() => HvqmContainer.FromBytes(file))!.Message, Does.Contain("multiple audio tracks"));
  }

  [TestCase(4, "HVQM4 Nintendo AFC")]
  [TestCase(5, "HVQM4 Nintendo AFC 4X")]
  [Category("Unit")]
  public void NintendoAfcProfileIsNamedWithoutInventedChannels(int profile, string name) {
    var file = _H4("HVQM4 1.5");
    file[60] = (byte)profile;
    _U16(file, 103, 0xff00);
    var container = HvqmContainer.FromBytes(file);
    var stream = HvqmContainer.Streams(container)[1];
    var audio = HvqmContainer.ReadPackets(container).Single(p => p.StreamIndex == 1);
    Assert.Multiple(() => {
      Assert.That(stream.Channels, Is.EqualTo(2));
      Assert.That(stream.CodecId, Is.EqualTo(name));
      Assert.That(audio.Duration, Is.Null);
      Assert.That(audio.Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 8, 0x12, 0x34 }));
    });
  }

  private static byte[] _TwoTrackH4(string version) {
    var file = new byte[68 + 20 + 13 + 28 + 18];
    _H4(version).AsSpan(0, 88).CopyTo(file);
    _U32(file, 20, (uint)(file.Length - 68));
    _U32(file, 28, 1);
    _U32(file, 32, 2);
    file[63] = 1;
    _U32(file, 72, (uint)(file.Length - 88));
    _U32(file, 76, 1);
    _U32(file, 80, 2);
    _Record(file, 88, 1, 0x10, [0, 0, 0, 0, 0x44]);
    _Record(file, 101, 0, 3, [0, 0, 0, 2, 0, 1, 0, 0, 2, 0, 0x12, 0, 0, 3, 0, 0, 4, 0, 0x34, 0]);
    _Record(file, 129, 0, 2, [0, 0, 0, 3, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66]);
    return file;
  }

  private static byte[] _H4(string version) {
    var file = new byte[68 + 20 + 13 + 14 + 13 + 13];
    System.Text.Encoding.ASCII.GetBytes(version).CopyTo(file, 0);
    _U32(file, 16, 68);
    _U32(file, 20, (uint)(file.Length - 68));
    _U32(file, 24, 1);
    _U32(file, 28, 3);
    _U32(file, 32, 1);
    _U32(file, 36, 40000);
    _U16(file, 52, 320);
    _U16(file, 54, 240);
    file[56] = file[57] = 2;
    file[60] = 2;
    file[61] = 16;
    _U32(file, 64, 32000);
    _U32(file, 72, (uint)(file.Length - 88));
    _U32(file, 76, 3);
    _U32(file, 80, 1);
    _U32(file, 84, 0x01000000);
    _Record(file, 88, 1, 0x10, [0, 0, 0, 0, 0x44]);
    _Record(file, 101, 0, 1, [0, 0, 0, 8, 0x12, 0x34]);
    _Record(file, 115, 1, 0x20, [0, 0, 0, 2, 0x55]);
    _Record(file, 128, 1, 0x30, [0, 0, 0, 1, 0x66]);
    return file;
  }

  private static void _Record(byte[] file, int at, ushort kind, ushort format, byte[] body) {
    _U16(file, at, kind);
    _U16(file, at + 2, format);
    _U32(file, at + 4, (uint)body.Length);
    body.CopyTo(file, at + 8);
  }

  private static void _U16(byte[] file, int at, ushort value) => BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(at), value);
  private static void _U32(byte[] file, int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(at), value);
}
