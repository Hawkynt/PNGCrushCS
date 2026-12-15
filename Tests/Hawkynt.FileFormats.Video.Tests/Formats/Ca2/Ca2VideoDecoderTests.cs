using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ca2;

[TestFixture]
public sealed class Ca2VideoDecoderTests {

  private static MediaStreamInfo _Stream() {
    var palette = new byte[1 + 16 * 3];
    palette[0] = 16;
    for (var i = 0; i < 16; ++i) {
      palette[1 + i * 3] = (byte)(32 + i);
      palette[2 + i * 3] = (byte)(128 + i);
      palette[3 + i * 3] = (byte)(64 + i);
    }
    return new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("CA2 "),
      Width = 320, Height = 200, BitsPerPixel = 8, CodecPrivateData = palette,
    };
  }

  private static byte[] _Intra(int firstColour) {
    var bytes = new List<byte>();
    for (var group = 0; group < 4; ++group) {
      bytes.Add(0);
      var left = 16000;
      while (left > 0) {
        var count = Math.Min(left, 255);
        bytes.AddRange([0, (byte)count, (byte)(firstColour + group)]);
        left -= count;
      }
      bytes.AddRange([0, 0]);
    }
    return bytes.ToArray();
  }

  private static RawImage _Decode(Ca2VideoDecoder decoder, byte[] payload) {
    Assert.That(decoder.TryDecode(new(0, payload), out var frame), Is.True);
    return frame;
  }

  private static byte[] _Update(byte[] firstGroup) => [.. firstGroup, 2, 0x81, 2, 0x81, 2, 0x81];

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(3)]
  [TestCase(4)]
  [TestCase(5)] // mode 3, opposite word order
  public void GivenTwoPredictionChains_WhenUpdated_ThenEachModeChangesOnlyItsOwnColumns(int mode) {
    var decoder = Ca2VideoDecoder.Create(_Stream());
    var first = _Decode(decoder, _Intra(1));
    var second = _Decode(decoder, _Intra(5));
    byte[] commands = mode switch {
      0 => [0, 0, 3, 9, 1, 0xFE, 10, 11, 0, 0],
      1 => [1, 0x20, 9, 0xBF, 0xC3, 10, 11, 0xC0],
      2 => [2, 9, 0xFE, 10, 0x81],
      3 => [3, 0, 0x20, 9, 0xFF, 0xBF, 3, 0xC0, 10, 11, 0, 0xC0],
      4 => [4, 0xA1, 0x82, 0x40, 9, 0xC0],
      5 => [3, 0x20, 0, 9, 0xBF, 0xFF, 0xC0, 3, 10, 11, 0xC0, 0],
      _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };
    (int Position, byte Value)[] edits = mode switch {
      0 => [(0, 9), (1, 9), (2, 9), (4, 10), (5, 11)],
      1 => [(1, 9), (8, 10), (9, 11), (10, 10)],
      2 => [(0, 9), (3, 10)],
      3 or 5 => [(1, 9), (16, 10), (17, 11), (18, 10)],
      4 => [(162, 9)],
      _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };
    var expected = first.PixelData.ToArray();
    foreach (var (position, value) in edits)
      expected[position * 4] = value;

    var third = _Decode(decoder, _Update(commands));
    var fourth = _Decode(decoder, _Update([2, 0x81]));
    Assert.Multiple(() => {
      Assert.That(first.PixelData.Take(8), Is.EqualTo(new byte[] { 1, 2, 3, 4, 1, 2, 3, 4 }));
      Assert.That(first.Width, Is.EqualTo(320));
      Assert.That(first.Height, Is.EqualTo(200));
      Assert.That(first.Format, Is.EqualTo(PixelFormat.Indexed8));
      Assert.That(first.PaletteCount, Is.EqualTo(16));
      Assert.That(first.Palette!.Take(6), Is.EqualTo(new byte[] { 128, 64, 32, 129, 65, 33 }));
      Assert.That(third.PixelData, Is.EqualTo(expected));
      Assert.That(fourth.PixelData, Is.EqualTo(second.PixelData));
      Assert.That(first.PixelData[0], Is.EqualTo(1), "previous returned images must remain unchanged");
    });
  }

  [Test]
  public void GivenUninitializedReferenceOrMalformedUpdate_WhenDecoded_ThenHistoryIsNotAdvanced() {
    var decoder = Ca2VideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Update([2, 0x81])), out _));
    var first = _Decode(decoder, _Intra(1));
    _Decode(decoder, _Intra(5));
    byte[][] invalid = [
      _Update([2, 16, 0x81]), // missing palette entry
      [0, 0, 255], // truncated run
      [.. _Update([2, 0x81]), 0], // trailing byte
      _Update([4, .. Enumerable.Repeat((byte)0xBF, 4), 0xC0]), // more than 16000 positions
      _Update([7, 0x81]), // unknown mode
    ];
    foreach (var payload in invalid)
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, payload), out _));
    Assert.That(_Decode(decoder, _Update([2, 0x81])).PixelData, Is.EqualTo(first.PixelData));
  }
}
