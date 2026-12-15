using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
[Category("Unit")]
public sealed class BmvVideoCodecTests {

  private const int _PIXELS = 640 * 429;

  private static MediaStreamInfo _Stream(int width = 640) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("BMVV"),
    CodecId = "bmv_video", Width = width, Height = 429, BitsPerPixel = 8,
    FrameRate = new(12, 1), TimeBase = new(1, 12),
  };

  [Test]
  public void LiteralAndFillShareCodeByteAcrossLiteralData() {
    var decoder = BmvVideoDecoder.Create(_Stream());
    // Two literal pixels, then a fill for the rest. The second code starts in the
    // high nibble of 0x27, before the two literal bytes.
    byte[] data = [3, 0x27, 11, 42, 0x33, 0x03, 0x20, 0x81];
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.That(frame.PixelData[0], Is.EqualTo(11));
    Assert.That(frame.PixelData.Skip(1).All(p => p == 42), Is.True);

    // One full-canvas copy, offset zero, with a replacement palette.
    var palette = new byte[768];
    palette[42 * 3] = 123;
    byte[] delta = [0x0A, .. palette, 2, 0, 1, 18, 8];
    Assert.That(decoder.TryDecode(new(0, delta), out var recolored), Is.True);
    Assert.Multiple(() => {
      Assert.That(recolored.PixelData, Is.EqualTo(frame.PixelData));
      Assert.That(recolored.Palette![42 * 3], Is.EqualTo(123));
      Assert.That(frame.Palette![42 * 3], Is.Zero);
    });
  }

  [Test]
  public void ReverseLiteralUsesReferenceCursorConvention() {
    var decoder = BmvVideoDecoder.Create(_Stream());
    var pixels = new byte[_PIXELS];
    pixels[0] = 17;
    pixels[1] = 29;
    pixels[^1] = 71;
    byte[] data = [6, 0xFF, 0xFF, .. pixels, 8, 18, 1, 0, 3];
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.PixelData[0], Is.EqualTo(29));
      Assert.That(frame.PixelData[^2], Is.EqualTo(71));
      Assert.That(frame.PixelData[^1], Is.Zero);
    });
  }

  [Test]
  public void EncoderWritesIndependentIndexedFramesAndRegistryFindsBoth() {
    var stream = _Stream();
    Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<BmvVideoDecoder>());
    Assert.That(VideoFormatRegistry.CreateEncoder(stream), Is.InstanceOf<BmvVideoEncoder>());
    var encoder = BmvVideoEncoder.Create(stream);
    var pixels = new byte[_PIXELS];
    var palette = new byte[768];
    var random = new Random(1243);
    random.NextBytes(pixels);
    random.NextBytes(palette);
    var input = new RawImage { Width = 640, Height = 429, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = palette, PaletteCount = 256 };
    Assert.That(encoder.TryEncode(input, 9, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    var decoder = BmvVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var result), Is.True);
    Assert.Multiple(() => {
      Assert.That(result.PixelData, Is.EqualTo(pixels));
      Assert.That(result.Palette, Is.EqualTo(palette));
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(9));
    });
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out var repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(pixels));
  }

  [TestCase(new byte[] { 0x23 })]
  [TestCase(new byte[] { 0x13, 0 })]
  [TestCase(new byte[] { 0x0B, 0 })]
  [TestCase(new byte[] { 0x06, 0 })]
  [TestCase(new byte[] { 3, 0 })]
  [TestCase(new byte[] { 3, 3, 0, 1, 18, 8 })]
  public void MalformedPacketIsRefused(byte[] data) {
    var decoder = BmvVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, data), out _));
  }

  [Test]
  public void UnsupportedGeometryIsRefused() {
    Assert.Throws<NotSupportedException>(() => BmvVideoDecoder.Create(_Stream(639)));
    Assert.Throws<NotSupportedException>(() => BmvVideoEncoder.Create(_Stream(639)));
  }
}
