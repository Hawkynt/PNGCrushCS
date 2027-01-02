using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.TiertexSeq;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

/// <summary>Tiertex SEQ pictures against worked examples of the published scheme, and what the encoder writes against FFmpeg.</summary>
[TestFixture]
public sealed class TiertexSeqCodecTests {

  private const int _WIDTH = 256, _HEIGHT = 128;

  [Test]
  [Category("Unit")]
  public void TheRegistryFindsBothDirections() => Assert.Multiple(() => {
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream()), Is.InstanceOf<TiertexSeqVideoDecoder>());
    Assert.That(VideoFormatRegistry.CreateEncoder(_Stream()), Is.InstanceOf<TiertexSeqVideoEncoder>());
  });

  /// <summary>Given 64 colours as they are, when the second block is drawn, then it starts at column 8 and its neighbours stay.</summary>
  [Test]
  [Category("Unit")]
  public void ARawBlockIsDrawnInItsPlace() {
    var block = Enumerable.Range(1, 64).Select(static i => (byte)i).ToArray();
    var pixels = _Decode(0b1000, block).PixelData;
    Assert.Multiple(() => {
      Assert.That(_Block(pixels, 1), Is.EqualTo(block));
      Assert.That(_Block(pixels, 0), Is.All.Zero);
      Assert.That(pixels.Count(static p => p != 0), Is.EqualTo(64));
    });
  }

  /// <summary>Given a colour table, when a block is drawn, then indices are as wide as the table needs and start at the lowest bit.</summary>
  [TestCase(1, 1)]
  [TestCase(2, 1)]
  [TestCase(3, 2)]
  [TestCase(4, 2)]
  [TestCase(5, 3)]
  [TestCase(8, 3)]
  [TestCase(9, 4)]
  [TestCase(16, 4)]
  [TestCase(17, 5)]
  [Category("Unit")]
  public void ATableBlockUsesTheFewestBits(int colors, int bits) {
    var coded = new byte[1 + colors + 8 * bits];
    coded[0] = (byte)colors;
    for (var i = 0; i < colors; ++i)
      coded[1 + i] = (byte)(100 + i);
    for (var i = 0; i < 64; ++i)
      for (var b = 0; b < bits; ++b)
        if ((i % colors >> b & 1) != 0)
          coded[1 + colors + (i * bits + b) / 8] |= (byte)(1 << (i * bits + b) % 8);

    Assert.That(_Block(_Decode(1, coded).PixelData, 0), Is.EqualTo(Enumerable.Range(0, 64).Select(i => (byte)(100 + i % colors))));
  }

  /// <summary>Given runs, when a block is drawn, then they go along rows after 129 and down columns after 130.</summary>
  [TestCase(129)]
  [TestCase(130)]
  [Category("Unit")]
  public void RunsGoByRowsOrColumns(int kind) {
    // 3 colours as they are, 7 runs of -8, one of -5: nine codes, the last byte filled up with a zero.
    byte[] coded = [(byte)kind, 0x83, 0x88, 0x88, 0x88, 0x0B, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
    var expected = new List<byte> { 1, 2, 3 };
    for (var i = 0; i < 7; ++i)
      expected.AddRange(Enumerable.Repeat((byte)(4 + i), 8));
    expected.AddRange(Enumerable.Repeat((byte)11, 5));
    var block = _Block(_Decode(1, coded).PixelData, 0);
    Assert.That(Enumerable.Range(0, 64).Select(i => block[kind == 129 ? i : i % 8 * 8 + i / 8]), Is.EqualTo(expected));
  }

  /// <summary>Given pairs of position and colour, when a block is drawn, then only those pixels change, over the picture before.</summary>
  [Test]
  [Category("Unit")]
  public void SinglePixelsChangeOverThePictureBefore() {
    var decoder = TiertexSeqVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Packet(2, Enumerable.Repeat((byte)7, 64).ToArray())), out _), Is.True);
    Assert.That(decoder.TryDecode(new(0, _Packet(3, [0x0A, 1, 0xBF, 2])), out var picture), Is.True);
    var block = _Block(picture.PixelData, 0);
    Assert.That((block[10], block[63], block.Count(static p => p == 7)), Is.EqualTo(((byte)1, (byte)2, 62)));
  }

  /// <summary>Given a palette alone, when it is decoded, then the picture stays and its six-bit colours repeat their high bits.</summary>
  [Test]
  [Category("Unit")]
  public void APaletteAloneRecolorsThePicture() {
    var decoder = TiertexSeqVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Packet(2, Enumerable.Repeat((byte)1, 64).ToArray())), out var before), Is.True);
    var packet = new byte[769];
    packet[0] = 1;
    (packet[4], packet[5], packet[6]) = (63, 1, 32);
    Assert.That(decoder.TryDecode(new(0, packet), out var after), Is.True);
    Assert.That(after.Palette![3..6], Is.EqualTo(new byte[] { 255, 4, 130 }));
    Assert.That(before.Palette![3..6], Is.EqualTo(new byte[3]), "an earlier picture keeps its palette");
    Assert.That(after.PixelData, Is.EqualTo(before.PixelData));
  }

  [TestCase(1, new byte[0], TestName = "MethodWithoutData")]
  [TestCase(1, new byte[] { 0, 1 }, TestName = "TableWithoutColours")]
  [TestCase(1, new byte[] { 2, 1, 2, 0 }, TestName = "IndicesMissing")]
  [TestCase(1, new byte[] { 3, 1, 2, 3, 255, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, TestName = "IndexPastTheTable")]
  [TestCase(1, new byte[] { 129, 0x88, 0x88 }, TestName = "RunsMissing")]
  [TestCase(1, new byte[] { 129, 0x88, 0x88, 0x88, 0x88, 1 }, TestName = "RunColoursMissing")]
  [TestCase(1, new byte[] { 131, 0, 0 }, TestName = "UnknownRuns")]
  [TestCase(2, new byte[] { 1, 2, 3 }, TestName = "RawBlockCut")]
  [TestCase(3, new byte[] { 1, 2, 3 }, TestName = "PixelsWithoutEnd")]
  [Category("Unit")]
  public void DamagedPicturesAreRefusedAndLeaveThePictureBefore(int methods, byte[] coded) {
    var decoder = TiertexSeqVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(methods, coded)), out _));
    Assert.That(decoder.TryDecode(new(0, _Packet(0, [])), out var picture), Is.True);
    Assert.That(picture.PixelData, Is.All.Zero);
  }

  [Test]
  [Category("Unit")]
  public void DamagedPacketsAndOtherSizesAreRefused() {
    var decoder = TiertexSeqVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0 }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 8 }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 1, 2, 3 }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 2, 2, 3 }), out _));
    Assert.Throws<NotSupportedException>(() => TiertexSeqVideoDecoder.Create(_Stream(320, 200)));
    Assert.Throws<NotSupportedException>(() => TiertexSeqVideoEncoder.Create(_Stream(320, 200)));
    Assert.Throws<InvalidDataException>(() => TiertexSeqVideoEncoder.Create(_Stream()).TryEncode(ViewlessPicture(64, 48), 0, out _));
    static RawImage ViewlessPicture(int width, int height) => new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = new byte[width * height * 3] };
  }

  /// <summary>Given one block of each kind, when it is encoded, then the shortest method is chosen and the indices come back.</summary>
  [TestCase("flat", 1 + 1 + 8)]
  [TestCase("rows", 1 + 4 + 8)]
  [TestCase("columns", 1 + 4 + 8)]
  [TestCase("two", 1 + 2 + 8)]
  [TestCase("noise", 64)]
  [TestCase("pixel", 2)]
  [TestCase("same", 0)]
  [Category("Unit")]
  public void TheShortestMethodIsChosen(string kind, int bytes) {
    byte Color(int x, int y) => kind switch {
      "flat" => 9,
      "rows" => (byte)(y * 20 + 1),
      "columns" => (byte)(x * 20 + 1),
      "two" => (byte)(1 + (x * y + x & 1)),
      "noise" => (byte)(y * 8 + x + 1),
      "pixel" => (byte)(x == 3 && y == 4 ? 1 : 0),
      _ => 0,
    };
    var picture = _Indexed((x, y) => x < 8 && y < 8 ? Color(x, y) : 0);
    var (_, packets) = _Encode(_Stream(), picture);
    Assert.That(packets[0].Data.Length, Is.EqualTo(769 + 128 + bytes));
    Assert.That(_DecodeAll(packets).Single().PixelData, Is.EqualTo(picture.PixelData));
  }

  /// <summary>Given pictures the chunks can bring, when they are encoded, then indices and six-bit colours come back exactly.</summary>
  [Test]
  [Category("Unit")]
  public void PicturesThatFitComeBackExactly() {
    var pictures = Enumerable.Range(0, 8).Select(static i => _Indexed((x, y) => x / 16 == i ? x * y : x / 8 + y / 8 * 3, i)).ToArray();
    var (_, packets) = _Encode(_Stream(), pictures);
    var shown = _DecodeAll(packets).ToArray();
    Assert.That(shown.Select(static p => p.PixelData), Is.EqualTo(pictures.Select(static p => p.PixelData)));
    Assert.That(shown.Select(static p => p.ToRgb24()), Is.EqualTo(pictures.Select(static p => p.ToRgb24())));
    Assert.That(packets.Skip(1).Select(static p => p.IsKeyFrame), Is.All.False);
  }

  /// <summary>Given pictures, when they are encoded, then the first and every wholly new one can be decoded without those before.</summary>
  [Test]
  [Category("Unit")]
  public void APictureWithoutUnchangedBlocksIsAKeyPicture() {
    var (_, packets) = _Encode(_Stream(), _Indexed(static (_, _) => 0), _Indexed(static (x, y) => 1 + (x + y) % 200), _Indexed(static (x, y) => x == 0 ? y : 1 + (x + y) % 200));
    Assert.That(packets.Select(static p => p.IsKeyFrame), Is.EqualTo(new[] { true, true, false }));
    var decoder = TiertexSeqVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(packets[1], out var picture), Is.True);
    Assert.That(picture.PixelData, Is.EqualTo(_Indexed(static (x, y) => 1 + (x + y) % 200).PixelData));
  }

  /// <summary>Given moving true colour noise at the full rate, when it is encoded, then it loses detail, stays recognisable and can be written as a film.</summary>
  [TestCase(1)]
  [TestCase(3)]
  [Category("Unit")]
  public void PicturesThatDoNotFitLoseDetailButNeverTheFilm(int chunks) {
    var random = new Random(4);
    var pictures = Enumerable.Range(0, 60).Select(i => _TrueColor((x, y) => {
      var n = random.Next(24);
      return ((byte)(128 + 100 * Math.Sin((x + i * 5) * 0.03) + n), (byte)(y + n), (byte)(128 + 80 * Math.Cos((y - i * 3) * 0.05) + n));
    })).ToArray();
    var (stream, packets) = _Encode(_Stream(timeBase: new(chunks, 25)), pictures);
    var film = VideoIO.Mux<TiertexSeqWriter>([stream], packets);
    var shown = _DecodeAll(TiertexSeqContainer.ReadPackets(TiertexSeqContainer.FromBytes(film), 0)).ToArray();
    var errors = shown.Zip(pictures, static (a, b) => _MeanError(a.ToRgb24(), b.PixelData)).ToArray();
    Assert.That(shown, Has.Length.EqualTo(60));
    Assert.That(errors.Max(), Is.LessThan(25), string.Join(' ', errors.Select(static e => e.ToString("0.0"))));
  }

  /// <summary>Given films of many tiny and a few big pictures, when they are written, then the encoder's reserve always suffices.</summary>
  [Test]
  [Category("Unit")]
  public void WhatTheEncoderAllowsTheWriterCanPlace() {
    var random = new Random(9);
    for (var film = 0; film < 4; ++film) {
      var (at, state, pictures, times) = (0L, 0, new List<RawImage>(), new List<long>());
      for (var i = 0; i < 90; ++i) {
        state = random.Next(film + 2) == 0 ? random.Next(1, 1 << 20) : state;
        var (seed, big) = (state, state % 2 == 0);
        pictures.Add(_Indexed((x, y) => big ? (x * 7919 + y * 104729 + seed) * 2654435761L >> 13 & 255 : x / 64 + seed % 7));
        times.Add(at);
        at += random.Next(8) == 0 ? random.Next(1, 40) : 1;
      }

      var encoder = TiertexSeqVideoEncoder.Create(_Stream());
      var packets = pictures.Zip(times, (p, t) => encoder.TryEncode(p, t, out var packet) ? packet : throw new AssertionException("no packet")).ToArray();
      Assert.DoesNotThrow(() => VideoIO.Mux<TiertexSeqWriter>([encoder.DescribeStream()], packets), $"film {film}");
    }
  }

  /// <summary>Given films written here, when FFmpeg reads them, then it shows the same pictures and plays the same sound.</summary>
  [TestCase(false, 10)]
  [TestCase(true, 25)]
  [Category("ExternalTool")]
  public void FFmpegShowsAndPlaysTheSame(bool isSounding, int rate) {
    FFmpegOracle.RequireAvailable();
    var pictures = Enumerable.Range(0, 30).Select(i => _TrueColor((x, y) => ((byte)(x + i * 4), (byte)(y * 2), (byte)((x / 8 ^ y / 8) * 8 + i)))).ToArray();
    var (stream, packets) = _Encode(_Stream(timeBase: new(1, rate)), pictures);
    var expected = _DecodeAll(packets).SelectMany(static p => p.ToRgb24()).ToArray();
    MediaStreamInfo[] streams = [stream];
    var sound = Enumerable.Range(0, 30 * 882).Select(static t => (short)(12000 * Math.Sin(t * 0.05))).ToArray();
    if (isSounding) {
      streams = [stream, new() { Index = 1, Kind = MediaStreamKind.Audio, CodecId = "pcm_s16le", SampleRate = 22050, Channels = 1, BitsPerSample = 16, TimeBase = new(1, 22050) }];
      packets.Add(new(1, sound.SelectMany(BitConverter.GetBytes).ToArray(), 0, 0, sound.Length, true));
    }

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".seq");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<TiertexSeqWriter>(streams, packets));
      var pixels = TiertexSeqFilms.Ask(path, "-map", "0:v:0", "-fps_mode", "passthrough", "-pix_fmt", "rgb24", "-f", "rawvideo");
      Assert.That(pixels.AsSpan().SequenceEqual(expected), Is.True);
      Assert.That(TiertexSeqFilms.PlayWithFFmpeg(path), Is.EqualTo(isSounding ? sound : new short[75 * 882]));
    } finally {
      File.Delete(path);
    }
  }

  private static double _MeanError(byte[] shown, byte[] wanted) {
    var sum = 0L;
    for (var i = 0; i < wanted.Length; ++i)
      sum += Math.Abs(shown[i] - wanted[i]);
    return (double)sum / wanted.Length;
  }

  private static MediaStreamInfo _Stream(int width = _WIDTH, int height = _HEIGHT, Rational? timeBase = null) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = TiertexSeqVideoEncoder.Codec, CodecId = "tiertexseqvideo", Width = width, Height = height,
    TimeBase = timeBase ?? new(1, 25),
  };

  /// <summary>A picture packet without palette; <paramref name="methods"/> are those of the first four blocks.</summary>
  private static byte[] _Packet(int methods, byte[] coded) => [2, (byte)methods, .. new byte[127], .. coded];

  private static RawImage _Decode(int methods, byte[] coded) => _DecodeAll([new(0, _Packet(methods, coded))]).Single();

  private static byte[] _Block(byte[] pixels, int column) => [.. Enumerable.Range(0, 64).Select(i => pixels[i / 8 * _WIDTH + column * 8 + i % 8])];

  /// <summary>A picture in six-bit colours, whose palette changes with <paramref name="shift"/>.</summary>
  private static RawImage _Indexed(Func<int, int, long> index, int shift = 0) => new() {
    Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Indexed8, PaletteCount = 256,
    Palette = [.. Enumerable.Range(0, 256).SelectMany(i => new[] { ChannelScaling.Expand6(i & 63), ChannelScaling.Expand6((i >> 2) ^ shift & 63), ChannelScaling.Expand6(63 - (i & 63)) })],
    PixelData = [.. Enumerable.Range(0, _WIDTH * _HEIGHT).Select(i => (byte)index(i % _WIDTH, i / _WIDTH))],
  };

  private static RawImage _TrueColor(Func<int, int, (byte R, byte G, byte B)> color) {
    var pixels = new byte[_WIDTH * _HEIGHT * 3];
    for (var i = 0; i < _WIDTH * _HEIGHT; ++i)
      (pixels[3 * i], pixels[3 * i + 1], pixels[3 * i + 2]) = color(i % _WIDTH, i / _WIDTH);
    return new() { Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  private static IEnumerable<RawImage> _DecodeAll(IEnumerable<CodedPacket> packets) {
    var decoder = TiertexSeqVideoDecoder.Create(_Stream());
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      yield return picture;
    }
  }

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(MediaStreamInfo stream, params RawImage[] pictures) {
    var encoder = TiertexSeqVideoEncoder.Create(stream);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < pictures.Length; ++i) {
      Assert.That(encoder.TryEncode(pictures[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    return (encoder.DescribeStream(), packets);
  }
}
