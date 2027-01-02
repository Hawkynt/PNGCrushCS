using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.PhotoMotion;
using static Hawkynt.FileFormats.Video.Tests.PhotoMotionFilms;

namespace Hawkynt.FileFormats.Video.Tests.Formats.PhotoMotion;

[TestFixture]
[Category("Unit")]
public sealed class PhotoMotionContainerTests {

  /// <summary>Given joined films with sound of two kinds, when they are read and written, then every chunk is where it was.</summary>
  [Test]
  public void AnEarlyFilmIsReadChunkByChunkAndWrittenBackByteForByte() {
    var file = Early();
    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.EqualTo("PhotoMotion"));
    var container = PhotoMotionContainer.FromBytes(file);
    var streams = PhotoMotionContainer.Streams(container);
    var packets = PhotoMotionContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Select(static s => s.CodecId), Is.EqualTo(new[] { "mmvideo", "pcm_u8" }));
      Assert.That((streams[0].Width, streams[0].Height, streams[0].DeclaredFrameCount), Is.EqualTo((4, 2, (long?)3)));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(10, 1)));
      Assert.That((streams[1].SampleRate, streams[1].Channels, streams[1].BitsPerSample), Is.EqualTo((8000, 1, 8)));
      Assert.That(packets.Select(static p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 1, 0, 0 }));
      Assert.That(packets.Select(static p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 4, 1, 2 }));
      Assert.That(packets.Select(static p => p.IsKeyFrame), Is.EqualTo(new[] { true, true, true, false, true }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 128, 130, 126, 128 }));
      Assert.That(packets[0].ContainerPrivateData.ToArray(), Is.EqualTo(Chunk(0x14, 9, 9, 9)), "Digispeech is kept");
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo((byte[])[.. Chunk(0x31, 32, 0, 2, 0, 63, 0, 0, 1, 2, 3), .. Chunk(0x02, 32, 33, 32, 33, 33, 33, 32, 32)]));
      Assert.That(PhotoMotionContainer.ReadPackets(container, 1).Count(), Is.EqualTo(2));
      Assert.That(PhotoMotionContainer.Metadata(container).Duration, Is.EqualTo(TimeSpan.FromSeconds(0.3)));
      Assert.That(VideoIO.Mux<PhotoMotionWriter>(streams, packets), Is.EqualTo(file));
    });
  }

  /// <summary>Given a film without a header of its own, when it is written, then the header counts its pictures and lists its sound.</summary>
  [TestCase(0, 0x16)]
  [TestCase(8000, 0x18)]
  [TestCase(11025, 0x18)]
  public void ANewFilmGetsTheLaterHeader(int rate, int headerLength) {
    var (video, audio) = (_Video(new(1, 15)), _Audio(Math.Max(1, rate)));
    CodedPacket[] packets = [new(0, Chunk(0x02, new byte[8])), new(0, Chunk(0x05, 2, 0, 0, 2))];
    if (rate != 0)
      packets = [new(1, new byte[2500]), .. packets];
    var file = VideoIO.Mux<PhotoMotionWriter>(rate == 0 ? [video] : [video, audio], packets);
    var container = PhotoMotionContainer.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(file[..12], Is.EqualTo(new byte[] { 0, 0, (byte)headerLength, 0, 0, 0, 2, 0, 15, 0, 19, 0 }));
      Assert.That(PhotoMotionContainer.Streams(container).Skip(1).Select(static s => s.SampleRate), Is.EqualTo(rate == 0 ? Array.Empty<int>() : [rate]));
      Assert.That(PhotoMotionContainer.ReadPackets(container, 1).Select(static p => p.Data.Length), Is.EqualTo(rate == 0 ? Array.Empty<int>() : [1024, 1024, 452]));
      Assert.That(PhotoMotionContainer.ReadPackets(container, 0).Count(), Is.EqualTo(2));
    });
  }

  /// <summary>Given a film cut anywhere, when it is read, then the whole pictures before the cut come out and the cut is reported.</summary>
  [Test]
  public void ACutFilmGivesWhatIsWhole() {
    var file = Early();
    var whole = PhotoMotionContainer.ReadPackets(PhotoMotionContainer.FromBytes(file)).ToArray();
    for (var length = 33; length < file.Length; ++length) {
      var read = 0;
      try {
        foreach (var packet in PhotoMotionContainer.ReadPackets(PhotoMotionContainer.FromBytes(file[..length])))
          Assert.That(packet.Data.Span.SequenceEqual(whole[read++].Data.Span), Is.True, $"{length} bytes, packet {read}");
      } catch (InvalidDataException) {
        continue;
      }

      Assert.That(read, Is.LessThanOrEqualTo(whole.Length), $"{length} bytes end with a chunk");
    }
  }

  [Test]
  public void OtherFilesAreNotClaimed() {
    var file = Early();
    Assert.That(PhotoMotionContainer.MatchesSignature(file), Is.True);
    foreach (var (at, value) in new[] { (0, 1), (2, 27), (3, 1), (8, 0), (8, 61), (10, 18), (12, 5), (12, 0), (15, 9) }) {
      var other = file.ToArray();
      other[at] = (byte)value;
      Assert.That(PhotoMotionContainer.MatchesSignature(other), Is.False, $"byte {at}");
      Assert.Throws<InvalidDataException>(() => PhotoMotionContainer.FromBytes(other));
    }
  }

  [Test]
  public void WhatTheFilmCannotSayIsRefused() {
    var (video, audio) = (_Video(new(1, 10)), _Audio(8000));
    var picture = Chunk(0x02, new byte[8]);
    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => PhotoMotionWriter.Create([audio], new()));
      Assert.Throws<NotSupportedException>(() => PhotoMotionWriter.Create([_Video(new(1001, 30000))], new()));
      Assert.Throws<NotSupportedException>(() => PhotoMotionWriter.Create([_Video(new(1, 61))], new()));
      Assert.Throws<NotSupportedException>(() => PhotoMotionWriter.Create([video, _Audio(22050)], new()));
      Assert.Throws<NotSupportedException>(() => PhotoMotionWriter.Create([video, _Audio(8000, 2)], new()));
      Assert.Throws<NotSupportedException>(() => PhotoMotionWriter.Create([video], new()).WritePacket(new(1, new byte[4])));
      Assert.Throws<NotSupportedException>(() => PhotoMotionWriter.Create([video], new()).WritePacket(new(0, picture, 1)));
      Assert.Throws<InvalidDataException>(() => PhotoMotionWriter.Create([video], new()).WritePacket(new(0, picture[..^1])));
      Assert.Throws<InvalidDataException>(() => PhotoMotionWriter.Create([video], new()).WritePacket(new(0, Chunk(0x15, 1))));
      Assert.Throws<InvalidDataException>(() => PhotoMotionWriter.Create([video], new()).WritePacket(new(0, (byte[])[.. picture, .. picture])));
    });
  }

  private static MediaStreamInfo _Video(Rational timeBase) => new() {
    Index = 0, Kind = MediaStreamKind.Video, CodecId = "mmvideo", Width = 4, Height = 2, TimeBase = timeBase,
  };

  private static MediaStreamInfo _Audio(int rate, int channels = 1) => new() {
    Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1), SampleRate = rate, Channels = channels, BitsPerSample = 8, TimeBase = new(1, rate),
  };
}
