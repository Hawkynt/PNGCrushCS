using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Jv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Jv;

[TestFixture]
public sealed class JvContainerTests {

  internal static byte[] Fixture() {
    // Two slots: two PCM bytes, a solid picture and a palette, then a palette-only update.
    var file = new byte[104 + 32 + 772 + 768];
    "JV"u8.CopyTo(file);
    " Compression by John M Phillips Copyright (C) 1995 The Bitmap Brothers Ltd."u8.CopyTo(file.AsSpan(4));
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(80), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(82), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(84), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(86), 40);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(88), 772);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(92), 8000);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(104), 772);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(108), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(112), 1);
    file[116] = 1;
    file[118] = 2;
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(120), 768);
    file[132] = 1;
    file[134] = 1;
    file[136] = 123;
    file[137] = 140;
    file[138] = 1;
    file[142] = 63; // palette entry one: red
    file[908 + 4] = 63; // palette-only update: green
    return file;
  }

  [Test]
  [Category("Unit")]
  public void IndexedSlotsExposeAudioVideoPaletteAndTiming() {
    var file = Fixture();
    Assert.That(JvContainer.MatchesSignature(file), Is.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Jv));
    var container = JvContainer.FromBytes(file);
    var streams = JvContainer.Streams(container);
    var packets = JvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams[0].SampleRate, Is.EqualTo(8000));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 8000)));
      Assert.That(streams[1].Width, Is.EqualTo(8));
      Assert.That(streams[1].TimeBase, Is.EqualTo(new Rational(40, 1000)));
      Assert.That(streams[1].DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 1 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 1 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 123, 140 }));
      Assert.That(packets[1].Data.Span[4], Is.EqualTo(2));
      Assert.That(packets[1].Data.Span[5], Is.EqualTo(1));
      Assert.That(packets[1].Data.Span[9], Is.EqualTo(63));
      Assert.That(packets[1].IsKeyFrame, Is.True);
      Assert.That(packets[2].IsKeyFrame, Is.False);
      Assert.That(packets[2].Data.Length, Is.EqualTo(773));
      Assert.That(JvContainer.ReadSlot(container, 1).Single().Data.ToArray(), Is.EqualTo(packets[2].Data.ToArray()));
    });
  }

  [Test]
  [Category("Unit")]
  public void PacketCopyPreservesBothStreamsAndPaletteOnlySlots() {
    var source = JvContainer.FromBytes(Fixture());
    var expected = JvContainer.ReadPackets(source).ToArray();
    var bytes = VideoIO.Mux<JvWriter>(JvContainer.Streams(source), expected);
    var actual = JvContainer.ReadPackets(JvContainer.FromBytes(bytes)).ToArray();
    Assert.Multiple(() => {
      Assert.That(actual.Select(p => p.Data.ToArray()), Is.EqualTo(expected.Select(p => p.Data.ToArray())));
      Assert.That(actual.Select(p => p.PresentationTimestamp), Is.EqualTo(expected.Select(p => p.PresentationTimestamp)));
      Assert.That(actual.Select(p => p.IsKeyFrame), Is.EqualTo(expected.Select(p => p.IsKeyFrame)));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedLastChunkLeavesEarlierPacketsReadable() {
    var source = JvContainer.FromBytes(Fixture()[..^1]);
    using var packets = JvContainer.ReadPackets(source).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void EmptyAndAudioOnlySlotsSurvivePacketCopy() {
    var source = JvContainer.FromBytes(Fixture());
    var streams = JvContainer.Streams(source);
    var video = JvContainer.ReadPackets(source, 1).First();
    var audio = JvContainer.ReadPackets(source, 0).Single();
    var bytes = VideoIO.Mux<JvWriter>(streams, [
      audio with { ContainerPrivateData = new byte[] { 1, 0, 0, 0 } },
      video with { PresentationTimestamp = 3, DecodeTimestamp = 3 },
    ]);
    var result = JvContainer.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(JvContainer.Streams(result)[1].DeclaredFrameCount, Is.EqualTo(4));
      Assert.That(JvContainer.ReadSlot(result, 0), Is.Empty);
      Assert.That(JvContainer.ReadSlot(result, 1).Single().StreamIndex, Is.Zero);
      Assert.That(JvContainer.ReadSlot(result, 2), Is.Empty);
      Assert.That(JvContainer.ReadSlot(result, 3).Single().PresentationTimestamp, Is.EqualTo(3));
    });
  }

  [Test]
  [Category("Unit")]
  public void SilentVideoInputGetsAnEmptyPcmTrack() {
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = new CodecTag(0x766A),
      Width = 8, Height = 8, TimeBase = new Rational(1, 25),
    };
    var payload = JvContainer.ReadPackets(JvContainer.FromBytes(Fixture()), 1).First().Data;
    var file = VideoIO.Mux<JvWriter>([video], [new CodedPacket(0, payload, 0, 0, 1, true)]);
    var container = JvContainer.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(JvContainer.Streams(container)[0].SampleRate, Is.EqualTo(8000));
      Assert.That(JvContainer.ReadPackets(container, 0), Is.Empty);
      Assert.That(JvContainer.ReadPackets(container, 1).Single().Data.ToArray(), Is.EqualTo(payload.ToArray()));
    });
  }

  [TestCase(0)]
  [TestCase(4)]
  [Category("Unit")]
  public void WrongSignatureIsNotClaimed(int offset) {
    var file = Fixture();
    file[offset] ^= 1;
    Assert.That(JvContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void InconsistentIndexAndUnknownAudioAreRejected() {
    var file = Fixture();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(104), 2);
    Assert.Throws<InvalidDataException>(() => JvContainer.FromBytes(file));
    file = Fixture();
    file[117] = 1;
    Assert.Throws<NotSupportedException>(() => JvContainer.FromBytes(file));
  }
}
