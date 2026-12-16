using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class GdvVideoDecoderTests {
  private static MediaStreamInfo _Stream(int width = 4, int height = 1, int depth = 8) {
    var palette = new byte[768];
    for (var i = 0; i < 64; ++i)
      palette[i * 3] = (byte)i;
    return new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("GDV "),
      Width = width, Height = height, BitsPerPixel = depth, CodecPrivateData = palette,
    };
  }

  private static byte[] _Packet(byte flags, params byte[] data) => [flags, 0, 0, 0, .. data];

  [Test]
  public void RegisteredCodecAcceptsGdv() {
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream()), Is.InstanceOf<GdvVideoDecoder>());
    var native = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = new(0x29111994), Width = 4, Height = 1,
      BitsPerPixel = 8,
    };
    Assert.That(VideoFormatRegistry.CreateDecoder(native), Is.InstanceOf<GdvVideoDecoder>());
  }

  [Test]
  public void Method2OverlappingCopyRepeatsLiteral() {
    var decoder = GdvVideoDecoder.Create(_Stream());
    // MSB-first tags 0, 1: literal 7, back distance one, length three.
    Assert.That(decoder.TryDecode(new(0, _Packet(2, 0x10, 7, 0xF0, 0xFF)), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 28, 0, 0, 28, 0, 0, 28, 0, 0, 28, 0, 0 }));
    Assert.That(decoder.TryDecode(new(0, _Packet(3)), out var repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(frame.PixelData));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(frame.PixelData));
  }

  [Test]
  public void PaletteUpdateDoesNotClearButMethod1Does() {
    var decoder = GdvVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, _Packet(2, 0x10, 7, 0xF0, 0xFF)), out var original);
    var palette = new byte[768];
    palette[7 * 3 + 1] = 63;
    decoder.TryDecode(new(0, _Packet(0, palette)), out var updated);
    Assert.That(updated.PixelData, Is.EqualTo(new byte[] { 0, 252, 0, 0, 252, 0, 0, 252, 0, 0, 252, 0 }));
    decoder.TryDecode(new(0, _Packet(1, palette)), out var cleared);
    Assert.That(cleared.PixelData, Is.EqualTo(new byte[12]));
    Assert.That(original.PixelData[0], Is.EqualTo(28));
  }

  [Test]
  public void Method5LiteralAndEndPreserveTail() {
    var decoder = GdvVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, _Packet(2, 0x10, 7, 0xF0, 0xFF)), out _);
    decoder.TryDecode(new(0, _Packet(5, 0x20, 1, 0)), out var frame);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 4, 0, 0, 28, 0, 0, 28, 0, 0, 28, 0, 0 }));
  }

  [TestCase(6)]
  [TestCase(8)]
  public void AdvancedEndMarkerPreservesFrame(int method) {
    var decoder = GdvVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, _Packet(2, 0x10, 7, 0xF0, 0xFF)), out var first);
    // LSB-first tag 2, subtag 0, high offset nibble F, low byte FF.
    decoder.TryDecode(new(0, _Packet((byte)method, 0xF2, 0, 0, 0, 0xFF)), out var next);
    Assert.That(next.PixelData, Is.EqualTo(first.PixelData));
  }

  [TestCase(0x15, 4, 1)]
  [TestCase(0x25, 2, 2)]
  [TestCase(0x35, 2, 2)]
  public void ScaledFramesRetainDisplayGeometry(int flags, int width, int height) {
    var decoder = GdvVideoDecoder.Create(_Stream(width, height));
    decoder.TryDecode(new(0, _Packet((byte)flags, 0x20, 3, 0)), out var frame);
    Assert.That(frame.Width, Is.EqualTo(width));
    Assert.That(frame.Height, Is.EqualTo(height));
    Assert.That(frame.PixelData[0], Is.EqualTo(12));
    if ((flags & 16) != 0)
      Assert.That(frame.PixelData[3], Is.EqualTo(12));
    if ((flags & 32) != 0)
      Assert.That(frame.PixelData[width * 3], Is.EqualTo(12));
  }

  [Test]
  public void Method2DictionaryIsSixteenCopiesOfEachIndex() {
    var decoder = GdvVideoDecoder.Create(_Stream());
    // Tag 1, length 4, absolute dictionary index 112 (seven times sixteen).
    decoder.TryDecode(new(0, _Packet(2, 0x40, 0x01, 0x07)), out var frame);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 28, 0, 0, 28, 0, 0, 28, 0, 0, 28, 0, 0 }));
  }

  [Test]
  public void Method5InitialSkipShortCopyAndUnchangedRun() {
    var decoder = GdvVideoDecoder.Create(_Stream(8));
    decoder.TryDecode(new(0, _Packet(2, 0x10, 7, 0xF4, 0xFF)), out _);
    // Initial skip 2, tag 0 literal 1, tag 3 near copy of two, tag 2 skip three.
    decoder.TryDecode(new(0, new byte[] { 5, 2, 0, 0, 0x38, 1, 0, 2 }), out var frame);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] {
      28, 0, 0, 28, 0, 0, 4, 0, 0, 4, 0, 0, 4, 0, 0, 28, 0, 0, 28, 0, 0, 28, 0, 0,
    }));
  }

  [Test]
  public void Method5LongSkipIsLittleEndian() {
    var decoder = GdvVideoDecoder.Create(_Stream(260));
    decoder.TryDecode(new(0, _Packet(5, 0x80, 0xFF, 3, 1)), out var frame);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[780]));
  }

  [TestCase(6)]
  [TestCase(8)]
  public void AdvancedShortSkipUsesBitQueue(int method) {
    var decoder = GdvVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, _Packet(2, 0x10, 7, 0xF0, 0xFF)), out var first);
    // Tag 1, short form, four-bit length 2 + 2. A padding byte keeps the packet available.
    decoder.TryDecode(new(0, _Packet((byte)method, 0x11, 0, 0, 0, 0)), out var next);
    Assert.That(next.PixelData, Is.EqualTo(first.PixelData));
  }

  [TestCase(6)]
  [TestCase(8)]
  public void AdvancedNearCopyRepeatsLastPixel(int method) {
    var decoder = GdvVideoDecoder.Create(_Stream());
    // Literal followed by tag 2/subtag 3, length three, distance one.
    decoder.TryDecode(new(0, _Packet((byte)method, 0x70, 0, 0, 0, 7, 0x80)), out var frame);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 28, 0, 0, 28, 0, 0, 28, 0, 0, 28, 0, 0 }));
  }

  [TestCase(6)]
  [TestCase(8)]
  public void AdvancedPairRepeatCopiesTwoDistinctIndices(int method) {
    var decoder = GdvVideoDecoder.Create(_Stream(6));
    // Two literal opcodes, then tag 2/subtag 0 with offset F90: distance two, two pairs.
    decoder.TryDecode(new(0, _Packet((byte)method, 0x80, 0x3C, 0, 0, 1, 2, 0x90)), out var frame);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] {
      4, 0, 0, 8, 0, 0, 4, 0, 0, 8, 0, 0, 4, 0, 0, 8, 0, 0,
    }));
  }

  [Test]
  public void Method8ForwardCopyReadsUnmodifiedPartOfPreviousCanvas() {
    var decoder = GdvVideoDecoder.Create(_Stream(16));
    decoder.TryDecode(new(0, _Packet(2, 0x10, 7, 0xFC, 0xFF)), out _);
    decoder.TryDecode(new(0, new byte[] { 5, 8, 0, 0, 0x10, 1, 0xF4, 0xFF }), out _);
    // Tag 3, long forward copy of eight at offset +8, followed by the explicit end.
    decoder.TryDecode(new(0, _Packet(8, 0x83, 0x3C, 0, 0, 0xC0, 7, 0xFF)), out var frame);
    for (var i = 0; i < frame.PixelData.Length; i += 3)
      Assert.That(frame.PixelData[i], Is.EqualTo(4), $"pixel {i / 3}");
  }

  [Test]
  public void Method8LongBackCopyUsesAlternativeLengthCoding() {
    var decoder = GdvVideoDecoder.Create(_Stream(16));
    // Literal then tag 3, 10xxxxxx form: 14+1 pixels, high offset nibble F, low FF.
    decoder.TryDecode(new(0, _Packet(8, 0xF8, 1, 0, 0, 7, 0x81, 0xFF)), out var frame);
    for (var i = 0; i < frame.PixelData.Length; i += 3)
      Assert.That(frame.PixelData[i], Is.EqualTo(28), $"pixel {i / 3}");
  }

  [TestCase(4)]
  [TestCase(7)]
  [TestCase(9)]
  public void UnknownMethodsRefuse(int method) {
    var decoder = GdvVideoDecoder.Create(_Stream());
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, _Packet((byte)method)), out _));
  }

  [Test]
  public void TruncatedAndOversizedRunsRefuse() {
    var decoder = GdvVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 2, 0 }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(2, 0x40, 0xF0)), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(2, 0x40, 0xFF, 0xFF)), out _));
    Assert.Throws<NotSupportedException>(() => GdvVideoDecoder.Create(_Stream(depth: 16)));
  }
}
