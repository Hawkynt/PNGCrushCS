using System;
using System.Buffers.Binary;
using System.Linq;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Dhav;

[TestFixture]
public sealed class DhavContainerTests {

  private const uint _DATE = (24u << 26) | (1u << 22) | (1u << 17);
  private const long _EPOCH = 1704067200000;
  private static readonly byte[] _VIDEO = [0x80, 0, 40, 30, 0x81, 0, 2, 25];

  private static byte[] _Frame(byte type, uint number, ushort clock, byte[] extensions, byte[] payload, byte channel = 0, uint date = _DATE) {
    var bytes = new byte[32 + extensions.Length + payload.Length];
    "DHAV"u8.CopyTo(bytes);
    bytes[4] = type;
    bytes[6] = channel;
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), number);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), (uint)bytes.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), date);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), clock);
    bytes[22] = (byte)extensions.Length;
    extensions.CopyTo(bytes, 24);
    payload.CopyTo(bytes, 24 + extensions.Length);
    "dhav"u8.CopyTo(bytes.AsSpan(bytes.Length - 8));
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(bytes.Length - 4), (uint)bytes.Length);
    return bytes;
  }

  [Test]
  [Category("Unit")]
  public void GivenInterleavedRecording_WhenDemuxed_ThenPayloadTimingAndStreamsMatch() {
    byte[] file = [
      .._Frame(0xfd, 1, 100, _VIDEO, [1, 2, 3]),
      .._Frame(0xf0, 1, 200, [0x83, 1, 0x0e, 0], [4, 5]),
      .._Frame(0xfc, 2, 140, [], [6]),
      .._Frame(0xfc, 3, 140, [], [7]),
      .._Frame(0xf0, 2, 220, [], [8]),
      .._Frame(0xfd, 4, 0, [], [9], date: _DATE + 1),
    ];
    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.EqualTo("Dhav"));
    var streams = VideoFormatRegistry.ReadStreams(file);
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("H264")));
      Assert.That(streams[0].Width, Is.EqualTo(320));
      Assert.That(streams[0].Height, Is.EqualTo(240));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(25, 1)));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 1000)));
      Assert.That(streams[1].Kind, Is.EqualTo(MediaStreamKind.Audio));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
      Assert.That(streams[1].SampleRate, Is.EqualTo(8000));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 0, 1, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { _EPOCH, _EPOCH, _EPOCH + 40, _EPOCH + 80, _EPOCH + 20, _EPOCH + 1000 }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, true, false, false, true, true }));
      Assert.That(packets.SelectMany(p => p.Data.ToArray()), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }));
      Assert.That(VideoFormatRegistry.ReadPackets(file, 1).Count(), Is.EqualTo(2));
      Assert.That(VideoFormatRegistry.WritableFormats.Any(f => f.Name == "Dhav"), Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenPreambleAndDamage_WhenScanned_ThenOnlyCompleteRecordsAreReturned() {
    var preamble = new byte[1024];
    "DAHUA"u8.CopyTo(preamble);
    var damaged = _Frame(0xfc, 2, 20, [], [42]);
    BinaryPrimitives.WriteUInt32LittleEndian(damaged.AsSpan(12), uint.MaxValue);
    var badFooter = _Frame(0xfc, 3, 30, [], [43]);
    badFooter[^4] ^= 1;
    byte[] file = [
      ..preamble,
      .._Frame(0xfd, 1, 0, _VIDEO, [1]),
      ..damaged, ..new byte[4096], ..badFooter,
      .._Frame(0xfc, 4, 40, [], [2]),
      .._Frame(0xfc, 5, 50, [], [3])[..^1],
    ];
    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.EqualTo("Dhav"));
    Assert.That(VideoFormatRegistry.ReadPackets(file).SelectMany(p => p.Data.ToArray()), Is.EqualTo(new byte[] { 1, 2 }));
    Assert.That(VideoFormatRegistry.Detect("generic bytes"u8.ToArray()).ToString(), Is.EqualTo("Unknown"));
  }

  [Test]
  [Category("Unit")]
  public void GivenMultipleChannelsAndUnknownCodec_WhenOpened_ThenStreamsAreNotDropped() {
    byte[] file = [
      .._Frame(0xfd, 1, 0, _VIDEO, [1]),
      .._Frame(0xfd, 1, 0, [0x82, 0, 0, 0, 0x80, 2, 0xe0, 1, 0x81, 0, 0xfe, 30], [2], channel: 1),
    ];
    var streams = VideoFormatRegistry.ReadStreams(file);
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[1].Width, Is.EqualTo(640));
      Assert.That(streams[1].Height, Is.EqualTo(480));
      Assert.That(streams[1].CodecId, Does.Contain("FE"));
      Assert.That(VideoFormatRegistry.ReadPackets(file).Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1 }));
    });
  }
}
