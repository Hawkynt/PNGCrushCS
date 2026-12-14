using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Wtv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Wtv;

[TestFixture]
public sealed class WtvContainerTests {

  [Test]
  [Category("Unit")]
  public void GivenFragmentedTimeline_WhenDemuxed_ThenPayloadAndTimestampArePreserved() {
    var file = _Fixture();
    var container = WtvContainer.FromBytes(file);
    var stream = WtvContainer.Streams(container).Single();
    var packet = WtvContainer.ReadPackets(container).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("MPG2")));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 10000000)));
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(123456L));
      Assert.That(packet.Data.Length, Is.EqualTo(4100));
      Assert.That(packet.Data.Span[4099], Is.EqualTo(0xAB));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenRepeatedExtent_WhenOpened_ThenReject() {
    var file = _Fixture();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8192 + 4), 3);
    Assert.Throws<InvalidDataException>(() => WtvContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenInvalidRoot_WhenOpened_ThenReject() {
    var file = _Fixture();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(56), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => WtvContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenClearMpeg2_WhenMuxed_ThenTimestampAndPayloadRoundTrip() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MPG2"),
      Width = 32, Height = 24, TimeBase = new Rational(1, 1000),
      FrameRate = new Rational(25, 1),
    };
    var data = new byte[] { 0, 0, 1, 0, 0, 8 };
    var file = VideoIO.Mux<WtvWriter>([stream], [new CodedPacket(0, data, 40, IsKeyFrame: true)]);
    var reader = WtvContainer.FromBytes(file);
    var packet = WtvContainer.ReadPackets(reader).Single();
    Assert.Multiple(() => {
      Assert.That(packet.Data.ToArray(), Is.EqualTo(data));
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(400000L));
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(WtvContainer.Streams(reader).Single().Width, Is.EqualTo(32));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenACutOrCorruptedRecording_WhenOpened_ThenReadAsFarAsItGoesOrRefuseCleanly() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MPG2"),
      Width = 32, Height = 24, TimeBase = new Rational(1, 1000), FrameRate = new Rational(25, 1),
    };
    var packets = Enumerable.Range(0, 40)
      .Select(i => new CodedPacket(0, Enumerable.Repeat((byte)i, 700).ToArray(), i * 40L, IsKeyFrame: i % 10 == 0))
      .ToArray();
    var file = VideoIO.Mux<WtvWriter>([stream], packets);
    var random = new Random(1505);
    for (var round = 0; round < 300; ++round) {
      var damaged = round % 2 == 0
        ? file[..random.Next(file.Length)]
        : _Flip(file, random);
      try {
        var reader = WtvContainer.FromBytes(damaged);
        var read = WtvContainer.ReadPackets(reader).ToArray();
        if (round % 2 == 0)
          // What a cut file yields is a prefix of what was written, never invented bytes.
          for (var i = 0; i < read.Length; ++i)
            Assert.That(read[i].Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()), $"cut at round {round}");
      } catch (InvalidDataException) {
      } catch (NotSupportedException) {
      }
    }
  }

  private static byte[] _Flip(byte[] file, Random random) {
    var copy = (byte[])file.Clone();
    for (var i = 0; i < 8; ++i)
      copy[random.Next(copy.Length)] ^= (byte)(1 << random.Next(8));
    return copy;
  }

  [Test]
  [Category("Unit")]
  public void GivenDrmEvent_WhenOpened_ThenProtectionIsReported() {
    var file = _Fixture();
    new Guid("40749583-6b9d-4eec-b43c-67a1801e1a9b").TryWriteBytes(file.AsSpan(12288 + 128));
    Assert.That(() => WtvContainer.FromBytes(file), Throws.TypeOf<NotSupportedException>().With.Message.Contains("protected"));
  }

  [Test]
  [Category("Unit")]
  public void GivenTwoStreams_WhenMuxed_ThenMetadataAndPacketsRemainSeparate() {
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MPG2"),
      Width = 32, Height = 24, TimeBase = new Rational(1, 25),
    };
    var audio = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("ac-3"),
      SampleRate = 48000, Channels = 2, TimeBase = new Rational(1, 48000),
    };
    var metadata = new VideoMetadata { Title = "Test recording", TextEntries = [new("WM/MediaStationName", "Channel 1")] };
    var file = VideoIO.Mux<WtvWriter>([video, audio], [
      new CodedPacket(0, new byte[] { 1, 2 }, 1, IsKeyFrame: true),
      new CodedPacket(1, new byte[] { 3, 4 }, 4800),
    ], metadata);
    var reader = WtvContainer.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(WtvContainer.Streams(reader).Select(s => s.Kind), Is.EqualTo(new[] { MediaStreamKind.Video, MediaStreamKind.Audio }));
      Assert.That(WtvContainer.ReadPackets(reader).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 400000, 1000000 }));
      Assert.That(WtvContainer.ReadPackets(reader, 1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 3, 4 }));
      Assert.That(WtvContainer.Metadata(reader).Title, Is.EqualTo("Test recording"));
      Assert.That(WtvContainer.Metadata(reader).TextEntries.Any(e => e.Keyword == "WM/MediaStationName" && e.Text == "Channel 1"), Is.True);
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenMarkedKeyFrames_WhenSeeking_ThenStartAtPreviousKeyFrame() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MPG2"),
      Width = 32, Height = 24, TimeBase = new Rational(1, 25),
    };
    var packets = Enumerable.Range(0, 6)
      .Select(i => new CodedPacket(0, new byte[] { (byte)i }, i, IsKeyFrame: i % 3 == 0)).ToArray();
    var reader = WtvContainer.FromBytes(VideoIO.Mux<WtvWriter>([stream], packets));
    Assert.That(WtvContainer.ReadPacketsFromKeyFrame(reader, 0, 1600000).Select(p => p.Data.Span[0]),
      Is.EqualTo(new byte[] { 3, 4, 5 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenDoubleAllocationTable_WhenDemuxed_ThenPayloadIsPreserved() {
    var file = _Fixture();
    // Insert another table in the otherwise unused physical sector four.
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4096 + 56), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4096 + 60), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4 * 4096), 2);
    var reader = WtvContainer.FromBytes(file);
    Assert.That(WtvContainer.ReadPackets(reader).Single().Data.Span[4099], Is.EqualTo(0xAB));
  }

  [Test]
  [Category("Unit")]
  public void GivenTransportStreamDescriptions_WhenHeadersArrive_ThenWtvDeclaresActualGeometry() {
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MPG2"),
      Handler = new CodecTag(2), TimeBase = new Rational(1, 90000),
    };
    var audio = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = new CodecTag(3),
      Handler = new CodecTag(3), TimeBase = new Rational(1, 90000),
    };
    // MPEG-2 sequence start, 64x48, 25 fps; MPEG-1 Layer II, 48 kHz, stereo.
    var videoData = new byte[] { 0, 0, 1, 0xB3, 4, 0, 48, 0x13, 0, 0, 0x20, 0 };
    var audioData = new byte[] { 0xFF, 0xFD, 0x84, 0 };
    var file = VideoIO.Mux<WtvWriter>([video, audio], [
      new CodedPacket(0, videoData, 0, IsKeyFrame: true),
      new CodedPacket(1, audioData, 3600),
    ]);
    var reader = WtvContainer.FromBytes(file);
    var streams = WtvContainer.Streams(reader);
    Assert.Multiple(() => {
      Assert.That((streams[0].Width, streams[0].Height), Is.EqualTo((64, 48)));
      Assert.That((streams[1].SampleRate, streams[1].Channels), Is.EqualTo((48000, 2)));
      Assert.That(streams[1].CodecId, Is.EqualTo("mp2"));
      Assert.That(WtvContainer.ReadPackets(reader).Select(p => p.Data.ToArray()), Is.EqualTo(new[] { videoData, audioData }));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenBroadcastMetadataAndThumbnail_WhenRemuxed_ThenPreserveValues() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MPG2"),
      Width = 32, Height = 24, TimeBase = new Rational(1, 25),
    };
    var broadcast = new DateTimeOffset(2020, 3, 5, 18, 30, 0, TimeSpan.Zero).ToString("O");
    var thumbnail = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 };
    var metadata = new VideoMetadata {
      Title = "Evening news",
      TextEntries = [new("WM/MediaOriginalBroadcastDateTime", broadcast), new("WM/MediaStationName", "Channel 1")],
      CoverArt = [new(thumbnail, "image/jpeg", "Preview", "thumbnail")],
    };
    var reader = WtvContainer.FromBytes(VideoIO.Mux<WtvWriter>([stream],
      [new CodedPacket(0, new byte[] { 1 }, 0, IsKeyFrame: true)], metadata));
    var second = WtvContainer.FromBytes(VideoIO.Mux<WtvWriter>(WtvContainer.Streams(reader),
      WtvContainer.ReadPackets(reader), WtvContainer.Metadata(reader)));
    var actual = WtvContainer.Metadata(second);
    Assert.Multiple(() => {
      Assert.That(actual.Title, Is.EqualTo(metadata.Title));
      Assert.That(actual.TextEntries.Single(e => e.Keyword == "WM/MediaOriginalBroadcastDateTime").Text, Is.EqualTo(broadcast));
      Assert.That(actual.TextEntries.Single(e => e.Keyword == "WM/MediaStationName").Text, Is.EqualTo("Channel 1"));
      Assert.That(actual.CoverArt.Single().Data, Is.EqualTo(thumbnail));
      Assert.That(actual.CoverArt.Single().Description, Is.EqualTo("Preview"));
    });
  }

  [TestCase("mp1")]
  [TestCase("mp3")]
  [Category("Unit")]
  public void GivenUnsupportedMpegAudioLayer_WhenMuxed_ThenRefuseByName(string codec) {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("mpga"), CodecId = codec,
      SampleRate = 48000, Channels = 2, TimeBase = new Rational(1, 48000),
    };
    Assert.That(() => WtvWriter.Create([stream], VideoMetadata.Empty),
      Throws.TypeOf<NotSupportedException>().With.Message.Contains(codec));
  }

  [Test]
  [Category("Unit")]
  public void GivenNativeIndex_WhenSeeking_ThenStartNearTargetAndRecoverFromDamagedEvent() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MPG2"),
      Width = 32, Height = 24, TimeBase = new Rational(1, 25),
    };
    var packets = Enumerable.Range(0, 120)
      .Select(i => new CodedPacket(0, new byte[] { (byte)i }, i, IsKeyFrame: i % 10 == 0)).ToArray();
    var file = VideoIO.Mux<WtvWriter>([stream], packets);
    var reader = WtvContainer.FromBytes(file);
    var seek = WtvContainer.ReadPacketsFromIndex(reader, 30000000).ToArray();
    Assert.That(seek.Length, Is.LessThan(packets.Length));
    Assert.That(seek[0].PresentationTimestamp, Is.LessThanOrEqualTo(30000000L));
    Assert.That(seek[^1].Data.Span[0], Is.EqualTo(119));

    var rootOffset = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(56)) * 4096);
    var rootLength = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(48)));
    for (var at = rootOffset; at < rootOffset + rootLength;) {
      var length = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(at + 16));
      var nameLength = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at + 32)) * 2);
      var name = Encoding.Unicode.GetString(file, at + 40, nameLength).TrimEnd('\0');
      if (name == "timeline.table.0.entries.Events") {
        var sector = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at + 40 + nameLength)));
        BinaryPrimitives.WriteInt64LittleEndian(file.AsSpan(sector * 4096 + 8), long.MaxValue);
        break;
      }
      at += length;
    }
    var recovered = WtvContainer.FromBytes(file);
    Assert.That(WtvContainer.ReadPacketsFromIndex(recovered, 30000000).Count(), Is.EqualTo(packets.Length));
    Assert.That(WtvContainer.ReadPacketsFromKeyFrame(recovered, 0, 30000000).First().Data.Span[0], Is.EqualTo(70));
  }

  private static byte[] _Fixture() {
    var file = new byte[6 * 4096];
    new Guid("2000d8b7-4937-11da-a64e-0007e95ead8d").TryWriteBytes(file);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(48), 64);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(56), 1);
    var root = file.AsSpan(4096, 64);
    new Guid("9174b792-7059-4470-88df-063b82cc213d").TryWriteBytes(root);
    BinaryPrimitives.WriteUInt16LittleEndian(root[16..], 64);
    BinaryPrimitives.WriteUInt32LittleEndian(root[32..], 8);
    Encoding.Unicode.GetBytes("timeline").CopyTo(root[40..]);
    BinaryPrimitives.WriteUInt32LittleEndian(root[56..], 2);
    BinaryPrimitives.WriteUInt32LittleEndian(root[60..], 1);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8192), 3);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8196), 5);
    var timeline = new byte[8192].AsSpan();
    _Header(timeline, "2313a4ed-bf2d-454f-ad8a-d95ba7f91fee", 124);
    new Guid("73646976-0000-0010-8000-00aa00389b71").TryWriteBytes(timeline[60..]);
    new Guid("e06d8026-db46-11cf-b4d1-00805f6cbbea").TryWriteBytes(timeline[76..]);
    new Guid("0f6417d6-c318-11d0-a43f-00a0c9223196").TryWriteBytes(timeline[104..]);
    _Header(timeline[128..], "1be6055b-a997-4349-8817-1a655a298a97", 88);
    BinaryPrimitives.WriteInt64LittleEndian(timeline[168..], 123456);
    _Header(timeline[216..], "c2d2c395-9a7e-11da-8bf7-0007e95ead8d", 4132);
    timeline[248 + 4099] = 0xAB;
    BinaryPrimitives.WriteUInt64LittleEndian(root[24..], (1UL << 63) | 4352UL);
    timeline[..4096].CopyTo(file.AsSpan(12288));
    timeline[4096..].CopyTo(file.AsSpan(20480));
    return file;
  }

  private static void _Header(Span<byte> target, string guid, uint size) {
    new Guid(guid).TryWriteBytes(target);
    BinaryPrimitives.WriteUInt32LittleEndian(target[16..], size);
    BinaryPrimitives.WriteUInt32LittleEndian(target[20..], 2);
  }
}
