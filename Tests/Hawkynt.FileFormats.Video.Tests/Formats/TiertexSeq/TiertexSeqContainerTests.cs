using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.TiertexSeq;

namespace Hawkynt.FileFormats.Video.Tests.Formats.TiertexSeq;

[TestFixture]
[Category("Unit")]
public sealed class TiertexSeqContainerTests {

  private const int _CHUNK = TiertexSeqFilms.Chunk;

  [Test]
  public void AFilmIsReadFieldByFieldAndWrittenBackByteForByte() {
    var file = TiertexSeqFilms.Small();
    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.EqualTo("TiertexSeq"));
    var container = TiertexSeqContainer.FromBytes(file);
    var streams = TiertexSeqContainer.Streams(container);
    var packets = TiertexSeqContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Select(static s => s.CodecId), Is.EqualTo(new[] { "tiertexseqvideo", "pcm_s16be" }));
      Assert.That((streams[0].Width, streams[0].Height, streams[0].DeclaredFrameCount), Is.EqualTo((256, 128, (long?)2)));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 25)));
      Assert.That(streams[0].FrameRate.ToDouble(), Is.EqualTo(2 * 25 / 3.0).Within(1e-9), "two pictures in three chunks");
      Assert.That((streams[1].SampleRate, streams[1].Channels, streams[1].BitsPerSample), Is.EqualTo((22050, 1, 16)));
      Assert.That(packets.Select(static p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 1, 0, 1 }));
      Assert.That(packets.Select(static p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 882, 2, 1764 }));
      Assert.That(packets.Select(static p => p.Duration), Is.EqualTo(new long?[] { 2, 882, 882, 1, 882 }));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(file[(102 * _CHUNK + 16)..(102 * _CHUNK + 1780)]));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo((byte[])[3, .. file.AsSpan(101 * _CHUNK + 1780, 768 + 192)]));
      Assert.That(packets[3].Data.ToArray(), Is.EqualTo((byte[])[3, .. file.AsSpan(103 * _CHUNK + 1780, 768), .. file.AsSpan(102 * _CHUNK + 1780, 204), .. file.AsSpan(103 * _CHUNK + 2548, 3596)]));
      Assert.That(TiertexSeqContainer.ReadPackets(container, 1).Count(), Is.EqualTo(3));
      Assert.That(TiertexSeqContainer.Metadata(container).Duration, Is.EqualTo(TimeSpan.FromSeconds(0.12)));
      Assert.That(VideoIO.Mux<TiertexSeqWriter>(streams, packets), Is.EqualTo(file));
    });
  }

  /// <summary>Given pictures at ten a second and no sound, when they are written, then each is in the chunk nearest to its time and the sound is silence.</summary>
  [Test]
  public void OtherFrameRatesGoToTheNearestChunkAndSilenceIsWritten() {
    var pictures = Enumerable.Range(0, 4).Select(static i => new CodedPacket(0, _Picture(128 + i), i)).ToArray();
    var file = VideoIO.Mux<TiertexSeqWriter>([_Stream(new(1, 10))], pictures);
    var container = TiertexSeqContainer.FromBytes(file);
    var packets = TiertexSeqContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(file, Has.Length.EqualTo((101 + 10) * _CHUNK));
      Assert.That(packets.Where(static p => p.StreamIndex == 0).Select(static p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 3, 5, 8 }));
      Assert.That(packets.Where(static p => p.StreamIndex == 0).Select(static p => p.Data.ToArray()), Is.EqualTo(pictures.Select(static p => p.Data.ToArray())));
      Assert.That(packets.Where(static p => p.StreamIndex == 1).SelectMany(static p => p.Data.ToArray()), Is.All.Zero);
      Assert.That(TiertexSeqContainer.Streams(container)[0].FrameRate, Is.EqualTo(new Rational(10, 1)));
    });
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<TiertexSeqWriter>([_Stream(new(1, 50))], pictures), "two pictures in one chunk");
  }

  /// <summary>Given big pictures, when they are written, then their data begins in the lead-in and every buffer holds one picture at a time.</summary>
  [Test]
  public void PictureDataIsBroughtInAheadOfTime() {
    var pictures = Enumerable.Range(0, 29).Select(static i => new CodedPacket(0, _Picture(20000 + i), i)).ToArray();
    var file = VideoIO.Mux<TiertexSeqWriter>([_Stream(new(1, 25))], pictures);
    var read = TiertexSeqContainer.ReadPackets(TiertexSeqContainer.FromBytes(file), 0).ToArray();
    Assert.That(read.Select(static p => p.Data.ToArray()), Is.EqualTo(pictures.Select(static p => p.Data.ToArray())));

    var endless = Enumerable.Range(0, 200).Select(static i => new CodedPacket(0, _Picture(20000), i)).ToArray();
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<TiertexSeqWriter>([_Stream(new(1, 25))], endless), "more than the chunks bring");
  }

  [Test]
  public void SoundOfEitherByteOrderAndAnyPacketSizeIsTaken() {
    var samples = Enumerable.Range(0, 2000).Select(static i => (byte)(i * 3)).ToArray();
    MediaStreamInfo Sound(string id) => new() { Index = 1, Kind = MediaStreamKind.Audio, CodecId = id, SampleRate = 22050, Channels = 1, BitsPerSample = 16, TimeBase = new(1, 22050) };
    byte[] Written(string id) {
      var film = VideoIO.Mux<TiertexSeqWriter>([_Stream(new(1, 25)), Sound(id)], [new(0, _Picture(128), 0), new(1, samples[..600], 0), new(1, samples[600..], 300)]);
      return [.. TiertexSeqContainer.ReadPackets(TiertexSeqContainer.FromBytes(film), 1).SelectMany(static p => p.Data.ToArray())];
    }

    var big = Written("pcm_s16be");
    var little = Written("pcm_s16le");
    Assert.Multiple(() => {
      Assert.That(big, Has.Length.EqualTo(2 * 1764), "filled up to whole chunks");
      Assert.That(big[..2000], Is.EqualTo(samples));
      Assert.That(big[2000..], Is.All.Zero);
      Assert.That(little[..2000], Is.EqualTo(samples.Select((_, i) => samples[i ^ 1])));
      Assert.Throws<NotSupportedException>(() => Written("pcm_u8"));
      Assert.Throws<NotSupportedException>(() => VideoIO.Mux<TiertexSeqWriter>([_Stream(new(1, 25)), Sound("pcm_s16be")], [new(1, samples, 5000)]), "a gap in the sound");
    });
  }

  [TestCase(0, 1)]
  [TestCase(255, 9)]
  [TestCase(300, 1)]
  [TestCase(6144 + 4, 200)]
  [TestCase(6144 + 15, 99)]
  public void AFileThatCannotBeAFilmIsNotClaimed(int at, byte value) {
    var file = TiertexSeqFilms.Small();
    file[at] = value;
    Assert.That(TiertexSeqContainer.MatchesExtendedProbe(file.AsSpan(0, TiertexSeqContainer.ExtendedProbeLength), file.Length), Is.False);
    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.Not.EqualTo("TiertexSeq"));
  }

  [Test]
  public void ZerosAloneAreNotAFilm() {
    Assert.That(VideoFormatRegistry.Detect(new byte[_CHUNK * 110]).ToString(), Is.Not.EqualTo("TiertexSeq"));
    Assert.Throws<InvalidDataException>(() => TiertexSeqContainer.FromBytes(new byte[_CHUNK * 110]));
    Assert.Throws<InvalidDataException>(() => TiertexSeqContainer.FromBytes(TiertexSeqFilms.Small()[..6000]));
  }

  /// <summary>Given damage in a chunk, when the film is read, then what comes before is read and the damage is named.</summary>
  [TestCase(103 * 6144 + 0, 1, 255, TestName = "SoundPastTheChunk")]
  [TestCase(103 * 6144 + 2, 1, 255, TestName = "PalettePastTheChunk")]
  [TestCase(103 * 6144 + 4, 0, 7, TestName = "UnknownBufferShown")]
  [TestCase(103 * 6144 + 5, 0, 0, TestName = "BufferOverfull")]
  [TestCase(103 * 6144 + 14, 1, 255, TestName = "PieceTooLong")]
  public void DamageIsRefusedWhereItIs(int at, int high, byte value) {
    var file = TiertexSeqFilms.Small();
    file[at + high] = value;
    var container = TiertexSeqContainer.FromBytes(file);
    Assert.That(TiertexSeqContainer.ReadPackets(container).Take(3).Count(), Is.EqualTo(3));
    Assert.Throws<InvalidDataException>(() => TiertexSeqContainer.ReadPackets(container).Count());
  }

  [Test]
  public void ACutFilmGivesItsWholeChunks() {
    var container = TiertexSeqContainer.FromBytes(TiertexSeqFilms.Small()[..^1]);
    Assert.That(TiertexSeqContainer.ReadPackets(container).Take(3).Count(), Is.EqualTo(3));
    Assert.Throws<InvalidDataException>(() => TiertexSeqContainer.ReadPackets(container).Count());
    var lead = TiertexSeqFilms.Small();
    lead[50 * _CHUNK + 4] = 0;
    Assert.Throws<InvalidDataException>(() => TiertexSeqContainer.ReadPackets(TiertexSeqContainer.FromBytes(lead)).Count(), "a picture in the lead-in");
  }

  [Test]
  public void TheWriterRefusesWhatTheFormatCannotSay() {
    var writer = TiertexSeqWriter.Create([_Stream(new(1, 25))], new());
    writer.WritePacket(new(0, _Picture(128), 5));
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(new(0, _Picture(128), 5)), "the same time");
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(new(0, _Picture(128), 4)), "backward");
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[] { 2, 0 }, 6)), "data shorter than its methods");
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[] { 4 }, 6)), "unknown flags");
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(new(1, new byte[2], 0)), "no sound stream");
    Assert.Throws<NotSupportedException>(() => TiertexSeqWriter.Create([new() { Index = 0, Kind = MediaStreamKind.Video, CodecId = "yop", TimeBase = new(1, 25) }], new()));
    Assert.Throws<NotSupportedException>(() => TiertexSeqWriter.Create([_Stream(Rational.Unknown)], new()), "no clock");
    writer.Finish();
    Assert.Throws<InvalidOperationException>(() => writer.Finish());
  }

  private static byte[] _Picture(int length) {
    var packet = new byte[769 + length];
    packet[0] = 3;
    for (var i = 769 + 128; i < packet.Length; ++i)
      packet[i] = (byte)(i * 31 + length);
    return packet;
  }

  private static MediaStreamInfo _Stream(Rational timeBase) => new() {
    Index = 0, Kind = MediaStreamKind.Video, CodecId = "tiertexseqvideo", Width = 256, Height = 128, TimeBase = timeBase,
  };
}
