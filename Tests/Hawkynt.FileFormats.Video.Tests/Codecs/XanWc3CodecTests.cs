using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Codecs.Xan;
using FileFormat.Core;
using FileFormat.Wc3Mve;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

/// <summary>Pictures of Wing Commander III against worked examples of the published scheme, and what the encoder writes against FFmpeg.</summary>
[TestFixture]
public sealed class XanWc3CodecTests {

  [Test]
  [Category("Unit")]
  public void TheRegistryFindsBothDirections() => Assert.Multiple(() => {
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream(4, 3)), Is.InstanceOf<XanWc3VideoDecoder>());
    Assert.That(VideoFormatRegistry.CreateEncoder(_Stream(4, 3)), Is.InstanceOf<XanWc3VideoEncoder>());
  });

  /// <summary>Given unchanged, new and moved runs, when a picture is decoded, then each goes where the published rules put it.</summary>
  [Test]
  [Category("Unit")]
  public void RunsStayAreNewOrMove() {
    var pictures = _DecodeAll(_Stream(4, 3, Wc3MveFilms.Palette(0)), [new(0, Wc3MveFilms.Chunk("VGA ", Wc3MveFilms.FirstPicture())), new(0, Wc3MveFilms.Chunk("VGA ", Wc3MveFilms.SecondPicture()))]).ToArray();
    Assert.That(pictures[0].PixelData, Is.EqualTo(Enumerable.Range(1, 12).Select(static i => (byte)i)));
    Assert.That(pictures[1].PixelData, Is.EqualTo(Wc3MveFilms.SecondPixels));
    Assert.That((pictures[1].Format, pictures[1].PaletteCount), Is.EqualTo((PixelFormat.Indexed8, 256)));
  }

  /// <summary>Given palettes in the configuration and in packets, when a shot names one, then it holds until the next shot; 68 shows as B1, as in the published example.</summary>
  [Test]
  [Category("Unit")]
  public void ShotsChooseTheirPalette() {
    var picture = Wc3MveFilms.Chunk("VGA ", Wc3MveFilms.FirstPicture());
    byte[][] packets = [
      [.. Wc3MveFilms.Chunk("PALT", [.. Enumerable.Repeat((byte)0x68, 768)]), .. Wc3MveFilms.Chunk("SHOT", Wc3MveFilms.U32(1)), .. picture], picture,
      [.. Wc3MveFilms.Chunk("SHOT", Wc3MveFilms.U32(0)), .. picture],
    ];
    var shown = _DecodeAll(_Stream(4, 3, [.. Enumerable.Repeat((byte)0xFF, 768)]), packets.Select(static p => new CodedPacket(0, p))).Select(static p => p.Palette![0]);
    Assert.That(shown, Is.EqualTo(new byte[] { 0xB1, 0xB1, 0xFD }));
    Assert.Throws<InvalidDataException>(() => _DecodeAll(_Stream(4, 3), [new(0, packets[2])]).Count(), "no palette");
  }

  /// <summary>Given one of each packed form, when they are unpacked, then bytes and repeats follow the published scheme.</summary>
  [Test]
  [Category("Unit")]
  public void EachPackedFormIsUnpacked() {
    byte[] packed = [0xE0, 1, 2, 3, 4, 0x01, 3, 5, 0x81, 0x80, 0x00, 8, 9, 0xC0, 0, 9, 1, 0xFE, 6, 7, 99];
    byte[] plain = [1, 2, 3, 4, 5, 2, 3, 4, 8, 9, 9, 9, 9, 9, 9, 2, 3, 4, 8, 9, 9, 6, 7];
    Assert.That(XanPacking.Unpack(packed, 100), Is.EqualTo(plain));
    Assert.That(XanPacking.Unpack(packed, 15), Is.EqualTo(plain[..15]), "a full picture needs no end");
    Assert.Throws<InvalidDataException>(() => XanPacking.Unpack(packed, 14), "a repeat past the end");
    Assert.Throws<InvalidDataException>(() => XanPacking.Unpack([0x00, 0], 100), "a repeat of nothing");
    Assert.Throws<InvalidDataException>(() => XanPacking.Unpack([0xE1, 1, 2, 3], 100));
  }

  /// <summary>Given data with near, far and very far repeats, when it is packed, then it comes back, and in less room.</summary>
  [Test]
  [Category("Unit")]
  public void PackedDataComesBack() {
    var random = new Random(4);
    byte[] Noise(int length) { var data = new byte[length]; random.NextBytes(data); return data; }
    var noise = Noise(140_000);
    byte[][] all = [
      .. Enumerable.Range(0, 20).Select(static n => Enumerable.Range(0, n).Select(static i => (byte)(i % 5)).ToArray()),
      noise[..300], new byte[5000], [.. noise, .. noise[10_000..13_000], .. noise[130_000..131_500], .. noise[139_000..139_050], .. noise[139_998..]],
      [.. noise[..1000], .. noise[500..504], .. noise[..1000], .. noise[10..15]],
    ];
    foreach (var data in all)
      Assert.That(XanPacking.Unpack(XanPacking.Pack(data), data.Length + 9).AsSpan().SequenceEqual(data), Is.True, $"{data.Length} bytes");
    Assert.That(XanPacking.Pack(new byte[5000]), Has.Length.LessThan(25));
    Assert.That(XanPacking.Pack(all[^2]).Length - XanPacking.Pack(noise).Length, Is.LessThan(40), "repeats from up to 128 KiB back");
  }

  [Test]
  [Category("Unit")]
  public void DamagedPicturesAreRefused() {
    var first = Wc3MveFilms.FirstPicture();
    (string Name, byte[] Data)[] damaged = [
      ("header only", first[..8]), ("cut table", first[..10]), ("no pixels", first[..^1]),
      ("codes end early", Wc3MveFilms.Picture([0, 9], [11], [], [0, .. new byte[12]])),
      ("run past the end", Wc3MveFilms.Picture([0, 9], [13], [], [0, .. new byte[13]])),
      ("length missing", Wc3MveFilms.Picture([0, 11], [], [], [])),
      ("moved from above", Wc3MveFilms.Picture([19], [12], [0x0F], [])),
      ("moved from the right", Wc3MveFilms.Picture([19], [12], [0x40], [])),
      ("moved from past the end", Wc3MveFilms.Picture([19], [12], [0x10], [])),
      ("part behind the end", [8, 0, 255, 0, 0, 0, 0, 0, .. first[8..]]),
    ];
    foreach (var (name, data) in damaged) {
      var decoder = XanWc3VideoDecoder.Create(_Stream(4, 3, Wc3MveFilms.Palette(0)));
      decoder.TryDecode(new(0, Wc3MveFilms.Chunk("VGA ", first)), out _);
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Wc3MveFilms.Chunk("VGA ", data)), out _), name);
    }

    var fresh = XanWc3VideoDecoder.Create(_Stream(4, 3, Wc3MveFilms.Palette(0)));
    Assert.Throws<InvalidDataException>(() => fresh.TryDecode(new(0, Wc3MveFilms.Chunk("VGA ", Wc3MveFilms.SecondPicture())), out _), "nothing to repeat yet");
    Assert.Throws<InvalidDataException>(() => fresh.TryDecode(new(0, Wc3MveFilms.Chunk("AUDI", new byte[4])), out _));
    Assert.That(fresh.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    Assert.Throws<InvalidDataException>(() => XanWc3VideoDecoder.Create(_Stream(4, 3, new byte[767])));
    Assert.Throws<NotSupportedException>(() => XanWc3VideoDecoder.Create(_Stream(1, 1)));
    Assert.Throws<NotSupportedException>(() => XanWc3VideoDecoder.Create(_Stream(65536, 65536)));
  }

  /// <summary>Given indexed pictures in the colours the format has, when they are encoded, then indices and colours come back, in every size.</summary>
  [TestCase(2, 1)]
  [TestCase(1, 7)]
  [TestCase(5, 3)]
  [TestCase(33, 47)]
  [TestCase(320, 165)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void IndexedPicturesComeBack(int width, int height) {
    var pictures = Enumerable.Range(0, width > 320 ? 3 : 6).Select(i => _Moving(width, height, i)).ToArray();
    var (stream, packets) = _Encode(_Stream(width, height), pictures);
    var shown = _DecodeAll(stream, packets).ToArray();
    for (var i = 0; i < pictures.Length; ++i) {
      Assert.That(shown[i].PixelData.AsSpan().SequenceEqual(pictures[i].PixelData), Is.True, $"picture {i}");
      Assert.That(shown[i].Palette, Is.EqualTo(pictures[i].Palette));
    }

    Assert.That(packets.Select(static p => p.IsKeyFrame), Is.EqualTo(pictures.Select(static (_, i) => i == 0)));
    Assert.That(stream.CodecPrivateData.Length, Is.EqualTo(768));
    if (width >= 320)
      Assert.That(packets[1].Data.Length, Is.LessThan(packets[0].Data.Length / 4), "moved pixels are not sent again");
  }

  /// <summary>Given true colour, when pictures bring a few more colours, then the palette takes them up; given a wholly other picture, then a shot begins.</summary>
  [Test]
  [Category("Unit")]
  public void PalettesGrowUntilAShotIsNeeded() {
    static RawImage Colors(int first, int count) => _Rgb(16, 16, i => (XanPalette.Closest((byte)(first + i % count)), 0, XanPalette.Closest((byte)(i % count))));
    RawImage[] pictures = [Colors(0, 100), Colors(20, 90), Colors(150, 100), Colors(0, 100), Colors(20, 90)];
    var (stream, packets) = _Encode(_Stream(16, 16), pictures);
    Assert.That(packets.Select(static p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, true, false, true }));
    Assert.That(stream.CodecPrivateData.Length, Is.EqualTo(2 * 768), "the last picture returns to the first palette");
    Assert.That(_DecodeAll(stream, packets).Select(static p => p.ToRgb24()), Is.EqualTo(pictures.Select(static p => p.ToRgb24())));
  }

  /// <summary>Given an indexed picture that uses a black index behind the colours of a growing palette, when it grows on, then that index stays black.</summary>
  [Test]
  [Category("Unit")]
  public void AGrowingPaletteKeepsTheIndicesInUse() {
    static RawImage Green(int first) => _Rgb(4, 3, i => (0, XanPalette.Closest((byte)(first + 5 * i)), 0));
    var indexed = new RawImage { Width = 4, Height = 3, Format = PixelFormat.Indexed8, PixelData = [.. Enumerable.Repeat((byte)20, 12)], Palette = new byte[768], PaletteCount = 256 };
    RawImage[] pictures = [Green(0), indexed, Green(70), Green(130)];
    var (stream, packets) = _Encode(_Stream(4, 3), pictures);
    Assert.That(_DecodeAll(stream, packets).Select(static p => p.ToRgb24()), Is.EqualTo(pictures.Select(static p => p.ToRgb24())));
  }

  /// <summary>Given more pictures with colours of their own than a film has palettes, when they are encoded, then the later ones get the closest of them.</summary>
  [Test]
  [Category("Unit")]
  public void AFilmHasAtMost256Palettes() {
    var random = new Random(9);
    var pictures = Enumerable.Range(0, 262).Select(_ => _Rgb(16, 16, _ => ((byte)random.Next(254), (byte)random.Next(254), (byte)random.Next(254)))).ToArray();
    var (stream, packets) = _Encode(_Stream(16, 16), pictures);
    Assert.That(stream.CodecPrivateData.Length, Is.EqualTo(256 * 768));
    var shown = _DecodeAll(stream, packets).ToArray();
    int Farthest(int i) => shown[i].ToRgb24().Zip(pictures[i].PixelData, static (a, b) => Math.Abs(a - b)).Max();
    Assert.That(Enumerable.Range(0, 256).Max(Farthest), Is.LessThanOrEqualTo(2), "components go to the closest there is");
    Assert.That(shown[^1].ToRgb24().Zip(pictures[^1].PixelData, static (a, b) => Math.Abs(a - b)).Average(), Is.LessThan(40));
  }

  [Test]
  [Category("Unit")]
  public void WhatCannotBeEncodedIsRefused() {
    Assert.Throws<NotSupportedException>(() => XanWc3VideoEncoder.Create(_Stream(0, 4)));
    Assert.Throws<InvalidDataException>(() => _Encode(_Stream(4, 4), _Moving(4, 3, 0)));
    var clear = new RawImage { Width = 4, Height = 3, Format = PixelFormat.Bgra32, PixelData = new byte[48] };
    Assert.Throws<NotSupportedException>(() => _Encode(_Stream(4, 3), clear));
    var faint = new RawImage { Width = 4, Height = 3, Format = PixelFormat.Indexed8, PixelData = new byte[12], Palette = new byte[3], PaletteCount = 1, AlphaTable = [0] };
    Assert.Throws<NotSupportedException>(() => _Encode(_Stream(4, 3), faint));
    var outside = new RawImage { Width = 4, Height = 3, Format = PixelFormat.Indexed8, PixelData = [.. Enumerable.Repeat((byte)2, 12)], Palette = new byte[6], PaletteCount = 2 };
    Assert.Throws<InvalidDataException>(() => _Encode(_Stream(4, 3), outside));
  }

  /// <summary>Given films written here, when FFmpeg reads them, then it shows the same pictures at the same times and plays the same sound.</summary>
  [TestCase(320, 165, true)]
  [TestCase(64, 48, false)]
  [TestCase(1, 7, true)]
  [TestCase(5, 1, false)]
  [Category("ExternalTool")]
  public void FFmpegShowsAndPlaysTheSame(int width, int height, bool isSounding) {
    FFmpegOracle.RequireAvailable();
    var pictures = Enumerable.Range(0, 8).Select(i => i < 6 ? _Moving(width, height, i) : _Rgb(width, height, p => ((byte)(p + 7 * i), (byte)(p / 3), (byte)(i * 9)))).ToArray();
    var (stream, packets) = _Encode(_Stream(width, height), pictures);
    var shown = _DecodeAll(stream, packets).SelectMany(static p => p.ToRgb24()).ToArray();
    MediaStreamInfo[] streams = [stream];
    var sound = new byte[2940 * pictures.Length];
    if (isSounding) {
      new Random(2).NextBytes(sound);
      streams = [stream, new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1), SampleRate = 22050, Channels = 1, TimeBase = new(1, 22050) },
        new() { Index = 2, Kind = MediaStreamKind.Subtitle, Codec = CodecTag.FromCharacters("TEXT"), TimeBase = new(1, 15) }];
      packets.Add(new(1, sound, 0));
      packets.Add(new(2, Wc3MveFilms.Text("Colonel"), 3));
    }

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".mve");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<Wc3MveWriter>(streams, packets));
      var pixels = Wc3MveFilms.AskFFmpeg(path, "-map", "0:v:0", "-fps_mode", "passthrough", "-pix_fmt", "rgb24", "-f", "rawvideo");
      Assert.That(pixels.AsSpan().SequenceEqual(shown), Is.True, $"{pixels.Length} bytes of {shown.Length}");
      Assert.That(Wc3MveFilms.AskFFmpeg(path, "-map", "0:a:0", "-f", "s16le").AsSpan().SequenceEqual(sound), Is.True);
      var times = System.Text.Encoding.ASCII.GetString(Wc3MveFilms.AskFFmpeg(path, "-map", "0:v:0", "-fps_mode", "passthrough", "-f", "framemd5"))
        .Split('\n').Where(static l => l.Length > 0 && l[0] != '#').Select(static l => long.Parse(l.Split(',')[2])).ToArray();
      Assert.That(times, Is.EqualTo(Enumerable.Range(0, 8).Select(static i => (long)i)));
    } finally {
      File.Delete(path);
    }
  }

  private static MediaStreamInfo _Stream(int width, int height, byte[]? palettes = null) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = XanWc3VideoEncoder.Codec, CodecId = "xan_wc3", Width = width, Height = height,
    TimeBase = new(1, 15), FrameRate = new(15, 1), CodecPrivateData = palettes ?? [],
  };

  /// <summary>A texture that moves two to the left and one down with each picture, with a square in it that stays.</summary>
  private static RawImage _Moving(int width, int height, int time) => new() {
    Width = width, Height = height, Format = PixelFormat.Indexed8, PaletteCount = 256, Palette = XanPalette.Show(Wc3MveFilms.Palette(0)),
    PixelData = [.. Enumerable.Range(0, width * height).Select(i => {
      var (x, y) = (i % width, i / width);
      if (x < width / 3 && y < height / 3)
        return (byte)17;
      (x, y) = (x + 2 * time, y - time + 100);
      return (byte)((x * x + 31 * y + x * y / 3 >> 2) % 251);
    })],
  };

  private static RawImage _Rgb(int width, int height, Func<int, (byte, byte, byte)> color) => new() {
    Width = width, Height = height, Format = PixelFormat.Rgb24,
    PixelData = [.. Enumerable.Range(0, width * height).SelectMany(i => { var (r, g, b) = color(i); return new[] { r, g, b }; })],
  };

  private static IEnumerable<RawImage> _DecodeAll(MediaStreamInfo stream, IEnumerable<CodedPacket> packets) {
    var decoder = XanWc3VideoDecoder.Create(stream);
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      yield return picture;
    }
  }

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(MediaStreamInfo stream, params RawImage[] pictures) {
    var encoder = XanWc3VideoEncoder.Create(stream);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < pictures.Length; ++i) {
      Assert.That(encoder.TryEncode(pictures[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    return (encoder.DescribeStream(), packets);
  }
}
