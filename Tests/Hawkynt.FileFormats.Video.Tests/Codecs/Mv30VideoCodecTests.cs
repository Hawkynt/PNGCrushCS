using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class Mv30VideoCodecTests {

  private static MediaStreamInfo _Stream(int width = 16, int height = 16, string tag = "MV30") => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
    Width = width, Height = height, BitsPerPixel = 24,
  };

  // Quality 100, key, two mode bytes (six neutral blocks), zero coefficients.
  private static readonly byte[] _Neutral = [100, 0, 0, 0, 2, 0, 0, 0, 0, 0];
  // Motion-only macroblock; one zero vector pair (000001), zero row coefficients and row flag.
  private static readonly byte[] _Copy = [100, 0, 1, 0, 0, 0, 1, 0, 0x11, 0x04, 0, 0, 0];

  [Test]
  [Category("Unit")]
  public void NeutralKeyPictureAndMotionOnlyPicture() {
    var decoder = Mv30VideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Neutral), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    Assert.That(frame.PixelData, Is.EqualTo(Enumerable.Repeat((byte)128, 384)));
    Assert.That(decoder.TryDecode(new(0, _Copy), out var copied), Is.True);
    Assert.That(copied.PixelData, Is.EqualTo(frame.PixelData));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out var repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(frame.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void InterRequiresReferenceAndTruncationIsRefused() {
    var decoder = Mv30VideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Copy), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Neutral[..^1]), out _));
    Assert.That(decoder.TryDecode(new(0, _Neutral), out _), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void BothTagsAreRegistered() {
    foreach (var tag in new[] { "mv30", "MV30" }) {
      Assert.That(VideoFormatRegistry.CanDecode(_Stream(tag: tag)), Is.True);
      Assert.That(VideoFormatRegistry.CreateDecoder(_Stream(tag: tag)), Is.InstanceOf<Mv30VideoDecoder>());
    }
  }

  [TestCase(1, 1)]
  [TestCase(17, 19)]
  [TestCase(32, 16)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void ConstantPictureRoundTripsAtQuality100(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = Mv30VideoEncoder.Create(stream, 100);
    var decoder = Mv30VideoDecoder.Create(encoder.DescribeStream());
    var data = Enumerable.Repeat((byte)144, width * height + 2 * ((width + 1) / 2) * ((height + 1) / 2)).ToArray();
    var source = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = data };
    Assert.That(encoder.TryEncode(source, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(data));
    Assert.That(encoder.TryEncode(source, 1, out packet), Is.True);
    Assert.That(decoder.TryDecode(packet, out frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void NonzeroMotionVectorsSwapMacroblocks() {
    var decoder = Mv30VideoDecoder.Create(_Stream(32, 16));
    // First macroblock is neutral; second has four DC-only luma blocks of value 136.
    byte[] key = [100, 0, 0, 0, 3, 0, 0, 0x50, 5, 0, 4, 248, 0, 64];
    // Two motion-only macroblocks, with x offsets +16 and -16 respectively.
    byte[] inter = [100, 0, 1, 0, 0, 0, 2, 0, 0x33, 224, 1, 208, 0, 0, 0, 0];
    Assert.That(decoder.TryDecode(new(0, key), out var first), Is.True);
    Assert.That(first.PixelData.Take(32), Is.EqualTo(Enumerable.Repeat((byte)128, 16).Concat(Enumerable.Repeat((byte)136, 16))));
    Assert.That(decoder.TryDecode(new(0, inter), out var second), Is.True);
    Assert.That(second.PixelData.Take(32), Is.EqualTo(Enumerable.Repeat((byte)136, 16).Concat(Enumerable.Repeat((byte)128, 16))));
  }

  [Test]
  [Category("Unit")]
  public void EncoderMovesMatchingMacroblocksAndCodesTheChangedOneIntra() {
    var stream = _Stream(48, 16);
    var encoder = Mv30VideoEncoder.Create(stream, 100);
    var decoder = Mv30VideoDecoder.Create(encoder.DescribeStream());
    var first = new byte[48 * 16 * 3 / 2];
    var next = new byte[first.Length];
    Array.Fill(first, (byte)128);
    Array.Fill(next, (byte)128);
    var random = new Random(1457);
    for (var y = 0; y < 16; ++y) {
      for (var x = 0; x < 32; ++x)
        first[y * 48 + x] = (byte)random.Next(32, 224);
      first.AsSpan(y * 48, 16).CopyTo(next.AsSpan(y * 48 + 16));
      first.AsSpan(y * 48 + 16, 16).CopyTo(next.AsSpan(y * 48));
      next.AsSpan(y * 48 + 32, 16).Fill(144);
    }

    Assert.That(encoder.TryEncode(new() { Width = 48, Height = 16, Format = PixelFormat.Yuv420P8, PixelData = first }, 0, out var key), Is.True);
    Assert.That(decoder.TryDecode(key, out var reference), Is.True);
    Assert.That(encoder.TryEncode(new() { Width = 48, Height = 16, Format = PixelFormat.Yuv420P8, PixelData = next }, 1, out var inter), Is.True);
    Assert.That(inter.IsKeyFrame, Is.False);
    Assert.That(inter.Data.Span[8], Is.EqualTo(0x33), "two moved macroblocks, one intra macroblock");
    Assert.That(decoder.TryDecode(inter, out var result), Is.True);
    for (var y = 0; y < 16; ++y) {
      Assert.That(result.PixelData.AsSpan(y * 48, 16).ToArray(), Is.EqualTo(reference.PixelData.AsSpan(y * 48 + 16, 16).ToArray()));
      Assert.That(result.PixelData.AsSpan(y * 48 + 16, 16).ToArray(), Is.EqualTo(reference.PixelData.AsSpan(y * 48, 16).ToArray()));
      Assert.That(result.PixelData.AsSpan(y * 48 + 32, 16).ToArray(), Is.EqualTo(Enumerable.Repeat((byte)144, 16)));
    }
  }

  [TestCase(2)]
  [TestCase(3)]
  [Category("Unit")]
  public void ReducedAndFullDctModesDecodeHorizontalFrequency(int mode) {
    var decoder = Mv30VideoDecoder.Create(_Stream());
    // DC=0, horizontal frequency=32, all remaining coefficients zero.
    byte[] packet = mode == 2
      ? [100, 0, 0, 0, 2, 0, 2, 0, 0, 4, 3, 192, 2]
      : [100, 0, 0, 0, 2, 0, 3, 0, 0, 64, 3, 192, 29, 64];
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    byte[] expected = [134, 133, 131, 129, 126, 124, 122, 122];
    for (var y = 0; y < 8; ++y)
      Assert.That(frame.PixelData.Skip(y * 16).Take(8), Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void PredictedDcResidualAndInvalidMotionPreserveReference() {
    var decoder = Mv30VideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Neutral), out _), Is.True);
    // Zero vector, mode 1 in the first luma block, DC residual 64 at quality 100.
    byte[] residual = [100, 0, 1, 0, 2, 0, 1, 0, 1, 1, 0, 4, 0, 4, 3, 224, 0];
    Assert.That(decoder.TryDecode(new(0, residual), out var frame), Is.True);
    Assert.That(frame.PixelData.Take(16), Is.EqualTo(Enumerable.Repeat((byte)136, 8).Concat(Enumerable.Repeat((byte)128, 8))));
    // A +16 horizontal vector points outside this 16x16 reference.
    byte[] invalid = [100, 0, 1, 0, 0, 0, 1, 0, 0x11, 224, 0, 0, 0, 0];
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, invalid), out _));
    Assert.That(decoder.TryDecode(new(0, _Copy), out var repeated), Is.True);
    Assert.That(repeated.PixelData, Is.EqualTo(frame.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void QualityIsCarriedInThePacket() {
    var stream = _Stream();
    var source = new RawImage { Width = 16, Height = 16, Format = PixelFormat.Yuv420P8, PixelData = Enumerable.Repeat((byte)141, 384).ToArray() };
    foreach (var quality in new[] { 25, 100 }) {
      var encoder = Mv30VideoEncoder.Create(stream, quality);
      Assert.That(encoder.TryEncode(source, 0, out var packet), Is.True);
      Assert.That(packet.Data.Span[0], Is.EqualTo(quality));
      var decoder = Mv30VideoDecoder.Create(encoder.DescribeStream());
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.PixelData[0], Is.EqualTo(quality == 25 ? 140 : 141));
    }
  }
}
