using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Wc3Mve;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Wc3Mve;

[TestFixture]
[Category("Unit")]
public sealed class Wc3MveContainerTests {

  [Test]
  public void AFilmIsReadChunkByChunkAndWrittenBackByteForByte() {
    var file = Wc3MveFilms.Small();
    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.EqualTo("Wc3Mve"));
    var container = Wc3MveContainer.FromBytes(file);
    var streams = Wc3MveContainer.Streams(container);
    var packets = Wc3MveContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Select(static s => s.Kind), Is.EqualTo(new[] { MediaStreamKind.Video, MediaStreamKind.Audio, MediaStreamKind.Subtitle }));
      Assert.That((streams[0].Width, streams[0].Height, streams[0].DeclaredFrameCount, streams[0].FrameRate), Is.EqualTo((4, 3, (long?)3, new Rational(15, 1))));
      Assert.That(streams[0].CodecPrivateData.ToArray(), Is.EqualTo(Wc3MveFilms.Palette(0).Concat(Wc3MveFilms.Palette(64))));
      Assert.That((streams[1].CodecId, streams[1].SampleRate, streams[1].Channels), Is.EqualTo(("pcm_s16le", 22050, 1)));
      Assert.That(packets.Select(static p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 2, 1, 2, 0, 1 }));
      Assert.That(packets.Select(static p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 1, 1, 1470, 2, 2, 2940 }));
      Assert.That(packets.Where(static p => p.StreamIndex == 0).Select(static p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, true }));
      Assert.That(packets[6].Data.ToArray(), Is.EqualTo(Wc3MveFilms.Chunk("SHOT", 1, 0, 0, 0).Concat(Wc3MveFilms.Chunk("VGA ", Wc3MveFilms.FirstPicture()))));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(Wc3MveFilms.Chunk("VGA ", Wc3MveFilms.SecondPicture())[..(8 + Wc3MveFilms.SecondPicture().Length)]), "the padding is left out");
      Assert.That(Wc3MveFilms.SecondPicture().Length % 2, Is.EqualTo(1), "so that there is some");
      Assert.That(packets[3].Data.ToArray(), Is.EqualTo(Wc3MveFilms.Text("One")));
      Assert.That(Wc3MveContainer.ReadPackets(container, 2).Count(), Is.EqualTo(2));
      Assert.That(Wc3MveContainer.Metadata(container).Title, Is.EqualTo("film"));
      Assert.That(Wc3MveContainer.Metadata(container).Duration, Is.EqualTo(TimeSpan.FromSeconds(0.2)));
      Assert.That(VideoIO.Mux<Wc3MveWriter>(streams, packets), Is.EqualTo(file));
    });
  }

  /// <summary>Given the extension both formats share, when a film is detected, then its first bytes decide.</summary>
  [Test]
  public void InterplaysFilmsAreNotThese() {
    Assert.That(Wc3MveContainer.MatchesSignature("Interplay MVE File\x1A"u8), Is.False);
    var file = Wc3MveFilms.Small();
    file[0] ^= 1;
    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.Not.EqualTo("Wc3Mve"));
    Assert.Throws<InvalidDataException>(() => Wc3MveContainer.FromBytes(file));
    var console = Wc3MveFilms.Form(Wc3MveFilms.Chunk("3DO_", new byte[12]), Wc3MveFilms.Chunk("BRCH"));
    Assert.That(Assert.Throws<NotSupportedException>(() => Wc3MveContainer.FromBytes(console))!.Message, Does.Contain("3DO"));
  }

  [Test]
  public void AFilmWithoutASizeHasTheUsualOne() {
    var file = Wc3MveFilms.Form(Wc3MveFilms.Chunk("_PC_", new byte[12]), Wc3MveFilms.Chunk("BRCH"));
    var stream = Wc3MveContainer.Streams(Wc3MveContainer.FromBytes(file)).Single();
    Assert.That((stream.Width, stream.Height), Is.EqualTo((320, 165)));
  }

  /// <summary>Given a film that is cut off or goes on with something unknown, when it is read, then all before that place comes and then the refusal.</summary>
  [Test]
  public void WhatComesBeforeTheDamageIsRead() {
    var file = Wc3MveFilms.Small();
    foreach (var cut in new[] { file[..^1], file[..(file.Length - 1782 - 3)] }) {
      var container = Wc3MveContainer.FromBytes(cut);
      Assert.That(Wc3MveContainer.ReadPackets(container).Take(7).Count(), Is.EqualTo(7));
      Assert.That(Assert.Throws<InvalidDataException>(() => Wc3MveContainer.ReadPackets(container).Count())!.Message, Does.Contain("After 3 pictures").And.Contain("cut off"));
    }

    var unknown = file.AsSpan().LastIndexOf("AUDI"u8);
    file[unknown] = (byte)'X';
    Assert.That(Assert.Throws<InvalidDataException>(() => Wc3MveContainer.ReadPackets(Wc3MveContainer.FromBytes(file)).Count())!.Message, Does.Contain("XUDI"));
    Assert.Throws<InvalidDataException>(() => Wc3MveContainer.FromBytes(file[..100]), "cut off in the header");
    Assert.Throws<InvalidDataException>(() => Wc3MveContainer.FromBytes(Wc3MveFilms.Form(Wc3MveFilms.Chunk("WHAT"), Wc3MveFilms.Chunk("BRCH"))));
    Assert.Throws<InvalidDataException>(() => Wc3MveContainer.FromBytes(Wc3MveFilms.Form(Wc3MveFilms.Chunk("PALT", new byte[767]), Wc3MveFilms.Chunk("BRCH"))));
    Assert.Throws<InvalidDataException>(() => Wc3MveContainer.FromBytes(Wc3MveFilms.Form(Wc3MveFilms.Chunk("SIZE", Wc3MveFilms.U32(4, -1)), Wc3MveFilms.Chunk("BRCH"))));
  }

  /// <summary>Given pictures with palettes in their packets and nothing else, when they are written, then header, index and silence are made for them.</summary>
  [Test]
  public void PicturesAloneMakeACompleteFilm() {
    byte[] first = [.. Wc3MveFilms.Chunk("PALT", Wc3MveFilms.Palette(5)), .. Wc3MveFilms.Chunk("SHOT", new byte[4]), .. Wc3MveFilms.Chunk("VGA ", Wc3MveFilms.FirstPicture())];
    var file = VideoIO.Mux<Wc3MveWriter>([_Video(4, 3)], [new(0, first), new(0, Wc3MveFilms.Chunk("VGA ", Wc3MveFilms.SecondPicture()))]);
    byte[][] head = [Wc3MveFilms.Chunk("_PC_", Wc3MveFilms.U32(1, 0, 1)), Wc3MveFilms.Chunk("SOND", Wc3MveFilms.U32(3)), Wc3MveFilms.Chunk("SIZE", Wc3MveFilms.U32(4, 3)), Wc3MveFilms.Chunk("PALT", Wc3MveFilms.Palette(5))];
    Assert.That(file, Is.EqualTo(Wc3MveFilms.Form([.. head, Wc3MveFilms.Chunk("INDX", Wc3MveFilms.U32(12 + 12 + head.Sum(static c => c.Length))), Wc3MveFilms.Chunk("BRCH"),
      Wc3MveFilms.Chunk("SHOT", new byte[4]), Wc3MveFilms.Chunk("VGA ", Wc3MveFilms.FirstPicture()), Wc3MveFilms.Chunk("AUDI", new byte[2940]),
      Wc3MveFilms.Chunk("VGA ", Wc3MveFilms.SecondPicture()), Wc3MveFilms.Chunk("AUDI", new byte[2940])])));
  }

  /// <summary>Given sound in packets of 1000 samples, when it is written, then it is cut to the pictures, and its rest stays behind them.</summary>
  [Test]
  public void SoundIsCutToThePictures() {
    var sound = Enumerable.Range(0, 8000).Select(static i => (byte)(i * 3 >> 2)).ToArray();
    CodedPacket[] packets = [new(0, Wc3MveFilms.Chunk("VGA ", Wc3MveFilms.FirstPicture())), .. Enumerable.Range(0, 4).Select(i => new CodedPacket(1, sound.AsMemory(2000 * i, 2000), 1000 * i))];
    var container = Wc3MveContainer.FromBytes(VideoIO.Mux<Wc3MveWriter>([_Video(4, 3), _Audio()], packets));
    var pieces = Wc3MveContainer.ReadPackets(container, 1).ToArray();
    Assert.That(pieces.Select(static p => p.Data.Length), Is.EqualTo(new[] { 2940, 2940, 2940 }));
    Assert.That(pieces.SelectMany(static p => p.Data.ToArray()), Is.EqualTo(sound.Concat(new byte[820])));
    packets[^1] = packets[^1] with { PresentationTimestamp = 3001 };
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<Wc3MveWriter>([_Video(4, 3), _Audio()], packets), "a gap");
  }

  [Test]
  public void TheWriterRefusesWhatTheFormatCannotSay() {
    var picture = Wc3MveFilms.Chunk("VGA ", Wc3MveFilms.FirstPicture());
    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => Wc3MveWriter.Create([_Video(4, 3, 25)], new()));
      Assert.Throws<NotSupportedException>(() => Wc3MveWriter.Create([_Video(4, 3, 0)], new()));
      Assert.Throws<NotSupportedException>(() => Wc3MveWriter.Create([_Video(4, 3), _Audio(44100)], new()));
      Assert.Throws<NotSupportedException>(() => Wc3MveWriter.Create([_Video(4, 3), _Audio(), _Audio()], new()));
      Assert.Throws<NotSupportedException>(() => VideoIO.Mux<Wc3MveWriter>([_Video(4, 3)], [new(0, picture, 1)]));
      Assert.Throws<InvalidDataException>(() => VideoIO.Mux<Wc3MveWriter>([_Video(4, 3)], [new(0, (byte[])[.. Wc3MveFilms.Chunk("SHOT", new byte[4]), .. picture])]), "no such palette");
      Assert.Throws<InvalidDataException>(() => VideoIO.Mux<Wc3MveWriter>([_Video(4, 3)], [new(0, new byte[20])]));
    });
  }

  private static MediaStreamInfo _Video(int width, int height, int rate = 15) => new() {
    Index = 0, Kind = MediaStreamKind.Video, CodecId = "xan_wc3", Width = width, Height = height, TimeBase = rate == 0 ? Rational.Unknown : new(1, rate),
  };

  private static MediaStreamInfo _Audio(int rate = 22050) => new() {
    Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1), SampleRate = rate, Channels = 1, BitsPerSample = 16, TimeBase = new(1, rate),
  };
}
