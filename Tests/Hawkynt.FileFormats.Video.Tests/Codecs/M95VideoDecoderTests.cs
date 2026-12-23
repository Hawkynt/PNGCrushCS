using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class M95VideoDecoderTests {

  private static M95VideoDecoder _Decoder() => M95VideoDecoder.Create(new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("M95 "), Width = 320, Height = 192,
  });

  private static byte[] _Picture(byte modes, byte[] payload, byte[]? dictionary = null, byte[]? palette = null) {
    var bytes = new List<byte> { 0, 0, modes };
    bytes.AddRange(payload);
    bytes.AddRange(Enumerable.Repeat((byte)0xee, 479));
    if (dictionary != null) {
      bytes[0] = (byte)bytes.Count;
      bytes[1] = (byte)(bytes.Count >> 8);
      bytes.AddRange(dictionary);
    }
    return FileFormat.M95.M95Container.PicturePayload(bytes.ToArray(), palette);
  }

  private static byte[] _Tile(RawImage frame, int x = 0) => Enumerable.Range(0, 8)
    .SelectMany(y => frame.PixelData.Skip(y * 320 + x).Take(8)).ToArray();

  private static byte[] _Ramp() => Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();

  [Test]
  [Category("Unit")]
  public void LiteralAndPaletteUpdatesAreIndependentSnapshots() {
    var decoder = _Decoder();
    var palette = new byte[768];
    palette[3] = 17;
    palette[4] = 23;
    palette[5] = 99;
    Assert.That(decoder.TryDecode(new CodedPacket(0, _Picture(0xef, _Ramp(), palette: palette)), out var first), Is.True);
    Assert.That(_Tile(first), Is.EqualTo(_Ramp()));
    Assert.That(first.ToRgb24().Skip(3).Take(3), Is.EqualTo(new byte[] { 17, 23, 99 }), "M95 palettes are RGB triplets.");
    palette[5] = 42;
    decoder.TryDecode(new CodedPacket(0, _Picture(0xe3, [], palette: palette)), out var second);
    Assert.That(_Tile(second), Is.EqualTo(_Ramp()));
    Assert.That(second.ToRgb24().Skip(3).Take(3), Is.EqualTo(new byte[] { 17, 23, 42 }));
    Assert.That(first.ToRgb24().Skip(3).Take(3), Is.EqualTo(new byte[] { 17, 23, 99 }));
  }

  [TestCase(0x02)]
  [TestCase(0x03)]
  [TestCase(0x06)]
  [TestCase(0x09)]
  [TestCase(0x0c)]
  [Category("Unit")]
  public void PreviousPictureModesCopyTheSpecifiedSubblocks(int mode) {
    var decoder = _Decoder();
    decoder.TryDecode(new(0, _Picture(0xef, _Ramp())), out _);
    var payload = mode switch {
      2 => new byte[] { 0, 0 },
      3 => [],
      6 => [0, 0, 4, 0, 0, 5, 4, 5],
      9 => new byte[16],
      12 => new byte[4],
      _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };
    decoder.TryDecode(new(0, _Picture((byte)(0xe0 | mode), payload)), out var frame);
    Assert.That(_Tile(frame), Is.EqualTo(_Ramp()));
  }

  [Test]
  [Category("Unit")]
  public void CurrentPictureCopyAndTwoBackHoldUseDifferentBuffers() {
    var decoder = _Decoder();
    var first = _Ramp().Concat(new byte[] { 0, 0, 4, 0, 0, 5, 4, 5 }).ToArray();
    decoder.TryDecode(new(0, _Picture(0x7f, first)), out var a);
    Assert.That(_Tile(a, 8), Is.EqualTo(_Ramp()));
    decoder.TryDecode(new(0, _Picture(0xef, Enumerable.Repeat((byte)88, 64).ToArray())), out _);
    decoder.TryDecode(new(0, _Picture(0xee, [])), out var c);
    Assert.That(_Tile(c), Is.EqualTo(_Ramp()));
    Assert.That(_Tile(c, 8), Is.EqualTo(_Ramp()));
  }

  [TestCase(1)]
  [TestCase(8)]
  [TestCase(10)]
  [TestCase(11)]
  [TestCase(13)]
  [Category("Unit")]
  public void IndexedColorModesReadLeastSignificantBitsFirst(int mode) {
    byte[] payload;
    byte[] expected;
    switch (mode) {
      case 1:
        payload = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }.Concat(Enumerable.Repeat((byte)255, 24)).ToArray();
        expected = Enumerable.Repeat((byte)8, 64).ToArray();
        break;
      case 8:
        payload = new byte[] { 10, 20 }.Concat(Enumerable.Repeat((byte)0x55, 8)).ToArray();
        expected = Enumerable.Range(0, 64).Select(i => (byte)(i % 2 == 0 ? 20 : 10)).ToArray();
        break;
      case 10:
        payload = Enumerable.Range(0, 4).SelectMany(_ => new byte[] { 10, 20, 0x55, 0x55 }).ToArray();
        expected = Enumerable.Range(0, 64).Select(i => (byte)(i % 2 == 0 ? 20 : 10)).ToArray();
        break;
      case 11:
        payload = Enumerable.Range(0, 4).SelectMany(_ => new byte[] { 10, 20, 30, 40, 0x00, 0xff }).ToArray();
        expected = Enumerable.Range(0, 64).Select(i => (byte)(i / 8 % 4 < 2 ? 10 : i % 4 < 2 ? 20 : 30)).ToArray();
        break;
      default:
        payload = Enumerable.Range(0, 4).SelectMany(_ => new byte[] { 10, 20, 30, 40, 0xe4, 0xe4, 0xe4, 0xe4 }).ToArray();
        expected = Enumerable.Range(0, 64).Select(i => (byte)(10 * (i % 4 + 1))).ToArray();
        break;
    }
    var decoder = _Decoder();
    decoder.TryDecode(new(0, _Picture((byte)(0xe0 | mode), payload)), out var frame);
    Assert.That(_Tile(frame), Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void DictionaryOverlappingMatchExpandsExactlyOneTile() {
    var decoder = _Decoder();
    decoder.TryDecode(new(0, _Picture(0xe4, [], [1, 0, 73, 1, 0xf0, 0, 0])), out var frame);
    Assert.That(_Tile(frame), Is.EqualTo(Enumerable.Repeat((byte)73, 64)));
  }

  [Test]
  [Category("Unit")]
  public void MalformedCommandsDoNotAdvanceReferenceState() {
    var decoder = _Decoder();
    decoder.TryDecode(new(0, _Picture(0xef, _Ramp())), out _);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0, 0, 0, 0xff, 1 }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 2, 0, 0, 0xe3 }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 1, 0, 0, 0xe3 }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Picture(0xe4, [], [0, 0, 1, 0])), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Picture(0xe2, [255, 255])), out _));
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, _Picture(0xe0, [])), out _));
    decoder.TryDecode(new(0, _Picture(0xe3, [])), out var frame);
    Assert.That(_Tile(frame), Is.EqualTo(_Ramp()));
  }
}
