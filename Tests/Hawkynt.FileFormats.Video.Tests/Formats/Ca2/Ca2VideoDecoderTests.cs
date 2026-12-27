using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Ca2;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ca2;

[TestFixture]
[Category("Unit")]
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

  // Test-only writer: the published mode-0 run syntax needs no production encoder.
  internal static byte[] BuildFixture() {
    var payloads = new[] { _Intra(1), _Intra(5), _Update([2, 0x81]) };
    var packets = new CodedPacket[payloads.Length];
    for (var i = 0; i < payloads.Length; ++i) {
      var prefix = new byte[4];
      BinaryPrimitives.WriteUInt16LittleEndian(prefix.AsSpan(2), (ushort)(payloads[i].Length + 4));
      packets[i] = new(0, payloads[i], ContainerPrivateData: prefix);
    }

    return VideoIO.Mux<Ca2Writer>([_Stream()], packets);
  }

  [Test]
  public void GivenTruncatedThirdRecord_WhenDecoding_ThenCompletePicturesSurvive() {
    var file = BuildFixture();
    var complete = Ca2Container.FromBytes(file);
    var packets = Ca2Container.ReadPackets(complete).ToArray();
    var expected = VideoIO.Decode<Ca2VideoDecoder>(packets, Ca2Container.Streams(complete).Single()).ToArray();
    Assert.That(expected, Has.Length.EqualTo(3));

    var thirdStart = file.Length - 8 - 4 - packets[2].Data.Length;
    for (var cut = thirdStart; cut < file.Length - 8; ++cut) {
      var truncated = Ca2Container.FromBytes(file[..cut]);
      using var decoded = VideoIO.Decode<Ca2VideoDecoder>(Ca2Container.ReadPackets(truncated),
        Ca2Container.Streams(truncated).Single()).GetEnumerator();
      for (var i = 0; i < 2; ++i) {
        Assert.That(decoded.MoveNext(), Is.True, $"cut {cut}, picture {i}");
        Assert.That(decoded.Current.Image.ToRgb24(), Is.EqualTo(expected[i].Image.ToRgb24()), $"cut {cut}, picture {i}");
      }

      Assert.Throws<InvalidDataException>(() => decoded.MoveNext(), $"cut {cut}");
    }
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(3)]
  [TestCase(4)]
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
      _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };
    (int Position, byte Value)[] edits = mode switch {
      0 => [(0, 9), (1, 9), (2, 9), (4, 10), (5, 11)],
      1 => [(1, 9), (8, 10), (9, 11), (10, 10)],
      2 => [(0, 9), (3, 10)],
      // Mode 3: the word 2000 masks with its first byte's bits first, so its one set bit is position 9.
      3 => [(9, 9), (16, 10), (17, 11), (18, 10)],
      4 => [(162, 9)],
      _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };
    var expected = first.PixelData.ToArray();
    foreach (var (position, value) in edits)
      expected[position * 4 + 3] = value; // the first group fills the rightmost column of each four

    var third = _Decode(decoder, _Update(commands));
    var fourth = _Decode(decoder, _Update([2, 0x81]));
    Assert.Multiple(() => {
      Assert.That(first.PixelData.Take(8), Is.EqualTo(new byte[] { 4, 3, 2, 1, 4, 3, 2, 1 }));
      Assert.That(first.Width, Is.EqualTo(320));
      Assert.That(first.Height, Is.EqualTo(200));
      Assert.That(first.Format, Is.EqualTo(PixelFormat.Indexed8));
      Assert.That(first.PaletteCount, Is.EqualTo(16));
      Assert.That(first.Palette!.Take(6), Is.EqualTo(new byte[] { 128, 64, 32, 129, 65, 33 }));
      Assert.That(third.PixelData, Is.EqualTo(expected));
      Assert.That(fourth.PixelData, Is.EqualTo(second.PixelData));
      Assert.That(first.PixelData[0], Is.EqualTo(4), "previous returned images must remain unchanged");
    });
  }

  [Test]
  public void GivenAnUpdateBeforeAnyPicture_WhenDecoded_ThenItAppliesToAnIndexZeroCanvas() {
    var decoder = Ca2VideoDecoder.Create(_Stream());
    Assert.That(_Decode(decoder, _Update([2, 3, 0x81])).PixelData[..8], Is.EqualTo(new byte[] { 0, 0, 0, 3, 0, 0, 0, 0 }));
  }

  [Test]
  public void GivenMalformedUpdate_WhenDecoded_ThenHistoryIsNotAdvanced() {
    var decoder = Ca2VideoDecoder.Create(_Stream());
    var first = _Decode(decoder, _Intra(1));
    _Decode(decoder, _Intra(5));
    byte[][] invalid = [
      _Update([2, 16, 0x81]), // missing palette entry
      [0, 0, 255], // truncated run
      [.. _Update([2, 0x81]), 0], // trailing byte
      _Update([4, .. Enumerable.Repeat((byte)0xBF, 4), 0xC0]), // more than 16000 positions
      _Update([7, 0x81]), // unknown mode
      _Update([3, 0x20, 0, 9, 0xBF, 0xFF, 0xC0, 3, 10, 11, 0xC0, 0]), // big-endian words: a run far too long
    ];
    foreach (var payload in invalid)
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, payload), out _));
    Assert.That(_Decode(decoder, _Update([2, 0x81])).PixelData, Is.EqualTo(first.PixelData));
  }
}
