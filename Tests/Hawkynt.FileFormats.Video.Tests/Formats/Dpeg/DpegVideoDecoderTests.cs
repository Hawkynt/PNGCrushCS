using System;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Dpeg;

[TestFixture]
public sealed class DpegVideoDecoderTests {

  [Test]
  [Category("Unit")]
  public void GivenScaledIntraAndNewPalette_WhenDecoded_ThenPaletteTakesEffectOnThatFrame() {
    var decoder = _Decoder();
    var indices = Enumerable.Repeat((byte)1, 32).ToArray();
    indices[1] = 2;
    var scaled = _Intra(indices);
    Assert.That(decoder.TryDecode(new(0, scaled, IsKeyFrame: true), out var first), Is.True);
    Assert.That(first.PixelData.AsSpan()[..12].ToArray(), Is.EqualTo(new byte[] { 4, 0, 0, 4, 0, 0, 8, 0, 0, 8, 0, 0 }));

    var replacement = _Intra(Enumerable.Repeat((byte)1, 64).ToArray());
    replacement[3] = 0;
    replacement[4] = 63;
    Assert.That(decoder.TryDecode(new(0, replacement, IsKeyFrame: true), out var second), Is.True);
    Assert.That(second.PixelData.AsSpan()[..3].ToArray(), Is.EqualTo(new byte[] { 0, 255, 0 }));
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0, 0 }), out var inter), Is.True);
    Assert.That(inter.PixelData.ToArray(), Is.EqualTo(second.PixelData.ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void GivenTwoTiles_WhenMotionOffsetsCrossTileBoundary_ThenReadOnlyPreviousPicture() {
    var decoder = _Decoder(16, 8);
    var indices = Enumerable.Range(0, 128).Select(i => (byte)(i % 16 < 8 ? 1 : 2)).ToArray();
    decoder.TryDecode(new(0, _Intra(indices), IsKeyFrame: true), out _);
    // Signed displacement +8 for the left tile, -8 for the right tile.
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0, 8, 0x3F, 0xF8 }), out var image), Is.True);
    var expected = Enumerable.Range(0, 128).Select(i => (byte)(i % 16 < 8 ? 2 : 1)).ToArray();
    Assert.That(image.PixelData.ToArray(), Is.EqualTo(_Rgb(expected)));
  }

  [TestCase(0x40)]
  [TestCase(0x80)]
  [Category("Unit")]
  public void GivenMixedLiteralAndPredictedRun_WhenDecoded_ThenOnlyFirstIndexChanges(int opcode) {
    var decoder = _Decoder();
    var indices = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
    decoder.TryDecode(new(0, _Intra(indices), IsKeyFrame: true), out _);
    byte[] coded = opcode == 0x40 ? [0x40, 0, 0, 0, 9, 63] : [0x80, 0, 0, 0, 0, 9, 62];
    Assert.That(decoder.TryDecode(new(0, coded), out var image), Is.True);
    indices[0] = 9;
    Assert.That(image.PixelData.ToArray(), Is.EqualTo(_Rgb(indices)));
  }

  [Test]
  [Category("Unit")]
  public void GivenRawScaledFillAndDeltaTiles_WhenDecoded_ThenExpandAndClamp() {
    var decoder = _Decoder();
    decoder.TryDecode(new(0, _Intra(new byte[64]), IsKeyFrame: true), out _);
    var raw = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
    decoder.TryDecode(new(0, new byte[] { 0xFF }.Concat(raw).ToArray()), out var rawImage);
    Assert.That(rawImage.PixelData.ToArray(), Is.EqualTo(_Rgb(raw)));
    var small = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
    decoder.TryDecode(new(0, new byte[] { 0xCF }.Concat(small).ToArray()), out var scaledImage);
    var scaled = Enumerable.Range(0, 64).Select(i => small[(i / 8 / 2) * 4 + i % 8 / 2]).ToArray();
    Assert.That(scaledImage.PixelData.ToArray(), Is.EqualTo(_Rgb(scaled)));
    decoder.TryDecode(new(0, new byte[] { 0xC0, 254 }), out var filled);
    Assert.That(filled.PixelData.ToArray(), Is.EqualTo(_Rgb(Enumerable.Repeat((byte)254, 64).ToArray())));
    decoder.TryDecode(new(0, new byte[] { 0xC1, 0, 0, 0, 10 }), out var delta);
    Assert.That(delta.PixelData.ToArray(), Is.EqualTo(_Rgb(Enumerable.Repeat((byte)255, 64).ToArray())));
  }

  [Test]
  [Category("Unit")]
  public void GivenInvalidInter_WhenRejected_ThenReferencePictureIsUnchanged() {
    var decoder = _Decoder();
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0, 0 }), out _));
    var indices = Enumerable.Repeat((byte)3, 64).ToArray();
    decoder.TryDecode(new(0, _Intra(indices), IsKeyFrame: true), out _);
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, new byte[] { 0xC3 }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0xFF, 1 }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0x3F, 0xFF }), out _));
    decoder.TryDecode(new(0, new byte[] { 0, 0 }), out var image);
    Assert.That(image.PixelData.ToArray(), Is.EqualTo(_Rgb(indices)));
  }

  private static DpegVideoDecoder _Decoder(int width = 8, int height = 8)
    => DpegVideoDecoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("dpeg"),
      Width = width, Height = height, BitsPerPixel = 8,
    });

  private static byte[] _Intra(byte[] indices) {
    var payload = new byte[768 + indices.Length];
    for (var i = 0; i < 256; ++i)
      payload[3 * i] = (byte)(i & 63);
    indices.CopyTo(payload, 768);
    return payload;
  }

  private static byte[] _Rgb(byte[] indices)
    => indices.SelectMany(i => new byte[] { (byte)(((i & 63) << 2) | ((i & 63) >> 4)), 0, 0 }).ToArray();
}
