using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mv;

[TestFixture]
public sealed class MvContainerTests {
  [Test]
  [Category("Unit")]
  public void VersionTwoIndexDescribesIndependentFrames() {
    var file = _VersionTwo();
    var movie = MvContainer.FromBytes(file);
    var stream = MvContainer.Streams(movie).Single();
    var packets = MvContainer.ReadPackets(movie).ToArray();
    Assert.Multiple(() => {
      Assert.That(MvContainer.MatchesSignature(file), Is.True);
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("ARGB")));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(25, 1)));
      Assert.That(stream.Width, Is.EqualTo(1));
      Assert.That(stream.Height, Is.EqualTo(1));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.All.True);
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 0, 1, 2, 3 }));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 0, 4, 5, 6 }));
    });
    file[0] ^= 1;
    Assert.That(MvContainer.MatchesSignature(file), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void TruncatedPayloadRetainsCompleteEarlierPacket() {
    var movie = MvContainer.FromBytes(_VersionTwo()[..^1]);
    using var packets = MvContainer.ReadPackets(movie).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(new byte[] { 0, 1, 2, 3 }));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void TruncatedIndexAndUnsupportedVersionAreRefused() {
    Assert.Throws<InvalidDataException>(() => MvContainer.FromBytes(_VersionTwo()[..600]));
    Assert.Throws<NotSupportedException>(() => MvContainer.FromBytes([77, 79, 86, 73, 0, 1, 0, 0]));
  }

  [Test]
  [Category("Unit")]
  public void VersionThreeRoundTripKeepsAudioAndVideoPackets() {
    var audio = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("P16B"),
      SampleRate = 8000, Channels = 1, BitsPerSample = 16, TimeBase = new Rational(1, 8000),
    };
    var video = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ABGR"),
      Width = 1, Height = 1, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    };
    byte[] sound = [0x12, 0x34, 0x56, 0x78];
    byte[] pixels = [255, 3, 2, 1];
    var file = VideoIO.Mux<MvWriter>([audio, video], [
      new CodedPacket(0, sound, 0, 0, 2, true),
      new CodedPacket(1, pixels, 0, 0, 1, true),
      new CodedPacket(1, pixels, 1, 1, 1, true),
    ], new VideoMetadata {
      Title = "MV fixture",
      TextEntries = [new("COMMENT", "fixture"), new("MV:global:LOOP_MODE", "1"), new("MV:track:1:PIXEL_ASPECT", "1.25")],
    });
    var movie = MvContainer.FromBytes(file);
    var streams = MvContainer.Streams(movie);
    var packets = MvContainer.ReadPackets(movie).ToArray();
    Assert.Multiple(() => {
      Assert.That(file[..8], Is.EqualTo(new byte[] { 77, 79, 86, 73, 0, 0, 0, 3 }));
      Assert.That(streams.Select(s => s.Codec), Is.EqualTo(new[] { audio.Codec, video.Codec }));
      Assert.That(MvContainer.Metadata(movie).Title, Is.EqualTo("MV fixture"));
      Assert.That(MvContainer.Metadata(movie).TextEntries.Select(e => (e.Keyword, e.Text)), Is.EquivalentTo(new[] { ("COMMENT", "fixture"), ("MV:global:LOOP_MODE", "1"), ("MV:track:1:PIXEL_ASPECT", "1.25") }));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { sound, pixels, pixels }));
      Assert.That(MvContainer.ReadPackets(movie, 1).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets[0].Duration, Is.EqualTo(2));
    });
  }

  [Test]
  [Category("Unit")]
  public void UnsignedEightBitAudioUsesAudioFormat402() {
    var audio = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("raw "),
      SampleRate = 11025, Channels = 1, BitsPerSample = 8, TimeBase = new Rational(1, 11025),
    };
    var video = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ABGR"),
      Width = 1, Height = 1, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    };
    var file = VideoIO.Mux<MvWriter>([audio, video], [
      new CodedPacket(0, new byte[] { 0x80, 0x81 }, 0, 0, 2, true),
      new CodedPacket(1, new byte[] { 255, 3, 2, 1 }, 0, 0, 1, true),
    ]);
    var text = System.Text.Encoding.ASCII.GetString(file);
    var stream = MvContainer.Streams(MvContainer.FromBytes(file))[0];
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("AUDIO_FORMAT"));
      Assert.That(text, Does.Contain("402\0"));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("raw ")));
      Assert.That(stream.BitsPerSample, Is.EqualTo(8));
    });
  }

  [Test]
  [Category("Unit")]
  public void VersionTwoRawCanRemuxWithoutChangingComponentOrder() {
    var original = MvContainer.FromBytes(_VersionTwo());
    var file = VideoIO.Mux<MvWriter>(MvContainer.Streams(original), MvContainer.ReadPackets(original), MvContainer.Metadata(original));
    Assert.That(BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(4)), Is.EqualTo(2));
    var remuxed = MvContainer.FromBytes(file);
    Assert.That(MvContainer.ReadPackets(remuxed).Select(p => p.Data.ToArray()), Is.EqualTo(MvContainer.ReadPackets(original).Select(p => p.Data.ToArray())));
  }

  [Test]
  [Category("Unit")]
  public void RawCodecDistinguishesComponentOrderAndBottomUpRows() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ABGR"),
      Width = 1, Height = 2, CodecPrivateData = "BottomUp"u8.ToArray(),
    };
    var codec = FileFormat.Codecs.SgiRawVideoCodec.Create(stream);
    byte[] stored = [9, 6, 5, 4, 8, 3, 2, 1];
    Assert.That(codec.TryDecode(new CodedPacket(0, stored), out var frame), Is.True);
    Assert.That(frame.ToRgba32(), Is.EqualTo(new byte[] { 1, 2, 3, 8, 4, 5, 6, 9 }));
    Assert.That(codec.TryEncode(frame, 0, out var packet), Is.True);
    Assert.That(packet.Data.ToArray(), Is.EqualTo(stored));
  }

  private static byte[] _VersionTwo() {
    var file = new byte[592 + 40 + 8];
    "MOVI"u8.CopyTo(file);
    BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(4), 2);
    BinaryPrimitives.WriteInt64BigEndian(file.AsSpan(16), BitConverter.DoubleToInt64Bits(25));
    BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(24), 2);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(28), 2);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(32), 2);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(36), 1);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(40), 1);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(592), 632);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(600), 4);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(612), 636);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(620), 4);
    new byte[] { 0, 1, 2, 3, 0, 4, 5, 6 }.CopyTo(file, 632);
    return file;
  }
}
