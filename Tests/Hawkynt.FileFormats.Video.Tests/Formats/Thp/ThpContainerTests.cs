using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mth;
using FileFormat.Thp;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Thp;

/// <summary>THP and MTH files: the layout both versions have, both byte orders, several audio tracks, and damage.</summary>
[TestFixture]
public sealed class ThpContainerTests {

  // ============================================================================================
  // Layout
  // ============================================================================================

  [TestCase(false, 0, 76)]
  [TestCase(false, 1, 88)]
  [TestCase(true, 0, 80)]
  [TestCase(true, 1, 96)]
  [TestCase(true, 3, 96)]
  [Category("Unit")]
  public void TheHeaderIsLaidOutAsInRealFilms(bool isNew, int tracks, int firstFrame) {
    var (streams, packets) = _Film(3, tracks, ThpFilms.State(isNew));
    var film = VideoIO.Mux<ThpWriter>(streams, packets);

    Assert.Multiple(() => {
      Assert.That(film[..4], Is.EqualTo("THP\0"u8.ToArray()));
      Assert.That(_Read(film, 4), Is.EqualTo(isNew ? 0x11000u : 0x10000u), "version");
      Assert.That(_Read(film, 12), Is.EqualTo(tracks == 0 ? 0u : 42u), "most samples of a block");
      Assert.That(_Read(film, 16), Is.EqualTo(0x41F00000u), "30.0");
      Assert.That(_Read(film, 20), Is.EqualTo(3u), "frames");
      Assert.That(_Read(film, 28), Is.EqualTo((uint)(film.Length - firstFrame)), "bytes of all frames");
      Assert.That(_Read(film, 32), Is.EqualTo(48u), "component table");
      Assert.That(_Read(film, 40), Is.EqualTo((uint)firstFrame));
      Assert.That(_Read(film, 48), Is.EqualTo(tracks == 0 ? 1u : 2u));
      Assert.That(film[52..55], Is.EqualTo(new byte[] { 0, tracks == 0 ? (byte)0xFF : (byte)1, 0xFF }));
      if (isNew && tracks > 0)
        Assert.That(_Read(film, 92), Is.EqualTo((uint)tracks));
    });

    // The sizes form a ring: each frame names the next and the previous one.
    var sizes = new List<uint>();
    uint at = (uint)firstFrame, size = _Read(film, 24);
    for (var i = 0; i < 3; ++i) {
      Assert.That(size % 32, Is.Zero);
      sizes.Add(size);
      if (i == 2)
        Assert.That(_Read(film, 44), Is.EqualTo(at), "last frame");
      var next = _Read(film, (int)at);
      at += size;
      size = next;
    }
    Assert.That(at, Is.EqualTo((uint)film.Length));
    Assert.That(size, Is.EqualTo(sizes[0]), "behind the last frame comes the first");
    Assert.That(_Read(film, firstFrame + 4), Is.EqualTo(sizes[2]), "before the first frame comes the last");
    Assert.That(_Read(film, 8), Is.EqualTo(sizes.Max()));
  }

