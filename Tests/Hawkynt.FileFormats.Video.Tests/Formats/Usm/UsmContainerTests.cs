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
    Assert.That(walk.MoveNext(), Is.True); // All three media packets precede the damaged content-end marker.
    Assert.Throws<InvalidDataException>(() => walk.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void ExplicitMaskKeyUnmasksVideoAndAdxKnownAnswer() {
    const ulong key = 0x01020304050607;
    // Independently calculated from the published key schedule with zero plaintext:
    // 8 first-window repetitions and 9 second-window repetitions for a 608-byte video packet.
    var first = Convert.FromHexString("070605D0FC1162F80B0EFAF9073BC4010AF2FEC0CAFE91BFF661752203CC800C");
    var second = Convert.FromHexString("F8F9FA2F03EE9D07F4F10506F8C43BFEF50D013F35016E40099E8ADDFC337FF3");
    var audioMask = Convert.FromHexString("F855FA5203559D43F4550552F8553B43F555015235556E4309558A52FC557F43");
    var video = new byte[608];
    for (var i = 64; i < 320; i += 32)
      first.CopyTo(video, i);
    for (var i = 320; i < video.Length; i += 32)
      second.CopyTo(video, i);
    var audio = new byte[352];
    audioMask.CopyTo(audio, 320);
    var streams = new MediaStreamInfo[] {
      new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VP90"),
        Width = 16, Height = 8, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1) },
      new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("ADX "),
        SampleRate = 48000, Channels = 2, TimeBase = new Rational(1, 25), CodecPrivateData = new byte[] { 0x80, 0 } },
    };
    var bytes = VideoIO.Mux<UsmWriter>(streams, [
      new CodedPacket(0, video, 0), new CodedPacket(1, audio, 0),
    ]);
    var opaque = UsmContainer.ReadPackets(UsmContainer.FromBytes(bytes)).ToArray();
    var plain = UsmContainer.ReadPackets(UsmContainer.FromBytes(bytes, key)).ToArray();
    Assert.Multiple(() => {
      Assert.That(opaque.Single(p => p.Data.Length == video.Length).Data.ToArray(), Is.EqualTo(video));
      Assert.That(plain.Single(p => p.Data.Length == video.Length).Data.ToArray(), Is.EqualTo(new byte[video.Length]));
      Assert.That(plain.Single(p => p.Data.Length == audio.Length).Data.ToArray(), Is.EqualTo(new byte[audio.Length]));
      Assert.Throws<ArgumentOutOfRangeException>(() => UsmContainer.FromBytes(bytes, 1UL << 56));
    });
  }

  [Test]
  [Category("Unit")]
  public void IndexedKeyFrameAccessAndCorruptIndexFallback() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VP90"),
      Width = 16, Height = 8, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    };
    var file = VideoIO.Mux<UsmWriter>([stream], [
      new CodedPacket(0, new byte[] { 1 }, 0, IsKeyFrame: true),
      new CodedPacket(0, new byte[] { 2 }, 1),
      new CodedPacket(0, new byte[] { 3 }, 2, IsKeyFrame: true),
    ]);
    var container = UsmContainer.FromBytes(file);
    Assert.That(container.ReadKeyFrame(0, 2).Data.ToArray(), Is.EqualTo(new byte[] { 3 }));
    Assert.Throws<ArgumentOutOfRangeException>(() => container.ReadKeyFrame(0, 1));

    // Locate the metadata chunk and damage the second row's absolute offset.
    var at = 0;
    while (file[at + 15] != 3)
      at += 8 + (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 4));
    var utf = at + 8 + file[at + 9];
    var rows = utf + 8 + BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(utf + 10));
    BinaryPrimitives.WriteUInt64BigEndian(file.AsSpan(rows + 16), ulong.MaxValue);
    var damaged = UsmContainer.FromBytes(file);
    Assert.That(damaged.ReadKeyFrame(0, 0).Data.ToArray(), Is.EqualTo(new byte[] { 1 }));
    Assert.Throws<ArgumentOutOfRangeException>(() => damaged.ReadKeyFrame(0, 2));
    Assert.That(UsmContainer.ReadPackets(damaged).Select(p => p.Data.ToArray()[0]), Is.EqualTo(new byte[] { 1, 2, 3 }));
  }

  [Test]
  [Category("Unit")]
  public void Mpeg2SequenceExtensionDistinguishesMpegFamily() {
    var utf = Convert.FromHexString("40555446000000310000001D00000021000000310000000000010004000000015400000000000000016D7065675F636F646563000000000000");
    byte[] elementary = [0, 0, 1, 0xB3, 1, 2, 3, 4, 0, 0, 1, 0xB5, 0x10];
    var file = _Chunk("CRID", 1, 0, [], 0)
      .Concat(_Chunk("@SFV", 1, 0, utf, 0))
      .Concat(_Chunk("@SFV", 0, 0, elementary, 0)).ToArray();
    var container = UsmContainer.FromBytes(file);
    Assert.That(UsmContainer.Streams(container).Single().Codec, Is.EqualTo(CodecTag.FromCharacters("MPG2")));
    Assert.That(UsmContainer.ReadPackets(container).Single().Data.ToArray(), Is.EqualTo(elementary));
  }

  [Test]
  [Category("Unit")]
  public void MetadataWalkRetainsUnknownMetadataAndCueData() {
    var file = _Chunk("CRID", 1, 0, [], 0)
      .Concat(_Chunk("@USR", 3, 0, [0xAA, 0xBB], 3))
      .Concat(_Chunk("@CUE", 0, 100, [9], 0)).ToArray();
    var container = UsmContainer.FromBytes(file);
    var chunks = container.ReadMetadataChunks().ToArray();
    Assert.Multiple(() => {
      Assert.That(chunks.Select(c => c.Tag), Is.EqualTo(new[] { "CRID", "@USR" }));
      Assert.That(chunks[1].Payload.ToArray(), Is.EqualTo(new byte[] { 0xAA, 0xBB }));
      Assert.That(UsmContainer.Streams(container).Single().Kind, Is.EqualTo(MediaStreamKind.Data));
      Assert.That(UsmContainer.ReadPackets(container).Single().Data.ToArray(), Is.EqualTo(new byte[] { 9 }));
    });
  }

  [TestCase(575)]
  [TestCase(576)]
  [TestCase(577)]
  [TestCase(601)]
  [Category("Unit")]
  public void BytePayloadMaskHandlesThresholdAndPadding(int length) {
    const ulong key = 0x01020304050607;
    var seed = Convert.FromHexString("070605D0FC1162F80B0EFAF9073BC4010AF2FEC0CAFE91BFF661752203CC800C");
    var later = seed.Select(value => (byte)(value ^ 255)).ToArray();
    var cipher = new byte[length];
    if (length >= 576) {
      for (var i = 64; i < 320; ++i)
        cipher[i] = seed[i % 32];
      for (var i = 320; i < length; ++i)
        cipher[i] = later[i % 32];
    }
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VP90"),
      Width = 16, Height = 8, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    };
    var file = VideoIO.Mux<UsmWriter>([stream], [new CodedPacket(0, cipher, 0)]);
    var decoded = UsmContainer.FromBytes(file, key, UsmMaskLayout.PayloadBytes);
    Assert.That(UsmContainer.ReadPackets(decoded).Single().Data.ToArray(), Is.EqualTo(new byte[length]));

    var writer = UsmWriter.Create([stream], new VideoMetadata(), key);
    writer.WritePacket(new CodedPacket(0, new byte[length], 0));
    var masked = writer.Finish();
    Assert.That(UsmContainer.ReadPackets(UsmContainer.FromBytes(masked)).Single().Data.ToArray(), Is.EqualTo(cipher));
    var nonzero = Enumerable.Range(0, length).Select(i => unchecked((byte)(i * 13 + 19))).ToArray();
    writer = UsmWriter.Create([stream], new VideoMetadata(), key);
    writer.WritePacket(new CodedPacket(0, nonzero, 0));
    Assert.That(UsmContainer.ReadPackets(UsmContainer.FromBytes(writer.Finish(), key, UsmMaskLayout.PayloadBytes))
      .Single().Data.ToArray(), Is.EqualTo(nonzero));
  }

  [Test]
  [Category("Unit")]
  public void PaddedWordMaskIncludesStoredPadding() {
    const ulong key = 0x01020304050607;
    var seed = Convert.FromHexString("070605D0FC1162F80B0EFAF9073BC4010AF2FEC0CAFE91BFF661752203CC800C");
    var utf = Convert.FromHexString("40555446000000310000001D00000021000000310000000000010004000000015400000000000000096D7065675F636F646563000000000000");
    var chunk = _Chunk("@SFV", 0, 0, new byte[575], 33);
    // 608 stored bytes, including encrypted padding; 575 media bytes.
    for (var i = 64; i < 320; ++i)
      chunk[32 + i] = seed[i % 32];
    for (var i = 320; i < 608; ++i)
      chunk[32 + i] = (byte)(seed[i % 32] ^ 255);
    var file = _Chunk("CRID", 1, 0, [], 0).Concat(_Chunk("@SFV", 1, 0, utf, 0)).Concat(chunk).ToArray();
    var container = UsmContainer.FromBytes(file, key, UsmMaskLayout.PaddedWords);
    Assert.That(UsmContainer.ReadPackets(container).Single().Data.ToArray(), Is.EqualTo(new byte[575]));
    Assert.Throws<NotSupportedException>(() => UsmContainer.ReadPackets(UsmContainer.FromBytes(file, key)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void FixtureDirectoryDescribesCompleteFileAndSectionBoundaries() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VP90"),
      Width = 16, Height = 8, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    };
    var file = VideoIO.Mux<UsmWriter>([stream], [new CodedPacket(0, new byte[] { 1, 2, 3 }, 0, IsKeyFrame: true)]);
    Assert.That(8 + BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(4)), Is.EqualTo(0x800));
    var utf = 32;
    var row = utf + 8 + BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(utf + 10));
    // Nine columns, 32 bytes per row; filesize is the third column.
    Assert.That(BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(row + 8)), Is.EqualTo(file.Length));
    Assert.That(BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(row + 20)), Is.EqualTo(ushort.MaxValue));
    Assert.That(BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(row + 32 + 8)), Is.EqualTo(3));
    var container = UsmContainer.FromBytes(file);
    var markers = container.ReadMetadataChunks().Where(chunk => chunk.PayloadType == 2)
      .Select(chunk => System.Text.Encoding.ASCII.GetString(chunk.Payload.Span)).ToArray();
    Assert.That(markers, Is.EqualTo(new[] {
      "#HEADER END     ===============\0", "#METADATA END   ===============\0", "#CONTENTS END   ===============\0",
    }));
    Assert.That(container.ReadKeyFrame(0, 0).Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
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
