using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Rl2;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

/// <summary>RL2 pictures against worked examples of the published scheme, and what the encoder writes against FFmpeg.</summary>
[TestFixture]
public sealed class Rl2VideoCodecTests {

  private const int _PIXELS = 320 * 200;

  [Test]
  [Category("Unit")]
  public void TheRegistryFindsBothDirections() => Assert.Multiple(() => {
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream(_Configuration())), Is.InstanceOf<Rl2VideoDecoder>());
    Assert.That(VideoFormatRegistry.CreateEncoder(_Stream([])), Is.InstanceOf<Rl2VideoEncoder>());
  });

  /// <summary>Given no background, when a picture is drawn, then bytes are pixels, runs repeat one, and index 0 is drawn like any other.</summary>
  [Test]
  [Category("Unit")]
  public void WithoutABackgroundTheIndicesAreTheCodes() {
    var picture = _Decode(_Configuration(start: 321), [5, 0, 0x87, 3, 0x80, 2, 9, 0x80, 0, 1, 1]);
    var expected = new byte[_PIXELS];
    new byte[] { 5, 0, 7, 7, 7, 0, 0, 9 }.CopyTo(expected, 321);
    Assert.That(picture.PixelData, Is.EqualTo(expected));
    Assert.That((picture.Format, picture.PaletteCount), Is.EqualTo((PixelFormat.Indexed8, 256)));
  }

  /// <summary>Given a background, when a picture is drawn, then code 0 leaves it and every other code paints from the upper half of the palette.</summary>
  [Test]
  [Category("Unit")]
  public void OverABackgroundCodesPaintTheUpperHalf() {
    var picture = _Decode(_Configuration(start: 318, background: [1, 2, 0x83, 250, 0x80, 0]), [4, 0, 0x80, 3, 0x85, 3, 0x80, 0]);
    var expected = new byte[_PIXELS];
    expected[0] = 1;
    expected[1] = 2;
    Array.Fill(expected, (byte)3, 2, 250);
    expected[318] = 0x84;
    Array.Fill(expected, (byte)0x85, 323, 3);
    Assert.That(picture.PixelData, Is.EqualTo(expected));
  }

  /// <summary>Films of the game draw 1216 pixels more than the picture has.</summary>
  [Test]
  [Category("Unit")]
  public void WhatIsDrawnPastTheEndIsDropped() {
    var picture = _Decode(_Configuration(start: _PIXELS - 2), [6, 0x87, 255, 0x80, 0]);
    Assert.That(picture.PixelData[^3..], Is.EqualTo(new byte[] { 0, 6, 7 }));
  }

  [TestCase(new byte[] { 1, 2 })]
  [TestCase(new byte[] { 0x81 })]
  [TestCase(new byte[] { 0x81, 255, 0x82 })]
  [Category("Unit")]
  public void CutPicturesAreRefused(byte[] data)
    => Assert.Throws<InvalidDataException>(() => _Decode(_Configuration(), data));

  [Test]
  [Category("Unit")]
  public void DamagedConfigurationsAreRefused() {
    Assert.Throws<InvalidDataException>(() => Rl2VideoDecoder.Create(_Stream(new byte[773])));
    Assert.Throws<InvalidDataException>(() => Rl2VideoDecoder.Create(_Stream(_Configuration(start: _PIXELS))));
    Assert.Throws<InvalidDataException>(() => Rl2VideoDecoder.Create(_Stream(_Configuration(background: [0x81]))));
    Assert.Throws<NotSupportedException>(() => Rl2VideoDecoder.Create(new() { Index = 0, Kind = MediaStreamKind.Video, CodecId = "rl2", Width = 640, Height = 400 }));
  }

  [Test]
  [Category("Unit")]
  public void AnEmptyPacketHasNoPicture()
    => Assert.That(Rl2VideoDecoder.Create(_Stream(_Configuration())).TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);

  [TestCase(1)]
  [TestCase(128)]
  [TestCase(255)]
  [Category("Unit")]
  public void TheFirstPictureHoldsUpTo255Colours(int colors) {
    var picture = _Picture((x, y) => (x * 7 + y) % colors);
    var (stream, packets) = _Encode([], picture);
    Assert.That(_DecodeAll(stream, packets).Single().ToRgb24(), Is.EqualTo(picture.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void TooManyColoursAreRefusedByName() {
    var first = Assert.Throws<NotSupportedException>(() => _Encode([], _Picture(static (x, _) => x % 256)));
    Assert.That(first!.Message, Does.Contain("255 colours"));
    var later = Assert.Throws<NotSupportedException>(() => _Encode([], _Picture(static (_, _) => 200), _Picture(static (x, _) => x % 128)));
    Assert.That(later!.Message, Does.Contain("127 colours"));
    Assert.DoesNotThrow(() => _Encode([], _Picture(static (_, _) => 200), _Picture(static (x, _) => x % 127)));
    Assert.Throws<InvalidDataException>(() => _Encode([], new RawImage { Width = 2, Height = 2, Format = PixelFormat.Gray8, PixelData = new byte[4] }));
  }

  /// <summary>Given the configuration of a film, when its pictures are encoded again, then indices and bytes come back, doubled colours included.</summary>
  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void AGivenConfigurationIsKept(bool background) {
    var configuration = _Configuration(start: 2, background: background ? [1, 1, 0x84, 200, 0x80, 0] : []);
    // Two entries of one colour in each half: the index says which was meant.
    configuration.AsSpan(6 + 9 * 3, 3).CopyTo(configuration.AsSpan(6 + 10 * 3));
    configuration.AsSpan(6 + 137 * 3, 3).CopyTo(configuration.AsSpan(6 + 138 * 3));
    byte[] coded = background ? [9, 10, 10, 0x8B, 30, 0x80, 0] : [9, 10, 10, 0x8B, 30, .. _Zeros(_PIXELS - 2 - 33), 0x80, 0];
    var picture = _Decode(configuration, coded);
    var (stream, packets) = _Encode(configuration, picture);
    Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(configuration));
    Assert.That(packets.Single().Data.ToArray(), Is.EqualTo(coded));

    picture.PixelData[0] = 99;
    Assert.Throws<NotSupportedException>(() => _Encode(configuration, picture), "before the drawing offset");
  }

  /// <summary>A line that matches the background here and there is still one run.</summary>
  [Test]
  [Category("Unit")]
  public void ARunGoesOnWhereTheBackgroundHasItsColour() {
    var (_, packets) = _Encode([], _Picture(static (x, _) => x % 2), _Picture(static (x, y) => y == 0 && x < 200 ? 1 : x % 2));
    Assert.That(packets.Select(static p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [0x80, 0], [0x81, 199, 0x80, 0] }));
  }

  /// <summary>Given pictures that move, when FFmpeg reads the film written here, then it shows the same pictures.</summary>
  [TestCase(1103, 11025)]
  [TestCase(1, 25)]
  [Category("ExternalTool")]
  public void FFmpegShowsTheSamePictures(int numerator, int denominator) {
    FFmpegOracle.RequireAvailable();
    var pictures = Enumerable.Range(0, 5).Select(i => _Picture((x, y) => x / 8 == i * 5 ? 130 + y % 90 : (x * y / 64 + x) % 128)).ToArray();
    var (stream, packets) = _Encode([], pictures, new(numerator, denominator));
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".rl2");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<Rl2Writer>([stream], packets));
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(path, 320, 200, pictures.Length, "rgb24", _PIXELS * 3);
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels, Is.EqualTo(pictures.SelectMany(static p => p.ToRgb24())));
    } finally {
      File.Delete(path);
    }
  }

  private static IEnumerable<byte> _Zeros(int count) {
    for (; count >= 255; count -= 255) {
      yield return 0x80;
      yield return 255;
    }

    if (count >= 3) {
      yield return 0x80;
      yield return (byte)count;
    } else
      for (; count > 0; --count)
        yield return 0;
  }

  private static byte[] _Configuration(int start = 0, byte[]? background = null) {
    var result = new byte[774 + (background?.Length ?? 0)];
    result[0] = (byte)start;
    result[1] = (byte)(start >> 8);
    for (var i = 0; i < 256; ++i) {
      result[6 + i * 3] = (byte)i;
      result[7 + i * 3] = (byte)(255 - i);
    }

    background?.CopyTo(result, 774);
    return result;
  }

  private static MediaStreamInfo _Stream(byte[] configuration, Rational? timing = null) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = Rl2VideoEncoder.Codec, CodecId = "rl2", Width = 320, Height = 200,
    TimeBase = timing ?? new(1103, 11025), CodecPrivateData = configuration,
  };

  private static RawImage _Picture(Func<int, int, int> index) => new() {
    Width = 320, Height = 200, Format = PixelFormat.Indexed8, PaletteCount = 256, Palette = _Configuration()[6..],
    PixelData = [.. Enumerable.Range(0, _PIXELS).Select(i => (byte)index(i % 320, i / 320))],
  };

  private static RawImage _Decode(byte[] configuration, byte[] data) => _DecodeAll(_Stream(configuration), [new(0, data)]).Single();

  private static IEnumerable<RawImage> _DecodeAll(MediaStreamInfo stream, IEnumerable<CodedPacket> packets) {
    var decoder = Rl2VideoDecoder.Create(stream);
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      yield return picture;
    }
  }

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(byte[] configuration, params RawImage[] pictures)
    => _Encode(configuration, pictures, null);

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(byte[] configuration, RawImage[] pictures, Rational? timing) {
    var encoder = Rl2VideoEncoder.Create(_Stream(configuration, timing));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < pictures.Length; ++i) {
      Assert.That(encoder.TryEncode(pictures[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    return (encoder.DescribeStream(), packets);
  }
}