  [TestCase(false, 1, 2, false)]
  [TestCase(true, 0, 1, false)]
  [TestCase(true, 1, 1, false)]
  [TestCase(true, 2, 2, false)]
  [TestCase(false, 1, 1, true)]
  [TestCase(true, 3, 2, true)]
  [Category("Unit")]
  public void AFilmComesBackWithItsStreamsPacketsAndBytes(bool isNew, int tracks, int channels, bool littleEndian) {
    var (streams, packets) = _Film(4, tracks, ThpFilms.State(isNew, isNew ? (byte)2 : (byte)0, littleEndian), channels, littleEndian);
    var film = VideoIO.Mux<ThpWriter>(streams, packets);
    Assert.That(VideoFormatRegistry.Detect(film), Is.EqualTo(VideoFormat.Thp));

    var back = VideoFormatRegistry.ReadStreams(film);
    var read = VideoFormatRegistry.ReadPackets(film).ToList();
    Assert.That(back, Has.Count.EqualTo(1 + tracks));
    Assert.That((back[0].Width, back[0].Height, back[0].FrameRate, back[0].DeclaredFrameCount), Is.EqualTo((48, 32, new Rational(30, 1), 4L)));
    Assert.That(back[0].ContainerPrivateData.ToArray(), Is.EqualTo(streams[0].ContainerPrivateData.ToArray()));
    foreach (var track in back.Skip(1))
      Assert.That((track.Channels, track.SampleRate, track.CodecId), Is.EqualTo((channels, 32000, littleEndian ? "adpcm_thp_le" : "adpcm_thp")));
    Assert.That(read.Select(static p => p.StreamIndex), Is.EqualTo(packets.Select(static p => p.StreamIndex)));
    Assert.That(read.Select(static p => p.Data.ToArray()), Is.EqualTo(packets.Select(static p => p.Data.ToArray())));
    Assert.That(read.Where(static p => p.StreamIndex == 0).Select(static p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1, 2, 3 }));
    if (tracks > 0)
      Assert.That(read.Where(static p => p.StreamIndex == 1).Select(static p => (p.PresentationTimestamp, p.Duration)),
        Is.EqualTo(new (long?, long?)[] { (0, 42), (42, 42), (84, 42), (126, 42) }));
    Assert.That(VideoIO.Mux<ThpWriter>(back, read), Is.EqualTo(film));
  }

  /// <summary>Films state NTSC's rate as the float 29.97, which is no short fraction.</summary>
  [TestCase(0x41EFC28Fu, 15712911L, 524288L)]
  [TestCase(0x41C80000u, 25L, 1L)]
  [TestCase(0x416FC28Fu, 15712911L, 1048576L)]
  [Category("Unit")]
  public void TheFrameRateIsTheExactValueOfTheFloat(uint bits, long numerator, long denominator) {
    var film = _Muxed(2);
    BinaryPrimitives.WriteUInt32BigEndian(film.AsSpan(16), bits);
    var stream = VideoFormatRegistry.ReadStreams(film)[0];
    Assert.That(stream.FrameRate, Is.EqualTo(new Rational(numerator, denominator)));
    Assert.That(stream.TimeBase, Is.EqualTo(new Rational(denominator, numerator)));
    Assert.That(_Read(VideoIO.Mux<ThpWriter>([stream], VideoFormatRegistry.ReadPackets(film)), 16), Is.EqualTo(bits));
  }

  [Test]
  [Category("Unit")]
  public void AnAudioTrackThatEndsEarlyIsFilledUpWithEmptyBlocks() {
    var (streams, packets) = _Film(3, 1, default);
    packets.RemoveAt(packets.Count - 1);
    var last = VideoFormatRegistry.ReadPackets(VideoIO.Mux<ThpWriter>(streams, packets)).Last();
    Assert.That((last.StreamIndex, last.Duration, last.Data.Length), Is.EqualTo((1, (long?)0, 80)));
  }

  // ============================================================================================
  // MTH
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void AnMthFilmHasItsOwnHeaderAndKeepsThePadding() {
    var pictures = ThpFilms.Pictures(48, 32, 3);
    var film = VideoIO.Mux<MthWriter>([ThpFilms.Video(48, 32)], pictures);
    var size = _Read(film, 40);
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(film), Is.EqualTo(VideoFormat.Mth));
      Assert.That(film[..4], Is.EqualTo("MTHP"u8.ToArray()));
      Assert.That(Enumerable.Range(0, 2).Select(i => _Read(film, 4 + 4 * i)), Is.EqualTo(new[] { 0x80000u, 2u }));
      Assert.That(Enumerable.Range(0, 6).Select(i => _Read(film, 16 + 4 * i)), Is.EqualTo(new[] { 48u, 32u, 30u, 3u, 64u, 0u }));
      Assert.That(size % 32, Is.Zero);
      Assert.That(film[68..72], Is.EqualTo(pictures[0].Data[..4].ToArray()), "the picture behind the size of the next frame");
    });

    var streams = VideoFormatRegistry.ReadStreams(film);
    var packets = VideoFormatRegistry.ReadPackets(film).ToList();
    Assert.That(packets, Has.Count.EqualTo(3));
    Assert.That(packets[0].Data.Length, Is.EqualTo((int)size - 4));
    Assert.That(VideoIO.Mux<MthWriter>(streams, packets), Is.EqualTo(film));
    Assert.That(VideoFormatRegistry.ReadPackets(VideoIO.Mux<ThpWriter>(streams, packets)).Select(static p => p.Data.ToArray()),
      Is.EqualTo(packets.Select(static p => p.Data.ToArray())), "the same pictures as a THP film");
  }

  // ============================================================================================
  // Refusals
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void WhatTheFilesCannotHoldIsRefused() => Assert.Multiple(() => {
    var video = ThpFilms.Video(16, 16);
    Assert.That(() => ThpWriter.Create([ThpFilms.Audio(0, 1)], VideoMetadata.Empty), Throws.TypeOf<NotSupportedException>(), "no pictures");
    Assert.That(() => ThpWriter.Create([video, ThpFilms.Audio(1, 3)], VideoMetadata.Empty), Throws.TypeOf<NotSupportedException>(), "three channels");
    Assert.That(() => ThpWriter.Create([video, ThpFilms.Audio(1, 1), ThpFilms.Audio(2, 2)], VideoMetadata.Empty), Throws.TypeOf<NotSupportedException>());
    Assert.That(() => ThpWriter.Create([ThpFilms.Video(16, 16, state: ThpFilms.State(true)), ThpFilms.Audio(1, 1, littleEndian: true)], VideoMetadata.Empty),
      Throws.TypeOf<NotSupportedException>(), "two byte orders");
    Assert.That(() => ThpWriter.Create([new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MJPG"), Width = 16, Height = 16, FrameRate = new(30, 1) }], VideoMetadata.Empty),
      Throws.TypeOf<NotSupportedException>().With.Message.Contains("MJPG"));
    Assert.That(() => MthWriter.Create([ThpFilms.Video(16, 16, new(30000, 1001))], VideoMetadata.Empty), Throws.TypeOf<NotSupportedException>().With.Message.Contains("30000/1001"));
    Assert.That(() => MthWriter.Create([video, ThpFilms.Audio(1, 1)], VideoMetadata.Empty), Throws.TypeOf<NotSupportedException>().With.Message.Contains("no sound"));
    Assert.That(() => VideoIO.Mux<ThpWriter>([video], []), Throws.TypeOf<InvalidDataException>(), "no pictures");
    var (streams, packets) = _Film(1, 1, default);
    Assert.That(() => VideoIO.Mux<ThpWriter>(streams, packets.Append(packets[1])), Throws.TypeOf<InvalidDataException>(), "more blocks than pictures");
  });

  [TestCase(4, 0x00012000u)]
  [TestCase(16, 0x7FC00000u)]
  [TestCase(32, 0xFFFFFFF0u)]
  [TestCase(48, 3u)]
  [TestCase(52, 0x01000000u)]
  [TestCase(68, 0u)]
  [TestCase(80, 0u)]
  [TestCase(84, 0xFFFFFFFFu)]
  [TestCase(92, 0x7FFFFFFFu)]
  [Category("Unit")]
  public void ADamagedHeaderIsRefused(int at, uint value) {
    var (streams, packets) = _Film(2, 1, default);
    var film = VideoIO.Mux<ThpWriter>(streams, packets);
    BinaryPrimitives.WriteUInt32BigEndian(film.AsSpan(at), value);
    Assert.That(() => ThpContainer.FromBytes(film), Throws.TypeOf<InvalidDataException>().Or.TypeOf<NotSupportedException>());
  }

  [TestCase(VideoFormat.Thp)]
  [TestCase(VideoFormat.Mth)]
  [Category("Unit")]
  public void ACutFilmGivesItsWholePicturesAndThenSaysSo(VideoFormat format) {
    var pictures = ThpFilms.Pictures(48, 32, 4);
    var streams = new[] { ThpFilms.Video(48, 32) };
    var film = format == VideoFormat.Thp ? VideoIO.Mux<ThpWriter>(streams, pictures) : VideoIO.Mux<MthWriter>(streams, pictures);
    var whole = VideoFormatRegistry.ReadPackets(film).Select(static p => p.Data.ToArray()).ToList();
    var read = new List<byte[]>();
    Assert.That(() => {
      foreach (var packet in VideoFormatRegistry.ReadPackets(film[..^(whole[3].Length / 2)]))
        read.Add(packet.Data.ToArray());
    }, Throws.TypeOf<InvalidDataException>().With.Message.Contains("Truncated"));
    Assert.That(read, Is.EqualTo(whole[..3]));
  }

  [Test]
  [Category("Unit")]
  public void AFrameThatHoldsMoreThanItsSizeIsRefused() {
    var film = _Muxed(2);
    BinaryPrimitives.WriteUInt32BigEndian(film.AsSpan((int)_Read(film, 40) + 8), 0x7FFFFFF0);
    Assert.That(() => VideoFormatRegistry.ReadPackets(film).ToList(), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void OneWrongByteInTheSignatureIsNoThpFilm() {
    var film = _Muxed(1);
    film[0] ^= 1;
    Assert.That(VideoFormatRegistry.Detect(film), Is.EqualTo(VideoFormat.Unknown));
  }

  // ============================================================================================
  // Real films
  // ============================================================================================

  /// <summary>samples.ffmpeg.org/game-formats/thp and /mthp, sembiance.com/fileFormatSamples/video/gameCubeTHPVideo.</summary>
  [Test]
  [Category("Conformance")]
  [Explicit("Needs real films; point THP_SAMPLES at a directory of .thp and .mth files that are whole.")]
  public void EveryRealFilmIsWrittenAgainByteForByte() {
    var directory = Environment.GetEnvironmentVariable("THP_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive("Set THP_SAMPLES to a directory of real films.");
    var films = Directory.GetFiles(directory!).Where(static f => f.EndsWith(".thp") || f.EndsWith(".mth")).ToList();
    Assert.That(films, Is.Not.Empty);
    foreach (var path in films) {
      var film = File.ReadAllBytes(path);
      var streams = VideoFormatRegistry.ReadStreams(film);
      var packets = VideoFormatRegistry.ReadPackets(film);
      var again = path.EndsWith(".mth") ? VideoIO.Mux<MthWriter>(streams, packets) : VideoIO.Mux<ThpWriter>(streams, packets);
      Assert.That(again.AsSpan().SequenceEqual(film), Is.True, path);
    }
  }

  // ============================================================================================
  // Helpers
  // ============================================================================================

  private static uint _Read(byte[] film, int at) => BinaryPrimitives.ReadUInt32BigEndian(film.AsSpan(at));

  private static byte[] _Muxed(int count) => VideoIO.Mux<ThpWriter>([ThpFilms.Video(48, 32)], ThpFilms.Pictures(48, 32, count));

  private static (MediaStreamInfo[] Streams, List<CodedPacket> Packets) _Film(
    int count, int tracks, ReadOnlyMemory<byte> state, int channels = 2, bool littleEndian = false) {
    MediaStreamInfo[] streams = [
      ThpFilms.Video(48, 32, state: state),
      .. Enumerable.Range(1, tracks).Select(i => ThpFilms.Audio(i, channels, littleEndian)),
    ];
    var pictures = ThpFilms.Pictures(48, 32, count);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < count; ++i) {
      packets.Add(pictures[i]);
      for (var track = 1; track <= tracks; ++track)
        packets.Add(new(track, ThpFilms.Noise(i * 8 + track, channels, 3, littleEndian), IsKeyFrame: true));
    }
    return (streams, packets);
  }
}
