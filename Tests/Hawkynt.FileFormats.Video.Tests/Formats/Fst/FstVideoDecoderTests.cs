using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Codecs;

namespace FileFormat.Fst.Tests;

[TestFixture]
[Category("Unit")]
public sealed class FstVideoDecoderTests {

  private static FstVideoDecoder _Decoder() => FstVideoDecoder.Create(new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FSTV"), Width = 4, Height = 8,
  });

  [Test]
  public void GivenLiteralAndPalette_WhenPaletteChanges_ThenTheSameIndicesUseTheNewPalette() {
    var decoder = _Decoder();
    // Palette present, changed block, literal mode; bottom block row is not drawn.
    var first = new byte[3 + 768 + 16];
    first[0] = 3;
    first[2] = 0xc0;
    first[3 + 3] = 63;
    first.AsSpan(3 + 768).Fill(1);
    Assert.That(decoder.TryDecode(new(0, first), out var frame), Is.True);
    Assert.That(frame.PixelData.ToArray(), Is.EqualTo(Enumerable.Repeat((byte)1, 16).Concat(new byte[16]).ToArray()));
    Assert.That(frame.Palette.Span[3], Is.EqualTo(255));

    var next = new byte[3 + 768];
    next[0] = 2;
    next[2] = 0x80; // new palette, unchanged block
    next[3 + 4] = 63;
    Assert.That(decoder.TryDecode(new(0, next), out var updated), Is.True);
    Assert.Multiple(() => {
      Assert.That(updated.PixelData.ToArray(), Is.EqualTo(frame.PixelData.ToArray()));
      Assert.That(updated.Palette.Span[3], Is.Zero);
      Assert.That(updated.Palette.Span[4], Is.EqualTo(255));
      Assert.That(frame.Palette.Span[3], Is.EqualTo(255), "Previously returned palettes are immutable snapshots.");
    });
  }

  [Test]
  public void GivenTwoColors_WhenDecoded_ThenMaskSelectsInRasterOrder() {
    var decoder = _Decoder();
    // No palette, changed block, BTC mode, little-endian 0x8001 selection mask.
    Assert.That(decoder.TryDecode(new(0, new byte[] { 3, 0, 0x60, 2, 7, 1, 0x80 }), out var frame), Is.True);
    var expected = Enumerable.Repeat((byte)2, 16).Concat(new byte[16]).ToArray();
    expected[0] = expected[15] = 7;
    Assert.That(frame.PixelData.ToArray(), Is.EqualTo(expected));
  }

  [TestCase(new byte[] { 3, 0, 0xc0 })]
  [TestCase(new byte[] { 3, 0, 0x40, 1 })]
  [TestCase(new byte[] { 255, 255, 0 })]
  public void GivenTruncatedBlock_WhenDecoded_ThenControlledErrorIsReported(byte[] data) {
    var decoder = _Decoder();
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, data), out _));
  }
}
