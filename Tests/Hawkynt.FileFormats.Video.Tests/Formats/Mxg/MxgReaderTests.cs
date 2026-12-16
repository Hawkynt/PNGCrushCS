using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Mxg.Tests;

[TestFixture]
public sealed class MxgReaderTests {

  [Test]
  [Category("Unit")]
  public void FullFrameAudioAndDeltaPreservePacketsAndTiming() {
    var full = _Frame(1000000, false);
    var delta = _Frame(1125000, true);
    var audio = _Audio(1000125);
    byte[] data = [..full, ..audio, ..delta];
    var clip = MxgContainer.FromBytes(data);
    var streams = MxgContainer.Streams(clip);
    var packets = MxgContainer.ReadPackets(clip).ToArray();

    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Mxg));
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Mxg)!.Mux, Is.Null);
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].CodecId, Is.EqualTo("mxpeg"));
      Assert.That(streams[0].Width, Is.EqualTo(32));
      Assert.That(streams[0].Height, Is.EqualTo(16));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 1000000)));
      Assert.That(streams[1].SampleRate, Is.EqualTo(8000));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 1000000, 1000125, 1125000 }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(packets.Select(p => p.PresentationTimestamp)));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, true, false }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(full));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 0xff, 0xd8, 0xff, 0xd9 }));
      Assert.That(packets[1].Duration, Is.EqualTo(500));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(delta));
      Assert.That(MxgContainer.ReadPackets(clip), Is.EqualTo(packets));
    });
    foreach (var packet in packets) {
      Assert.That(MemoryMarshal.TryGetArray(packet.Data, out var segment), Is.True);
      Assert.That(segment.Array, Is.SameAs(data));
    }
  }

  [Test]
  [Category("Unit")]
  public void DamagedFrameAndTruncatedTailDoNotHideNextCompleteFrame() {
    var first = _Frame(1, false);
    var next = _Frame(3, false);
    byte[] data = [..first, 0xff, 0xd8, 0xff, 0xfe, 0, 1, ..new byte[4096], ..next, 0xff, 0xd8, 0xff, 0xfe, 0, 20, 1];
    Assert.That(MxgContainer.ReadPackets(MxgContainer.FromBytes(data)).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 1, 3 }));
  }

  [Test]
  [Category("Unit")]
  public void GenericJpegAndEmbeddedFalseCommentAreNotMxg() {
    byte[] fake = [0xff, 0xd8, .._Segment(0xe1, _Mxf(1)), 0xff, 0xd9];
    Assert.That(MxgContainer.MatchesSignature(fake), Is.False);
    Assert.Throws<InvalidDataException>(() => MxgContainer.FromBytes(fake));
    Assert.Throws<InvalidDataException>(() => MxgContainer.FromBytes([1, 2, 3, 4]));
  }

  private static byte[] _Frame(long timestamp, bool delta)
    => [0xff, 0xd8, .._Mxf(timestamp),
      ..(delta ? _Segment(0xfe, [(byte)'M', (byte)'X', (byte)'M', 0, 2, 0, 1, 0, 0x80]) : new byte[] {
        0xff, 0xdb, 0, 3, 0, 0xff, 0xc4, 0, 3, 0,
        0xff, 0xc0, 0, 11, 8, 0, 16, 0, 32, 1, 1, 0x11, 0,
      }),
      .._Segment(0xe1, [0xff, 0xd8, 0xff, 0xd9]),
      0xff, 0xda, 0, 2, 0x12, 0xff, 0, 0xd9, 0xff, 0xd0, 0x34, 0xff, 0xd9];

  private static byte[] _Mxf(long timestamp) {
    var payload = new byte[64];
    "MXF"u8.CopyTo(payload);
    BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(8), timestamp);
    return _Segment(0xfe, payload);
  }

  private static byte[] _Audio(long timestamp) {
    var payload = new byte[16];
    BinaryPrimitives.WriteUInt32LittleEndian(payload, 500);
    BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(4), timestamp);
    new byte[] { 0xff, 0xd8, 0xff, 0xd9 }.CopyTo(payload, 12);
    return _Segment(0xed, payload);
  }

  private static byte[] _Segment(byte marker, byte[] payload) {
    var length = payload.Length + 2;
    return [0xff, marker, (byte)(length >> 8), (byte)length, ..payload];
  }
}
