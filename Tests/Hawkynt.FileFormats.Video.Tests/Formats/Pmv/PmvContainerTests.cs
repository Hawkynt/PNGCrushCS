using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Pmv.Tests;

[TestFixture]
public sealed class PmvContainerTests {

  [Test]
  [Category("Unit")]
  public void GivenMovie_WhenOpened_ThenStreamsAndPacketsAreExposed() {
    var bytes = _Movie();
    Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Pmv));
    var movie = PmvContainer.FromBytes(bytes);
    var streams = PmvContainer.Streams(movie);
    var packets = PmvContainer.ReadPackets(movie).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].Width, Is.EqualTo(4));
      Assert.That(streams[0].Height, Is.EqualTo(4));
      Assert.That(streams[0].FrameRate.Numerator, Is.EqualTo(10));
      Assert.That(streams[0].CodecPrivateData.Length, Is.EqualTo(768));
      Assert.That(streams[1].SampleRate, Is.EqualTo(11025));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 1 }));
      Assert.That(packets[2].PresentationTimestamp, Is.EqualTo(1));
      Assert.That(packets[3].PresentationTimestamp, Is.EqualTo(3));
      Assert.That(packets[1].Duration, Is.EqualTo(3));
      Assert.That(packets[1].Data.Span.ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 0, 3, 0, 1, 0, 5, 1, 2, 3 }));
    });
    bytes[0] ^= 1;
    Assert.That(PmvContainer.MatchesSignature(bytes), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenCodedMovie_WhenRemuxed_ThenEveryByteIsPreserved() {
    var bytes = _Movie();
    var movie = PmvContainer.FromBytes(bytes);
    var writer = PmvWriter.Create(PmvContainer.Streams(movie), PmvContainer.Metadata(movie));
    foreach (var packet in PmvContainer.ReadPackets(movie))
      writer.WritePacket(packet);
    Assert.That(writer.Finish(), Is.EqualTo(bytes));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedFinalFrame_WhenEnumerated_ThenFirstFrameSurvivesAndErrorIsReported() {
    var movie = PmvContainer.FromBytes(_Movie()[..^1]);
    using var packets = PmvContainer.ReadPackets(movie).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenBadOffset_WhenEnumerated_ThenItIsRefused() {
    var bytes = _Movie();
    // Second frame audio offset points into its own header.
    _U32(bytes, 16 + 826 + 139 + 16, 1);
    var movie = PmvContainer.FromBytes(bytes);
    Assert.Throws<InvalidDataException>(() => PmvContainer.ReadPackets(movie).ToArray());
  }

  private static byte[] _Movie() {
    var header = new byte[826];
    _U16(header, 0, 100);
    _U32(header, 6, 2);
    _U16(header, 12, 11025);
    _U16(header, 14, 10);
    _U16(header, 16, 2);
    var frame = new byte[131];
    _U32(frame, 8, 96);
    _U32(frame, 12, 108);
    _U16(frame, 92, 3);
    _U16(frame, 94, 1);
    frame[96] = 5;
    frame[97] = 1;
    frame[98] = 2;
    frame[99] = 3;
    _U32(frame, 100, 27);
    _U16(frame, 108, 4);
    _U16(frame, 110, 4);
    _U16(frame, 112, 26);
    _U16(frame, 116, 27);
    _U16(frame, 120, 31);
    _U16(frame, 124, 1);
    frame[127] = 7;
    return _Chunk("MOVE"u8, [.. _Chunk("MHED"u8, header), .. _Chunk("MFRM"u8, frame), .. _Chunk("MFRM"u8, frame)]);
  }

  private static byte[] _Chunk(ReadOnlySpan<byte> tag, byte[] payload) {
    var result = new byte[8 + payload.Length];
    tag.CopyTo(result);
    _U32(result, 4, (uint)payload.Length);
    payload.CopyTo(result, 8);
    return result;
  }

  private static void _U16(byte[] data, int at, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at), value);
  private static void _U32(byte[] data, int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), value);
}
