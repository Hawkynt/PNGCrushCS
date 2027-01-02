using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.PhotoMotion;
using static Hawkynt.FileFormats.Video.Tests.PhotoMotionFilms;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

/// <summary>PhotoMotion pictures against worked examples of each coding, and what the encoder writes against FFmpeg.</summary>
[TestFixture]
public sealed class PhotoMotionCodecTests {

  [Test]
  [Category("Unit")]
  public void TheRegistryFindsBothDirections() => Assert.Multiple(() => {
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream(4, 4)), Is.InstanceOf<PhotoMotionVideoDecoder>());
    Assert.That(VideoFormatRegistry.CreateEncoder(_Stream(4, 4)), Is.InstanceOf<PhotoMotionVideoEncoder>());
  });

  /// <summary>Given a picture 1 to 16, when each coding is drawn over it, then only what the coding names changes.</summary>
  [TestCase(0x02, new byte[] { 9, 9, 9, 9, 8, 8, 8, 8, 7, 7, 7, 7, 6, 6, 6, 6 }, new byte[] { 9, 9, 9, 9, 8, 8, 8, 8, 7, 7, 7, 7, 6, 6, 6, 6 }, TestName = "Raw")]
  [TestCase(0x04, new byte[] { 0x80, 0x0F, 0x30, 0x08, 50, 51, 52 }, new byte[] { 50, 2, 3, 4, 5, 6, 7, 8, 9, 10, 51, 52, 13, 14, 15, 16 }, TestName = "MaskEveryRowStartsAByteAndBitsPastTheEdgeDoNotCount")]
  [TestCase(0x05, new byte[] { 8, 0, 1, 1, 0xA0, 0, 1, 1, 0, 0x10, 50, 51, 52 }, new byte[] { 1, 50, 3, 51, 5, 6, 7, 8, 9, 10, 11, 52, 13, 14, 15, 16 }, TestName = "StripsSkipAndPositions")]
  [TestCase(0x05, new byte[] { 5, 0, 0, 2, 1, 2, 0xFF, 50, 51 }, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 50, 51, 13, 14, 15, 16 }, TestName = "StripPastTheEdge")]
  [TestCase(0x05, new byte[] { 2, 0, 0, 4 }, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 }, TestName = "NothingChanged")]
  [TestCase(0x08, new byte[] { 0x80, 0, 0, 0xFF, 2, 5, 1, 0, 0x81 }, new byte[] { 128, 2, 3, 255, 5, 5, 5, 5, 9, 10, 11, 129, 13, 14, 15, 16 }, TestName = "RunsColourZeroLeavesAndTheRestStays")]
  [TestCase(0x0C, new byte[] { 0x80, 0x81, 0, 7 }, new byte[] { 128, 128, 129, 129, 7, 7, 7, 7, 9, 10, 11, 12, 13, 14, 15, 16 }, TestName = "RunsOfDoubleWidth")]
  [TestCase(0x0D, new byte[] { 3, 0, 1, 0, 0x40, 50 }, new byte[] { 1, 2, 50, 50, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 }, TestName = "StripsOfDoubleWidth")]
  [TestCase(0x0E, new byte[] { 0, 0, 0x80, 0x81 }, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 128, 128, 129, 129, 128, 128, 129, 129 }, TestName = "RunsOfDoubleSize")]
  [TestCase(0x0F, new byte[] { 5, 0, 0, 2, 1, 2, 0x80, 50 }, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 50, 50, 13, 14, 50, 50 }, TestName = "StripsOfDoubleSize")]
  [Category("Unit")]
  public void EachCodingDrawsOverThePicture(int type, byte[] coded, byte[] expected)
    => Assert.That(_DrawOver(type, coded).PixelData, Is.EqualTo(expected));

  /// <summary>Given palettes, when pictures follow, then each has six-bit colours times four, and earlier pictures keep theirs.</summary>
  [Test]
  [Category("Unit")]
  public void PalettesReplaceWhatTheyName() {
    var decoder = PhotoMotionVideoDecoder.Create(_Stream(2, 2));
    var picture = Chunk(0x02, 32, 33, 32, 33);
    Assert.That(decoder.TryDecode(new(0, (byte[])[.. Chunk(0x30, [.. Enumerable.Repeat((byte)1, 768)]), .. picture]), out var full), Is.True);
    Assert.That(decoder.TryDecode(new(0, Chunk(0x31, 33, 0, 1, 0, 63, 2, 0)), out _), Is.False, "a palette alone shows nothing");
    Assert.That(decoder.TryDecode(new(0, picture), out var partial), Is.True);
    Assert.Multiple(() => {
      Assert.That(full.Palette, Is.All.EqualTo(4));
      Assert.That(partial.Palette![96..105], Is.EqualTo(new byte[] { 4, 4, 4, 252, 8, 0, 4, 4, 4 }));
      Assert.That((partial.Format, partial.PaletteCount), Is.EqualTo((PixelFormat.Indexed8, 256)));
    });
  }

  [TestCase(0x02, new byte[] { 1, 2, 3 }, TestName = "RawTooShort")]
  [TestCase(0x04, new byte[] { 0x80, 0, 0, 0 }, TestName = "MaskWithoutColour")]
  [TestCase(0x04, new byte[] { 0, 0, 0 }, TestName = "MaskTooShort")]
  [TestCase(0x05, new byte[] { 1 }, TestName = "OffsetTooShort")]
  [TestCase(0x05, new byte[] { 3, 0, 1, 0 }, TestName = "StripsTooShort")]
  [TestCase(0x05, new byte[] { 3, 0, 2, 0, 0x80, 50 }, TestName = "MasksTooShort")]
  [TestCase(0x05, new byte[] { 3, 0, 1, 0, 0xC0, 50 }, TestName = "StripColoursTooShort")]
  [TestCase(0x08, new byte[] { 3 }, TestName = "RunWithoutColour")]
  [TestCase(0x08, new byte[] { 3, 50 }, TestName = "RunLeavesTheRow")]
  [TestCase(0x06, new byte[] { 1, 2, 3 }, TestName = "UnknownCoding")]
  [Category("Unit")]
  public void DamagedPicturesAreRefusedAndLeaveThePicture(int type, byte[] coded) {
    var decoder = PhotoMotionVideoDecoder.Create(_Stream(4, 4));
    Assert.That(decoder.TryDecode(new(0, Chunk(0x02, [.. Enumerable.Range(1, 16).Select(static i => (byte)i)])), out var before), Is.True);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Chunk((ushort)type, coded)), out _));
    Assert.That(decoder.TryDecode(new(0, Chunk(0x05, 2, 0, 0, 4)), out var after), Is.True);
    Assert.That(after.PixelData, Is.EqualTo(before.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void DamagedPacketsAndStreamsAreRefused() {
    var decoder = PhotoMotionVideoDecoder.Create(_Stream(2, 2));
    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => PhotoMotionVideoDecoder.Create(_Stream(3, 2)));
      Assert.Throws<NotSupportedException>(() => PhotoMotionVideoDecoder.Create(_Stream(2050, 2)));
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Chunk(0x02, 1, 2, 3, 4)[..9]), out _));
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Chunk(0x31, 255, 0, 2, 0, 1, 2, 3, 4, 5, 6)), out _));
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Chunk(0x31, 1, 0, 2, 0, 1, 2, 3)), out _));
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Chunk(0x30, new byte[767])), out _));
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, (byte[])[.. Chunk(0x02, 1, 2, 3, 4), .. Chunk(0x02, 1, 2, 3, 4)]), out _));
      Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    });
  }

  /// <summary>Given pictures that suit one coding each, when they are encoded, then it is chosen, and every picture comes back.</summary>
  [Test]
  [Category("Unit")]
  public void TheShortestCodingIsChosen() {
    RawImage[] pictures = [
      _Picture(32, 16, static (x, y) => 128 + (x * 7 + y * 13) % 100),
      _Picture(32, 16, static (x, y) => x == 9 && y == 3 ? 5 : 128 + (x * 7 + y * 13) % 100),
      _Picture(32, 16, static (x, _) => 130 + x / 16),
      _Picture(32, 16, static (x, y) => 128 + (x / 2 * 7 + y * 13) % 100),
      _Picture(32, 16, static (x, y) => 128 + (x / 2 * 5 + y / 2 * 11) % 100),
      _Picture(32, 16, static (x, y) => (x / 2, y / 2) is (3, 1) or (4, 1) or (5, 1) or (9, 6) ? 5 : 128 + (x / 2 * 5 + y / 2 * 11) % 100),
      _Picture(32, 16, static (x, y) => 1 + (x * 7 + y * 13) % 100),
      _Picture(32, 16, static (x, y) => 1 + (x * 7 + y * 13) % 100),
    ];
    var (stream, packets) = _Encode(_Stream(32, 16), pictures);
    Assert.Multiple(() => {
      Assert.That(_Types(packets), Is.EqualTo(new[] { 0x02, 0x05, 0x0E, 0x0C, 0x0E, 0x0F, 0x02, 0x05 }));
      Assert.That(packets.Select(static p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false, false, false, false, false, false }));
      Assert.That(packets[^1].Data.ToArray(), Is.EqualTo(Chunk(0x05, 2, 0, 0, 16)), "nothing changed");
      Assert.That(_DecodeAll(stream, packets).Select(static p => p.ToRgb24()), Is.EqualTo(pictures.Select(static p => p.ToRgb24())));
    });
  }

  /// <summary>Given a picture without indices, when it is encoded, then its colours start at 128, where single cells can be runs.</summary>
  [Test]
  [Category("Unit")]
  public void ColoursWithoutIndicesStartAt128() {
    var indexed = _Picture(32, 16, static (x, y) => (x / 3 + y) % 60);
    RawImage picture = new() { Width = 32, Height = 16, Format = PixelFormat.Rgb24, PixelData = indexed.ToRgb24() };
    var (stream, packets) = _Encode(_Stream(32, 16), picture);
    var shown = _DecodeAll(stream, packets).Single();
    Assert.Multiple(() => {
      Assert.That(shown.PixelData, Is.All.GreaterThanOrEqualTo(128));
      Assert.That(_Types(packets), Is.EqualTo(new[] { 0x08 }));
      Assert.That(shown.ToRgb24(), Is.EqualTo(picture.PixelData));
    });
  }

  /// <summary>Given a changed colour, when the next picture is encoded, then only that colour is sent again.</summary>
  [Test]
  [Category("Unit")]
  public void OnlyChangedColoursAreSent() {
    var first = _Picture(4, 4, static (x, _) => x);
    byte[] palette = [.. first.Palette!];
    palette[3 * 200] ^= 4;
    palette[3 * 201 + 2] ^= 8;
    RawImage second = new() { Width = 4, Height = 4, Format = PixelFormat.Indexed8, PixelData = first.PixelData, Palette = palette, PaletteCount = 256 };
    var (stream, packets) = _Encode(_Stream(4, 4), first, second);
    Assert.That(packets[1].Data.Span[..10].ToArray(), Is.EqualTo(new byte[] { 0x31, 0, 10, 0, 0, 0, 200, 0, 2, 0 }));
    Assert.That(_DecodeAll(stream, packets).Last().Palette, Is.EqualTo(palette));
  }

  [Test]
  [Category("Unit")]
  public void WhatCannotBeEncodedIsRefused() => Assert.Multiple(() => {
    Assert.Throws<NotSupportedException>(() => PhotoMotionVideoEncoder.Create(_Stream(322, 200)));
    Assert.Throws<NotSupportedException>(() => PhotoMotionVideoEncoder.Create(_Stream(320, 202)));
    Assert.Throws<NotSupportedException>(() => PhotoMotionVideoEncoder.Create(_Stream(5, 4)));
    Assert.Throws<InvalidDataException>(() => _Encode(_Stream(4, 4), _Picture(2, 2, static (_, _) => 0)));
  });

  /// <summary>Given films written here in every size and coding, when FFmpeg reads them, then it shows the same pictures.</summary>
  [TestCase(2, 2, false)]
  [TestCase(144, 90, true)]
  [TestCase(298, 186, false)]
  [TestCase(320, 200, true)]
  [Category("ExternalTool")]
  public void FFmpegShowsTheSame(int width, int height, bool isSounding) {
    FFmpegOracle.RequireAvailable();
    RawImage[] pictures = [
      _Picture(width, height, static (x, y) => (x * 7 + y * 13) % 256),
      _Picture(width, height, (x, y) => x > width - 9 && y % 3 == 0 ? 5 : (x * 7 + y * 13) % 256),
      _Picture(width, height, static (x, y) => 128 + (x / 30 + y) % 100, 3),
      _Picture(width, height, static (x, y) => 128 + (x / 2 * 7 + y * 13) % 100),
      _Picture(width, height, static (x, y) => 128 + (x / 2 * 5 + y / 2 * 11) % 100),
      _Picture(width, height, static (x, y) => x / 2 % 9 == 4 && y / 2 % 7 == 1 ? 5 : 128 + (x / 2 * 5 + y / 2 * 11) % 100, 9),
      _Picture(width, height, static (x, y) => x / 2 % 9 == 4 && y / 2 % 7 == 1 ? 5 : 128 + (x / 2 * 5 + y / 2 * 11) % 100, 9),
    ];
    var (stream, packets) = _Encode(_Stream(width, height), pictures);
    MediaStreamInfo[] streams = [stream];
    if (isSounding) {
      streams = [stream, new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1), SampleRate = 8000, Channels = 1, BitsPerSample = 8, TimeBase = new(1, 8000) }];
      packets.Insert(0, new(1, Enumerable.Range(0, 5600).Select(static i => (byte)(128 + 90 * Math.Sin(i * 0.1))).ToArray()));
    }

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".mm");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<PhotoMotionWriter>(streams, packets));
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(path, width, height, pictures.Length, "rgb24", width * height * 3);
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels.AsSpan().SequenceEqual(pictures.SelectMany(static p => p.ToRgb24()).ToArray()), Is.True);
    } finally {
      File.Delete(path);
    }
  }

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = PhotoMotionVideoEncoder.Codec, CodecId = "mmvideo", Width = width, Height = height, TimeBase = new(1, 10),
  };

  private static RawImage _DrawOver(int type, byte[] coded) => _DecodeAll(_Stream(4, 4), [
    new(0, Chunk(0x02, [.. Enumerable.Range(1, 16).Select(static i => (byte)i)])), new(0, Chunk((ushort)type, coded)),
  ]).Last();

  /// <summary>The picture's chunk type: behind the palette where there is one.</summary>
  private static IEnumerable<int> _Types(IEnumerable<CodedPacket> packets) => packets.Select(static p => {
    var data = p.Data.Span;
    return (int)(data[0] == 0x31 ? data[6 + data[2] + 256 * data[3]] : data[0]);
  });

  /// <summary>A picture in six-bit colours, whose palette changes with <paramref name="shift"/>.</summary>
  private static RawImage _Picture(int width, int height, Func<int, int, int> index, int shift = 0) => new() {
    Width = width, Height = height, Format = PixelFormat.Indexed8, PaletteCount = 256,
    Palette = [.. Enumerable.Range(0, 256).SelectMany(i => new[] { (byte)((i & 63) << 2), (byte)(((i >> 2) ^ shift & 63) << 2), (byte)((63 - (i & 63)) << 2) })],
    PixelData = [.. Enumerable.Range(0, width * height).Select(i => (byte)index(i % width, i / width))],
  };

  private static List<RawImage> _DecodeAll(MediaStreamInfo stream, IEnumerable<CodedPacket> packets) {
    var decoder = PhotoMotionVideoDecoder.Create(stream);
    return [.. packets.Select(packet => decoder.TryDecode(packet, out var picture) ? picture : throw new AssertionException("no picture"))];
  }

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(MediaStreamInfo stream, params RawImage[] pictures) {
    var encoder = PhotoMotionVideoEncoder.Create(stream);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < pictures.Length; ++i) {
      Assert.That(encoder.TryEncode(pictures[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    return (encoder.DescribeStream(), packets);
  }
}
