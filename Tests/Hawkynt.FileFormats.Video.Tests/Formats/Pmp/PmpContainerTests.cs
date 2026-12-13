using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Pmp;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Pmp;

[TestFixture]
public sealed class PmpContainerTests {

  private static byte[] _Fixture(uint videoCodec = 1, uint audioCodec = 0) {
    // Two indexed groups, two audio tracks, one audio frame per track.
    var file = new byte[56 + 8 + 24 + 24];
    "pmpm"u8.CopyTo(file);
    uint[] words = [1, videoCodec, 2, 64, 48, 1, 25, audioCodec, 2, 1, 1152, 44100, 1, 49, 48];
    for (var i = 0; i < words.Length; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4 + 4 * i), words[i]);
    for (var i = 0; i < 2; ++i) {
      var at = 64 + 24 * i;
      file[at] = 1;
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 1), 123);
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 9), 2);
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 13), 1);
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 17), 0);
      file[at + 21] = (byte)(10 + i);
      file[at + 22] = 20;
      file[at + 23] = 30;
    }
    return file;
  }

  [TestCase(0u, 0u, "mp4v", ".mp3")]
  [TestCase(1u, 1u, "H264", "mp4a")]
  [Category("Unit")]
  public void IndexedGroupsPreservePacketsAndMetadata(uint video, uint audio, string videoTag, string audioTag) {
    var file = _Fixture(video, audio);
    var container = PmpContainer.FromBytes(file);
    var streams = PmpContainer.Streams(container);
    var packets = PmpContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Pmp));
      Assert.That(streams.Count, Is.EqualTo(3));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters(videoTag)));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 25)));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(streams[1].Codec, Is.EqualTo(CodecTag.FromCharacters(audioTag)));
      Assert.That(streams[1].SampleRate, Is.EqualTo(44100));
      Assert.That(streams[2].Channels, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 2, 0, 1, 2 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 0, 1, 1152, 1152 }));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[3].IsKeyFrame, Is.False);
      Assert.That(PmpContainer.ReadVideoFrame(container, 1).Data.ToArray(), Is.EqualTo(new byte[] { 11, 20 }));
      Assert.That(VideoIO.Mux<PmpWriter>(streams, packets, PmpContainer.Metadata(container)), Is.EqualTo(file));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedGroupYieldsEarlierPacketsThenFails() {
    var file = _Fixture();
    using var packets = PmpContainer.ReadPackets(PmpContainer.FromBytes(file[..^1])).GetEnumerator();
    for (var i = 0; i < 3; ++i)
      Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void NewMuxGroupsArbitraryTrackInterleaveByExactSampleClock() {
    MediaStreamInfo[] streams = [
      new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("mp4v"),
        Width = 64, Height = 48, TimeBase = new(1, 25), FrameRate = new(25, 1) },
      new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters(".mp3"),
        SampleRate = 44100, Channels = 2, TimeBase = new(1, 44100) },
      new() { Index = 2, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters(".mp3"),
        SampleRate = 44100, Channels = 2, TimeBase = new(1, 44100) },
    ];
    CodedPacket[] input = [
      new(2, new byte[] { 20 }, 0, 0, 1152),
      new(0, new byte[] { 10 }, 0, 0, 1, true),
      new(1, new byte[] { 30 }, 0, 0, 1152),
      new(0, new byte[] { 11 }, 1, 1, 1),
      new(2, new byte[] { 21 }, 1152, 1152, 1152),
      new(2, new byte[] { 22 }, 2304, 2304, 1152),
      new(1, new byte[] { 31 }, 1152, 1152, 1152),
      new(1, new byte[] { 32 }, 2304, 2304, 1152),
      new(2, new byte[] { 23 }, 3456, 3456, 1152),
      new(1, new byte[] { 33 }, 3456, 3456, 1152),
    ];
    var file = VideoIO.Mux<PmpWriter>(streams, input);
    var container = PmpContainer.FromBytes(file);
    var packets = PmpContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 1, 2, 2, 0, 1, 1, 2, 2 }));
      Assert.That(packets.Select(p => p.Data.Span[0]), Is.EqualTo(new byte[] { 10, 30, 31, 20, 21, 11, 32, 33, 22, 23 }));
      Assert.That(packets.Where(p => p.StreamIndex == 1).Select(p => p.PresentationTimestamp),
        Is.EqualTo(new long?[] { 0, 1152, 2304, 3456 }));
      Assert.That(VideoIO.Mux<PmpWriter>(PmpContainer.Streams(container), packets), Is.EqualTo(file));
    });
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<PmpWriter>(streams, input[..^1]));
  }

  [Test]
  [Category("Unit")]
  public void ProbeRequiresBothMagicAndVersion() {
    var file = _Fixture();
    Assert.That(PmpContainer.MatchesSignature(file), Is.True);
    file[0] ^= 1;
    Assert.That(PmpContainer.MatchesSignature(file), Is.False);
    file[0] ^= 1;
    file[4] = 2;
    Assert.That(PmpContainer.MatchesSignature(file), Is.False);
    var sony = new byte[127];
    sony[11] = 124;
    new byte[] { 255, 216, 255 }.CopyTo(sony, 124);
    Assert.That(PmpContainer.MatchesSignature(sony), Is.False);
  }
}
