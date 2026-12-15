using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Usm;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Usm;

[TestFixture]
public sealed class UsmContainerTests {
  [Test]
  [Category("Unit")]
  public void IndependentHeaderAndPacketPreserveClockAndPadding() {
    // One per-row uint32 column named mpeg_codec, value 9 (VP9).
    var utf = Convert.FromHexString("40555446000000310000001D00000021000000310000000000010004000000015400000000000000096D7065675F636F646563000000000000");
    var file = _Chunk("CRID", 1, 0, [], 0)
      .Concat(_Chunk("@SFV", 1, 0, utf, 0))
      .Concat(_Chunk("@SFV", 0, 100, [1, 2, 3], 5)).ToArray();
    var container = UsmContainer.FromBytes(file);
    var stream = UsmContainer.Streams(container).Single();
    var packet = UsmContainer.ReadPackets(container).Single();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Usm));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("VP90")));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 3000)));
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(100));
      Assert.That(packet.Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
    });
    file[0] ^= 1;
    Assert.That(UsmContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void MuxPreservesInterleavedPacketsAndDetectsTruncationLazily() {
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VP90"),
      Width = 16, Height = 8, TimeBase = new Rational(1, 3000), FrameRate = new Rational(30, 1),
    };
    var audio = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("HCA "),
      SampleRate = 48000, Channels = 2, TimeBase = new Rational(1, 3000),
    };
    var file = VideoIO.Mux<UsmWriter>([video, audio], [
      new CodedPacket(0, new byte[] { 1, 2 }, 0, IsKeyFrame: true),
      new CodedPacket(1, new byte[] { 3, 4 }, 0),
      new CodedPacket(0, new byte[] { 5, 6 }, 100),
    ]);
    var container = UsmContainer.FromBytes(file);
    var streams = UsmContainer.Streams(container);
    var packets = UsmContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Select(s => s.Codec), Is.EqualTo(new[] { video.Codec, audio.Codec }));
      Assert.That(streams[0].Width, Is.EqualTo(16));
      Assert.That(streams[1].SampleRate, Is.EqualTo(48000));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false }));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 100 }));
      Assert.That(packets.SelectMany(p => p.Data.ToArray()), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6 }));
      Assert.That(UsmContainer.ReadPackets(container, 1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 3, 4 }));
    });
    using var walk = UsmContainer.ReadPackets(UsmContainer.FromBytes(file[..^1])).GetEnumerator();
    Assert.That(walk.MoveNext(), Is.True);
    Assert.That(walk.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => walk.MoveNext());
  }

  private static byte[] _Chunk(string tag, byte type, uint time, byte[] payload, ushort padding) {
    var bytes = new byte[32 + payload.Length + padding];
    System.Text.Encoding.ASCII.GetBytes(tag).CopyTo(bytes, 0);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));
    bytes[9] = 24;
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(10), padding);
    bytes[15] = type;
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), time);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), 3000);
    payload.CopyTo(bytes, 32);
    return bytes;
  }
}
