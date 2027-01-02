using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Yop;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

/// <summary>YOP pictures and sound against worked examples of the published scheme, and what the encoder writes against FFmpeg.</summary>
[TestFixture]
public sealed class YopCodecTests {

  private static readonly byte[] _TWO_COLOURS = [2, 16, 136, 0, 0, 0, 0, 4];
  private static readonly byte[] _HEADER = [0, 0, 0, 0, 63, 0, 1, 2, 3, 4];

  [Test]
  [Category("Unit")]
  public void TheRegistryFindsBothDirections() => Assert.Multiple(() => {
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream(4, 4, _TWO_COLOURS)), Is.InstanceOf<YopVideoDecoder>());
    Assert.That(VideoFormatRegistry.CreateEncoder(_Stream(4, 4, [])), Is.InstanceOf<YopVideoEncoder>());
  });

  /// <summary>Given each of the 15 patterns, when a block is drawn, then its colours go where the published table puts them, and the encoder picks that pattern.</summary>
  [TestCase(0, "abcd")]
  [TestCase(1, "abca")]
  [TestCase(2, "abcb")]
  [TestCase(3, "abcc")]
  [TestCase(4, "abac")]
  [TestCase(5, "abaa")]
  [TestCase(6, "abab")]
  [TestCase(7, "abbc")]
  [TestCase(8, "aabc")]
  [TestCase(9, "aaba")]
  [TestCase(10, "abba")]
  [TestCase(11, "aabb")]
  [TestCase(12, "aaab")]
  [TestCase(13, "aaaa")]
  [TestCase(14, "abbb")]
  [Category("Unit")]
  public void EachPatternDrawsItsBlock(int tag, string pixels) {
    byte[] coded = [(byte)(tag << 4), .. "abcd"u8[..(pixels.Max() - 'a' + 1)]];
    var picture = _Decode(2, 2, coded);
    Assert.That(picture.PixelData, Is.EqualTo(pixels.Select(static c => (byte)c)));
    Assert.That(_EncodeKeeping(picture)[10..], Is.EqualTo(coded));
  }

  /// <summary>Given each copy, when a block is drawn, then it repeats the block at the published distance.</summary>
  [TestCase(0, -4, -4)]
  [TestCase(1, -2, -4)]
  [TestCase(2, 0, -4)]
  [TestCase(3, 2, -4)]
  [TestCase(4, -4, -2)]
  [TestCase(5, -4, 0)]
  [TestCase(6, -3, -3)]
  [TestCase(7, -1, -3)]
  [TestCase(8, 1, -3)]
  [TestCase(9, 3, -3)]
  [TestCase(10, -3, -1)]
  [TestCase(11, -2, -2)]
  [TestCase(12, 0, -2)]
  [TestCase(13, 2, -2)]
  [TestCase(14, 4, -2)]
  [TestCase(15, -2, 0)]
  [Category("Unit")]
  public void EachCopyRepeatsItsBlock(int source, int dx, int dy) {
    // 12x6 pixels: 14 blocks of four colours each, then the copy at 4,4 and three more of one colour.
    var coded = new List<byte>();
    byte color = 20;
    for (var i = 0; i < 14; i += 2) {
      coded.Add(0);
      for (var k = 0; k < 8; ++k)
        coded.Add(color++);
    }

    coded.Add((byte)(0xF0 | source));
    coded.AddRange([0xDD, 1, 2, 0xD0, 3]);
    var pixels = _Decode(12, 6, [.. coded]).PixelData;
    byte At(int x, int y) => pixels[y * 12 + x];
    Assert.That(new[] { At(4, 4), At(5, 4), At(4, 5), At(5, 5) },
      Is.EqualTo(new[] { At(4 + dx, 4 + dy), At(5 + dx, 4 + dy), At(4 + dx, 5 + dy), At(5 + dx, 5 + dy) }));
    Assert.That(At(4, 4), Is.Not.Zero);
  }

  /// <summary>Given tags and colours in turn, when a picture is drawn, then the second tag is the low half of the first one's byte.</summary>
  [Test]
  [Category("Unit")]
  public void TagsShareABytePastTheColoursBetweenThem() {
    // Tag D with colour 7, tag F whose copy 15 is the high half of the next byte, tag C with colours 8 and 9.
    var picture = _Decode(6, 2, [0xDF, 7, 0xFC, 8, 9]);
    Assert.That(picture.PixelData, Is.EqualTo(new byte[] { 7, 7, 7, 7, 8, 8, 7, 7, 7, 7, 8, 9 }));
  }

  /// <summary>Given even and odd pictures, when they are decoded, then each fills its own range with six-bit colours and the other range stays.</summary>
  [Test]
  [Category("Unit")]
  public void EvenAndOddPicturesSetTheirOwnColours() {
    var decoder = YopVideoDecoder.Create(_Stream(2, 2, _TWO_COLOURS));
    Assert.That(decoder.TryDecode(new(0, (byte[])[.. _HEADER, 0xD0, 16]), out var even), Is.True);
    byte[] oddHeader = [1, 0, 0, 0, 32, 32, 32, 0, 0, 0];
    Assert.That(decoder.TryDecode(new(0, (byte[])[.. oddHeader, 0xD0, 136]), out var odd), Is.True);
    Assert.Multiple(() => {
      Assert.That(even.Palette![(16 * 3)..(18 * 3)], Is.EqualTo(new byte[] { 255, 0, 4, 8, 12, 16 }));
      Assert.That(even.Palette![(136 * 3)..(137 * 3)], Is.EqualTo(new byte[3]), "an earlier picture keeps its palette");
      Assert.That(odd.Palette![(16 * 3)..(18 * 3)], Is.EqualTo(new byte[] { 255, 0, 4, 8, 12, 16 }));
      Assert.That(odd.Palette![(136 * 3)..(137 * 3)], Is.EqualTo(new byte[] { 130, 130, 130 }));
      Assert.That((odd.Format, odd.PaletteCount), Is.EqualTo((PixelFormat.Indexed8, 256)));
    });
  }

  [TestCase(new byte[] { 0x00, 1, 2, 3 }, TestName = "ColoursMissing")]
  [TestCase(new byte[0], TestName = "NoPicture")]
  [TestCase(new byte[] { 0xFF }, TestName = "CopyFromOutside")]
  [Category("Unit")]
  public void DamagedPicturesAreRefused(byte[] coded)
    => Assert.Throws<InvalidDataException>(() => _Decode(2, 2, coded));

  [Test]
  [Category("Unit")]
  public void DamagedPacketsAndStreamsAreRefused() {
    Assert.Throws<InvalidDataException>(() => YopVideoDecoder.Create(_Stream(2, 2, [2, 16])));
    Assert.Throws<InvalidDataException>(() => YopVideoDecoder.Create(_Stream(2, 2, [200, 1, 57])));
    Assert.Throws<NotSupportedException>(() => YopVideoDecoder.Create(_Stream(3, 2, _TWO_COLOURS)));
    var decoder = YopVideoDecoder.Create(_Stream(2, 2, _TWO_COLOURS));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _HEADER[..9]), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, (byte[])[2, .. _HEADER[1..], 0xD0, 16]), out _));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    Assert.Throws<InvalidDataException>(() => YopVideoDecoder.Create(_Stream(65534, 65534, _TWO_COLOURS)).TryDecode(new(0, (byte[])[.. _HEADER, 1]), out _));
  }

  /// <summary>Given up to 255 colours of six bits, when pictures are encoded, then none changes; given more, the closest are chosen.</summary>
  [Test]
  [Category("Unit")]
  public void PicturesOfUpTo255SixBitColoursComeBack() {
    var exact = Enumerable.Range(0, 4).Select(i => _Picture(64, 48, (x, y) => (x * (i + 1) + y * 3) % 255, i * 7)).ToArray();
    var (stream, packets) = _Encode(_Stream(64, 48, []), exact);
    Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(new byte[] { 255, 1, 1, 0, 0, 0, 0, 4 }));
    Assert.That(packets.Select(static p => p.Data.Span[0]), Is.EqualTo(new byte[] { 0, 1, 0, 1 }));
    Assert.That(_DecodeAll(stream, packets).Select(static p => p.ToRgb24()), Is.EqualTo(exact.Select(static p => p.ToRgb24())));

    var many = new RawImage { Width = 64, Height = 64, Format = PixelFormat.Rgb24, PixelData = [.. Enumerable.Range(0, 4096).SelectMany(static i => new[] { (byte)(i % 64 * 4), (byte)(i / 64 * 4), (byte)128 })] };
    var (manyStream, manyPackets) = _Encode(_Stream(64, 64, []), many);
    var shown = _DecodeAll(manyStream, manyPackets).Single().ToRgb24();
    Assert.That(shown.Zip(many.PixelData, static (a, b) => Math.Abs(a - b)).Average(), Is.LessThan(6));
  }

  /// <summary>Given the configuration of a film, when its pictures are encoded again, then indices, colours and bytes come back, doubled colours included.</summary>
  [Test]
  [Category("Unit")]
  public void AGivenConfigurationIsKept() {
    var stream = _Stream(4, 2, _TWO_COLOURS);
    byte[][] coded = [
      [0, 0, 0, 0, 9, 9, 9, 9, 9, 9, 0xBD, 16, 17, 17],
      [1, 0, 0, 0, 1, 2, 3, 4, 5, 6, 0xBD, 136, 137, 16],
    ];
    var pictures = _DecodeAll(stream, coded.Select(static d => new CodedPacket(0, d))).ToArray();
    var (described, packets) = _Encode(stream, pictures);
    Assert.That(described.CodecPrivateData.ToArray(), Is.EqualTo(_TWO_COLOURS));
    Assert.That(packets.Select(static p => p.Data.ToArray()), Is.EqualTo(coded), "the second picture still uses a colour of the first");
  }

  [Test]
  [Category("Unit")]
  public void WhatCannotBeEncodedIsRefused() {
    Assert.Throws<NotSupportedException>(() => YopVideoEncoder.Create(_Stream(5, 4, [])));
    Assert.Throws<NotSupportedException>(() => YopVideoEncoder.Create(_Stream(4, 4, [0, 0, 0])));
    Assert.Throws<InvalidDataException>(() => _Encode(_Stream(4, 4, []), _Picture(2, 2, static (_, _) => 0)));
  }

  /// <summary>Given nibbles, when sound is decoded, then the high one comes first and the state goes on into the next block.</summary>
  [Test]
  [Category("Unit")]
  public void SoundRunsOnThroughTheBlocks() {
    var codec = new YopAdpcmCodec();
    Assert.That(codec.Decode([0x7F]), Is.EqualTo(new short[] { 13, -17 }));
    Assert.That(codec.Decode([0x08]), Is.EqualTo(new short[] { -13, -16 }));
    Assert.That(codec.Decode([0x77, 0x77, 0x77, 0x77, 0x77, 0x77, 0x77])[^1], Is.EqualTo(short.MaxValue));
    codec.Reset();
    Assert.That(codec.Decode([0x00, 0x00]), Is.EqualTo(new short[4]), "zero bytes are silence at the start");
  }

  [Test]
  [Category("Unit")]
  public void SoundIsEncodedCloseToItsSource() {
    var source = Enumerable.Range(0, 3680).Select(static i => (short)(9000 * Math.Sin(i * 0.06) + 2000 * Math.Sin(i * 0.31))).ToArray();
    var (encoder, decoder) = (new YopAdpcmCodec(), new YopAdpcmCodec());
    var shown = new[] { encoder.Encode(source.AsSpan(0, 1840)), encoder.Encode(source.AsSpan(1840)) }.SelectMany(b => decoder.Decode(b)).ToArray();
    Assert.That(shown.Zip(source, static (a, b) => Math.Abs(a - b)).Skip(40).Average(), Is.LessThan(150));
    Assert.Throws<ArgumentException>(() => encoder.Encode(new short[3]));
  }

  /// <summary>Given films written here, when FFmpeg reads them, then it shows the same pictures and plays the same sound.</summary>
  [TestCase(false, 12)]
  [TestCase(true, 25)]
  [Category("ExternalTool")]
  public void FFmpegShowsAndPlaysTheSame(bool isSounding, int rate) {
    FFmpegOracle.RequireAvailable();
    const int WIDTH = 160, HEIGHT = 120;
    var pictures = Enumerable.Range(0, 6).Select(i => _Picture(WIDTH, HEIGHT, (x, y) => x / 8 == i * 3 ? 130 + y % 90 : (x * y / 64 + x) % 128, i)).ToArray();
    var (stream, packets) = _Encode(_Stream(WIDTH, HEIGHT, [], rate), pictures);
    MediaStreamInfo[] streams = [stream];
    var decoder = new YopAdpcmCodec();
    var sound = new List<short>();
    if (isSounding) {
      streams = [stream, new() { Index = 1, Kind = MediaStreamKind.Audio, CodecId = "adpcm_ima_apc", SampleRate = 22050, Channels = 1, TimeBase = new(1, 22050) }];
      var encoder = new YopAdpcmCodec();
      for (var i = 0; i < pictures.Length; ++i) {
        var block = encoder.Encode([.. Enumerable.Range(i * 1840, 1840).Select(static t => (short)(12000 * Math.Sin(t * 0.05)))]);
        sound.AddRange(decoder.Decode(block));
        packets.Add(new(1, block, i * 1840, i * 1840, 1840, true));
      }
    }

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".yop");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<YopWriter>(streams, packets));
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(path, WIDTH, HEIGHT, pictures.Length, "rgb24", WIDTH * HEIGHT * 3);
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels, Is.EqualTo(pictures.SelectMany(static p => p.ToRgb24())));
      if (isSounding)
        Assert.That(YopFilms.PlayWithFFmpeg(path), Is.EqualTo(sound));
    } finally {
      File.Delete(path);
    }
  }

  private static MediaStreamInfo _Stream(int width, int height, byte[] configuration, int rate = 12) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = YopVideoEncoder.Codec, CodecId = "yop", Width = width, Height = height,
    TimeBase = new(1, rate), CodecPrivateData = configuration,
  };

  /// <summary>A picture in six-bit colours, whose palette changes with <paramref name="shift"/>.</summary>
  private static RawImage _Picture(int width, int height, Func<int, int, int> index, int shift = 0) => new() {
    Width = width, Height = height, Format = PixelFormat.Indexed8, PaletteCount = 256,
    Palette = [.. Enumerable.Range(0, 256).SelectMany(i => new[] { ChannelScaling.Expand6(i & 63), ChannelScaling.Expand6((i >> 2) ^ shift & 63), ChannelScaling.Expand6(63 - (i & 63)) })],
    PixelData = [.. Enumerable.Range(0, width * height).Select(i => (byte)index(i % width, i / width))],
  };

  private static RawImage _Decode(int width, int height, byte[] coded)
    => _DecodeAll(_Stream(width, height, _TWO_COLOURS), [new(0, (byte[])[.. _HEADER, .. coded])]).Single();

  private static IEnumerable<RawImage> _DecodeAll(MediaStreamInfo stream, IEnumerable<CodedPacket> packets) {
    var decoder = YopVideoDecoder.Create(stream);
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      yield return picture;
    }
  }

  /// <summary>Encodes under a configuration whose range holds every index, so that the picture keeps its own.</summary>
  private static byte[] _EncodeKeeping(RawImage picture) {
    var (_, packets) = _Encode(_Stream(picture.Width, picture.Height, [2, 0, 0, 0, 0, 0, 0, 4]), picture);
    return packets.Single().Data.ToArray();
  }

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(MediaStreamInfo stream, params RawImage[] pictures) {
    var encoder = YopVideoEncoder.Create(stream);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < pictures.Length; ++i) {
      Assert.That(encoder.TryEncode(pictures[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    return (encoder.DescribeStream(), packets);
  }
}
