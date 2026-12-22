using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests;

[TestFixture]
public sealed class BeamVbVideoTests {
  private static MediaStreamInfo _Stream(int width = 8, int height = 8) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VBV1"),
    Width = width, Height = height, BitsPerPixel = 8,
  };

  [Test]
  public void LiteralFillPatternAndSkipAreDecodedInRasterOrder() {
    var decoder = BeamVbVideoDecoder.Create(_Stream());
    // Four blocks: literal, fill, two-color pattern 0x0660, skip.
    byte[] packet = [8, 0, 26, 0, 0, 0, 0x6C, 0,
      1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16,
      17, 0, 18, 19];
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] {
      1,2,3,4,17,17,17,17, 5,6,7,8,17,17,17,17,
      9,10,11,12,17,17,17,17, 13,14,15,16,17,17,17,17,
      18,18,18,18,0,0,0,0, 18,19,19,18,0,0,0,0,
      18,19,19,18,0,0,0,0, 18,18,18,18,0,0,0,0,
    }));
  }

  [Test]
  public void MotionPaletteAndRepeatUseThePreviousPicture() {
    var decoder = BeamVbVideoDecoder.Create(_Stream(8, 4));
    Assert.That(decoder.TryDecode(new(0, new byte[] {8,0,7,0,0,0,0xA0,3,7}), out _), Is.True);
    // Left block copies four pixels right; right block skips.
    Assert.That(decoder.TryDecode(new(0, new byte[] {24,0,6,0,0,0,0x40,4,9,0,0,0,7,1,11,22,33}), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo(7));
    Assert.That(frame.Palette!.AsSpan(21,3).ToArray(), Is.EqualTo(new byte[] {11,22,33}));
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out var repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(frame.PixelData));
    Assert.That(repeat.Palette, Is.EqualTo(frame.Palette));
  }

  [TestCase(4,4)]
  [TestCase(12,8)]
  [TestCase(1920,1080)]
  public void IndexedKeyAndDeltaFramesRoundTrip(int width, int height) {
    var encoder = BeamVbVideoEncoder.Create(_Stream(width,height));
    var decoder = BeamVbVideoDecoder.Create(encoder.DescribeStream());
    var pixels = new byte[width*height];
    new Random(1199).NextBytes(pixels);
    var palette = Enumerable.Range(0,768).Select(i => (byte)i).ToArray();
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = palette, PaletteCount = 256 };
    Assert.That(encoder.TryEncode(image, 0, out var first), Is.True);
    Assert.That(first.IsKeyFrame, Is.True);
    Assert.That(decoder.TryDecode(first, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(pixels));
    Assert.That(decoded.Palette, Is.EqualTo(palette));
    pixels[0] ^= 255;
    Assert.That(encoder.TryEncode(image, 1, out var second), Is.True);
    Assert.That(decoder.TryDecode(second, out decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(pixels));
    Assert.That(decoded.Palette, Is.EqualTo(palette));
  }

  [Test]
  public void MalformedPacketsDoNotChangeReference() {
    var decoder = BeamVbVideoDecoder.Create(_Stream(4,4));
    Assert.That(decoder.TryDecode(new(0, new byte[] {8,0,6,0,0,0,0x80,42}), out _), Is.True);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] {8,0,5,0,0,0,0x40}), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] {8,0,6,0,0,0,0xC0,0xC0}), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] {16,0,6,0,0,0,255,2}), out _));
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out var repeat), Is.True);
    Assert.That(repeat.PixelData, Is.All.EqualTo(42));
  }


  [Test]
  public void GlobalMotionAndPredictedPatternsUseTheSameReference() {
    var decoder = BeamVbVideoDecoder.Create(_Stream(8,4));
    Assert.That(decoder.TryDecode(new(0, new byte[] {8,0,7,0,0,0,0xA0,3,7}), out _), Is.True);
    // Global x=4. Left block uses pattern method 1: set bits become 9, other bits are previous.
    // Right block adds local x=-4 so its source remains the right block.
    Assert.That(decoder.TryDecode(new(0, new byte[] {9,0,4,0,0,0,8,0,0,0,0xD0,0x40,9,0x0C}), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] {
      7,7,7,7,7,7,7,7, 7,9,9,7,7,7,7,7,
      7,9,9,7,7,7,7,7, 7,7,7,7,7,7,7,7,
    }));
    // Method 2 keeps the set bits instead, and paints the rest.
    Assert.That(decoder.TryDecode(new(0, new byte[] {8,0,7,0,0,0,0xC0,0x80,5}), out frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] {
      5,5,5,5,7,7,7,7, 5,9,9,5,7,7,7,7,
      5,9,9,5,7,7,7,7, 5,5,5,5,7,7,7,7,
    }));
  }

  [Test]
  public void PeriodicKeyFrameCanBeDecodedWithoutEarlierPackets() {
    var encoder = BeamVbVideoEncoder.Create(_Stream(4,4));
    var image = new RawImage { Width = 4, Height = 4, Format = PixelFormat.Indexed8,
      PixelData = new byte[16], Palette = new byte[768], PaletteCount = 256 };
    CodedPacket packet = default;
    for (var i = 0; i <= 12; ++i) {
      Assert.That(encoder.TryEncode(image, i, out packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.EqualTo(i is 0 or 12), $"frame {i}");
    }
    var decoder = BeamVbVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(image.PixelData));
    Assert.That(decoded.Palette, Is.EqualTo(image.Palette));
    Assert.That(decoded.HasAlpha, Is.False);
  }

  [TestCase(0,4)]
  [TestCase(5,4)]
  [TestCase(4,5)]
  public void InvalidGeometryIsRefused(int width, int height) {
    Assert.Throws<NotSupportedException>(() => BeamVbVideoDecoder.Create(_Stream(width,height)));
    Assert.Throws<NotSupportedException>(() => BeamVbVideoEncoder.Create(_Stream(width,height)));
  }

  [TestCase("VBV1", 16, false)]
  [TestCase("VBV1", 16, true)]
  [TestCase("FCPK", 8, false)]
  [TestCase("FCPK", 8, true)]
  public void RegistryCanWriteBothSiffPictureFamilies(string tag, int depth, bool useOptionalField) {
    var fcp = tag == "FCPK";
    var fcpFlags = new byte[] { 0, useOptionalField ? (byte)0x20 : (byte)0 };
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
      Width = 8, Height = 4, BitsPerPixel = depth, FrameRate = new(25, 1),
      CodecPrivateData = fcp ? fcpFlags : default,
    };
    Assert.That(VideoFormatRegistry.CanEncode(stream), Is.True);
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var image = depth == 8
      ? new RawImage { Width = 8, Height = 4, Format = PixelFormat.Indexed8, PixelData = new byte[32],
        Palette = [255, 0, 0], PaletteCount = 1 }
      : new RawImage { Width = 8, Height = 4, Format = PixelFormat.Rgb24,
        PixelData = Enumerable.Range(0, 96).Select(i => (byte)(i % 3 == 0 ? 255 : 0)).ToArray() };
    CodedPacket first;
    var indexedWords = !fcp && useOptionalField;
    var encoded = indexedWords
      ? ((BeamVbVideoEncoder)encoder).TryEncode(image, 0, BeamRgb555ColorCoding.Palette, out first)
      : encoder.TryEncode(image, 0, out first);
    Assert.That(encoded, Is.True);
    var description = encoder.DescribeStream();
    var decoder = BeamVideoDecoder.Create(description);
    Assert.That(decoder.TryDecode(first, out var result), Is.True);
    Assert.Multiple(() => {
      Assert.That(description.Codec, Is.EqualTo(stream.Codec));
      Assert.That(description.BitsPerPixel, Is.EqualTo(depth));
      Assert.That(result.PixelData, Is.EqualTo(image.PixelData));
      Assert.That(first.Duration, Is.EqualTo(40));
      if (fcp) {
        Assert.That(description.CodecPrivateData.ToArray(), Is.EqualTo(fcpFlags));
        Assert.That(result.Palette?.Take(3), Is.EqualTo(image.Palette));
      } else
        Assert.That((BinaryPrimitives.ReadUInt16LittleEndian(first.Data.Span) & 16) != 0, Is.EqualTo(indexedWords));
    });

    var changedDuration = fcp ? (ushort)0 : (ushort)65;
    Assert.That(((BeamVbVideoEncoder)encoder).TryEncode(image, 40, BeamRgb555ColorCoding.Direct,
      out var repeated, changedDuration), Is.True);
    Assert.That(repeated.IsKeyFrame, Is.False);
    Assert.That(repeated.Duration, Is.EqualTo(fcp ? 100 : 65));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(fcp ? repeated.Data.Span[2..] : repeated.Data.Span[^2..]),
      Is.EqualTo(changedDuration));
    Assert.That(decoder.TryDecode(repeated, out var decodedRepeat), Is.True);
    Assert.That(decodedRepeat.PixelData, Is.EqualTo(image.PixelData));
  }
}
