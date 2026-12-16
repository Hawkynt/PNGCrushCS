using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Nuv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Nuv;

[TestFixture]
public sealed class NuvContainerTests {

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void GivenRecording_WhenDemuxed_ThenStreamsAndPacketsRetainWireData(bool myth) {
    var header = _Header(myth);
    var tables = _Record('D', myth ? 'F' : 'R', 0, 0, [1, 2]);
    var extension = new byte[512];
    "XVID"u8.CopyTo(extension.AsSpan(4));
    "LAME"u8.CopyTo(extension.AsSpan(8));
    BinaryPrimitives.WriteInt32LittleEndian(extension.AsSpan(12), 48000);
    BinaryPrimitives.WriteInt32LittleEndian(extension.AsSpan(16), 16);
    BinaryPrimitives.WriteInt32LittleEndian(extension.AsSpan(20), 2);
    var video = _Record('V', myth ? '4' : '2', 0, 40, [9, 8, 7]);
    var audio = _Record('A', myth ? '3' : '0', 0, 41, [1, 2, 3, 4]);
    var text = _Record('T', '0', 0, 42, [65]);
    byte[] file = [..header, ..tables, ..(myth ? _Record('X', '0', 0, 0, extension) : Array.Empty<byte>()),
      .."RTjjjjjjjjjj"u8, ..video, ..audio, ..text];
    var container = NuvContainer.FromBytes(file);
    var streams = NuvContainer.Streams(container);
    var packets = NuvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Nuv));
      Assert.That(streams, Has.Count.EqualTo(3));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters(myth ? "XVID" : "NUV ")));
      Assert.That(streams[0].FrameRate.ToDouble(), Is.EqualTo(25));
      Assert.That(streams[0].Width, Is.EqualTo(16));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 1000)));
      Assert.That(streams[0].CodecPrivateData.ToArray(), Is.EqualTo(new byte[] { 1, 2 }));
      Assert.That(streams[1].SampleRate, Is.EqualTo(myth ? 48000 : 44100));
      Assert.That(streams[2].Kind, Is.EqualTo(MediaStreamKind.Subtitle));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 2 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 40, 41, 42 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(myth ? new byte[] { 9, 8, 7 } : video));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
      Assert.That(NuvContainer.ReadPackets(container, 1).Count(), Is.EqualTo(1));
    });
    var remuxed = NuvContainer.FromBytes(VideoIO.Mux<NuvWriter>(streams, packets));
    var copied = NuvContainer.ReadPackets(remuxed).ToArray();
    Assert.That(copied.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
    Assert.That(copied.Select(p => p.PresentationTimestamp), Is.EqualTo(packets.Select(p => p.PresentationTimestamp)));
    Assert.That(copied.Select(p => p.IsKeyFrame), Is.EqualTo(packets.Select(p => p.IsKeyFrame)));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedPayload_WhenWalking_ThenTheBytesPresentEndTheWalkWithoutAllocating() {
    // FFmpeg's nuv_packet shrinks a cut-off final packet to what was read; the public
    // mythtvexample.nuv, a 5 MiB cut of a recording, ends that way.
    var video = _Record('V', '0', 0, 0, [1]);
    BinaryPrimitives.WriteInt32LittleEndian(video.AsSpan(8), 0xFFFFFF);
    var container = NuvContainer.FromBytes([.._Header(false), .._Record('D', 'R', 0, 0, []), ..video, 0, 0, 0]);
    var packets = NuvContainer.ReadPackets(container).ToArray();
    Assert.That(packets.Last().Data.Length, Is.LessThanOrEqualTo(12 + 4));
  }

  [Test]
  [Category("Unit")]
  public void GivenUnsupportedStream_WhenMuxing_ThenRefuse() {
    Assert.Throws<NotSupportedException>(() => NuvWriter.Create([
      new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Data }
    ], VideoMetadata.Empty));
  }

  [Test]
  [Category("Unit")]
  public void GivenSeekMarkersAndIndex_WhenSeeking_ThenFindActualKeyFrame() {
    var header = _Header(false);
    var first = _Record('V', '0', 0, 0, [1]);
    var delta = _Record('V', 'L', 1, 40, []);
    var second = _Record('V', 'N', 0, 80, []);
    byte[] file = [..header, .._Record('D', 'R', 0, 0, []), ..first, ..delta,
      .."RTjjjjjjjjjj"u8, ..second, .._Record('Q', '0', 0, 0, [255, 255, 255])];
    var container = NuvContainer.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(container.FindKeyFrame(79)!.Value.PresentationTimestamp, Is.Zero);
      Assert.That(container.FindKeyFrame(80)!.Value.PresentationTimestamp, Is.EqualTo(80));
      Assert.That(NuvContainer.ReadPackets(container).Count(), Is.EqualTo(3));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenFractionalMilliseconds_WhenMuxing_ThenRoundToTheClock() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("XVID"),
      Width = 16, Height = 16, TimeBase = new Rational(1, 30), FrameRate = new Rational(30, 1),
    };
    var bytes = VideoIO.Mux<NuvWriter>([stream], [
      new CodedPacket(0, new byte[] { 1 }, 0, 0, IsKeyFrame: true),
      new CodedPacket(0, new byte[] { 2 }, 1, 1),
      new CodedPacket(0, new byte[] { 3 }, 2, 2),
    ]);
    Assert.That(NuvContainer.ReadPackets(NuvContainer.FromBytes(bytes)).Select(static p => p.PresentationTimestamp),
      Is.EqualTo(new long?[] { 0, 33, 67 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenUnrepresentableTimestamp_WhenMuxing_ThenRefuse() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("XVID"),
      Width = 16, Height = 16, TimeBase = new Rational(1, 30), FrameRate = new Rational(30, 1),
    };
    var writer = NuvWriter.Create([stream], VideoMetadata.Empty);
    const long beyond = (long)int.MaxValue * 30;
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(new CodedPacket(0, new byte[] { 1 }, beyond, beyond)));
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(new CodedPacket(0, new byte[] { 1 }, 1, 2)));
  }

  [Test]
  [Category("Unit")]
  public void GivenMidstreamQuantizers_WhenRemuxing_ThenKeepWireFlagsButDoNotAdvertiseColdRestart() {
    var initial = _Record('V', '0', 0, 0, [1]);
    var update = _Record('D', 'R', 0, 20, new byte[512]);
    var after = _Record('V', '1', 0, 40, [2]);
    byte[] file = [.._Header(false), .._Record('D', 'R', 0, 0, new byte[512]), ..initial, ..update, ..after];
    var container = NuvContainer.FromBytes(file);
    var packets = NuvContainer.ReadPackets(container).ToArray();
    Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false }));
    var copied = NuvContainer.ReadPackets(NuvContainer.FromBytes(VideoIO.Mux<NuvWriter>(NuvContainer.Streams(container), packets))).ToArray();
    Assert.That(copied.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void GivenMythSeekTable_WhenSeeking_ThenValidateOffsetsAndFallBackIfDamaged(bool damaged) {
    var header = _Header(true);
    var extension = new byte[512];
    "XVID"u8.CopyTo(extension.AsSpan(4));
    "RAWA"u8.CopyTo(extension.AsSpan(8));
    BinaryPrimitives.WriteInt32LittleEndian(extension.AsSpan(12), 44100);
    BinaryPrimitives.WriteInt32LittleEndian(extension.AsSpan(16), 16);
    BinaryPrimitives.WriteInt32LittleEndian(extension.AsSpan(20), 2);
    var configuration = _Record('D', 'F', 0, 0, []);
    var marker = "RTjjjjjjjjjj"u8.ToArray();
    var sync = _Record('S', 'V', 0, 0, []);
    var first = _Record('V', '4', 0, 0, [1]);
    var delta = _Record('V', '4', 1, 40, [2]);
    var second = _Record('V', '4', 0, 80, [3]);
    var firstOffset = 72 + configuration.Length + 12 + extension.Length;
    var secondOffset = firstOffset + marker.Length + sync.Length + first.Length + delta.Length;
    var tableOffset = secondOffset + marker.Length + sync.Length + second.Length;
    BinaryPrimitives.WriteInt64LittleEndian(extension.AsSpan(60), tableOffset);
    var table = new byte[24];
    BinaryPrimitives.WriteInt64LittleEndian(table, firstOffset + marker.Length);
    BinaryPrimitives.WriteInt64LittleEndian(table.AsSpan(12), damaged ? secondOffset + 1 : secondOffset + marker.Length);
    BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(20), 1);
    byte[] file = [..header, ..configuration, .._Record('X', '0', 0, 0, extension),
      ..marker, ..sync, ..first, ..delta, ..marker, ..sync, ..second, .._Record('Q', '0', 0, 0, table)];
    var container = NuvContainer.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(container.HasValidSeekTable, Is.EqualTo(!damaged));
      Assert.That(container.FindKeyFrame(79)!.Value.Data.ToArray(), Is.EqualTo(new byte[] { 1 }));
      Assert.That(container.FindKeyFrame(80)!.Value.Data.ToArray(), Is.EqualTo(new byte[] { 3 }));
      Assert.That(container.FindKeyFrame(0)!.Value.PresentationTimestamp, Is.Zero);
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenNewMythRecording_WhenMuxed_ThenRebuildSeekTable() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("XVID"),
      Width = 16, Height = 16, TimeBase = new Rational(1, 1000), FrameRate = new Rational(25, 1),
    };
    var input = new[] {
      new CodedPacket(0, new byte[] { 1 }, 0, 0, IsKeyFrame: true),
      new CodedPacket(0, new byte[] { 2 }, 40, 40),
      new CodedPacket(0, new byte[] { 3 }, 80, 80, IsKeyFrame: true),
    };
    var bytes = VideoIO.Mux<NuvWriter>([stream], input);
    var container = NuvContainer.FromBytes(bytes);
    var output = NuvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(container.IsMythTv, Is.True);
      Assert.That(container.HasValidSeekTable, Is.True);
      Assert.That(container.FindKeyFrame(80)!.Value.Data.ToArray(), Is.EqualTo(new byte[] { 3 }));
      Assert.That(output.Select(static p => p.Data.ToArray()), Is.EqualTo(input.Select(static p => p.Data.ToArray())));
      Assert.That(output.Select(static p => p.PresentationTimestamp), Is.EqualTo(input.Select(static p => p.PresentationTimestamp)));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenDynamicHeaderChange_WhenWalking_ThenRefuseByName() {
    byte[] file = [.._Header(false), .._Record('D', 'R', 0, 0, []),
      .._Record('S', 'M', 0, 0, _Header(false))];
    var container = NuvContainer.FromBytes(file);
    var error = Assert.Throws<NotSupportedException>(() => NuvContainer.ReadPackets(container).ToArray());
    Assert.That(error!.Message, Does.Contain("S/M"));
  }

  [Test]
  [Category("Unit")]
  public void CorruptedFilesFailCleanly() {
    byte[] file = [.._Header(false), .._Record('D', 'R', 0, 0, []), .._Record('V', '0', 0, 0, [1, 2, 3, 4]),
      .._Record('A', '0', 0, 40, [5, 6, 7, 8]), .._Record('V', '0', 1, 40, [9, 10])];
    var random = new Random(1473);
    for (var trial = 0; trial < 600; ++trial) {
      var corrupt = (byte[])file.Clone();
      switch (trial % 4) {
        case 0:
          corrupt = corrupt[..random.Next(corrupt.Length)];
          break;
        case 1:
          for (var flips = random.Next(1, 6); flips > 0; --flips)
            corrupt[random.Next(corrupt.Length)] ^= (byte)(1 << random.Next(8));
          break;
        case 2:
          // Huge declared geometry, rate or record counts in the file header.
          BinaryPrimitives.WriteInt32LittleEndian(corrupt.AsSpan(20 + 4 * random.Next(13)), random.Next() | 0x4000_0000);
          break;
        default:
          // Huge declared record payload length.
          BinaryPrimitives.WriteInt32LittleEndian(corrupt.AsSpan(72 + 12 + 8 + 16 * random.Next(2)), random.Next() | 0x4000_0000);
          break;
      }
      try {
        var container = NuvContainer.FromBytes(corrupt);
        foreach (var packet in NuvContainer.ReadPackets(container))
          Assert.That(packet.Data.Length, Is.LessThanOrEqualTo(corrupt.Length));
      } catch (InvalidDataException) {
        // A clean refusal.
      } catch (NotSupportedException) {
        // A record type or header change the format model cannot represent, refused by name.
      }
    }
  }

  private static byte[] _Header(bool myth) {
    var header = new byte[72];
    (myth ? "MythTVVideo\0"u8 : "NuppelVideo\0"u8).CopyTo(header);
    "0.05\0"u8.CopyTo(header.AsSpan(12));
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), 16);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), 16);
    header[36] = (byte)'P';
    BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(40), BitConverter.DoubleToInt64Bits(4d / 3));
    BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(48), BitConverter.DoubleToInt64Bits(25));
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(56), 1);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(60), 1);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(64), 1);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(68), 12);
    return header;
  }

  private static byte[] _Record(char type, char compression, byte key, uint timestamp, byte[] payload) {
    var record = new byte[12 + payload.Length];
    record[0] = (byte)type;
    record[1] = (byte)compression;
    record[2] = key;
    BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(4), timestamp);
    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(8), payload.Length);
    payload.CopyTo(record, 12);
    return record;
  }
}
