using System;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Defcon5;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class Defcon5VideoEncoderTests {

  internal static MediaStreamInfo Requested(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, CodecId = "defcon5", Width = width, Height = height,
  };

  /// <summary>A paletted picture with flat areas, a gradient, colour-zero specks and noise.</summary>
  internal static RawImage Picture(int width, int height, int seed, byte[]? palette = null) {
    var random = new Random(seed);
    var pixels = new byte[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        pixels[y * width + x] = ((x / 16 + y / 16 + seed) % 5) switch {
          0 => (byte)(1 + seed % 7),
          1 => (byte)((x + y) & 0xFF),
          2 => 0,
          3 => (byte)random.Next(256),
          _ => (byte)200,
        };
    if (palette == null) {
      palette = new byte[768];
      for (var i = 0; i < 768; ++i)
        palette[i] = ChannelScaling.Expand6((i * 7 + seed) % 64);
    }
    return new() { Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = 256 };
  }

  internal static byte[] Encode(int width, int height, params RawImage[] frames) {
    var encoder = VideoFormatRegistry.CreateEncoder(Requested(width, height));
    Assert.That(encoder, Is.InstanceOf<Defcon5VideoEncoder>());
    var packets = frames.Select((frame, i) => {
      Assert.That(encoder.TryEncode(frame, i, out var packet), Is.True);
      return packet with { PresentationTimestamp = null, DecodeTimestamp = null };
    }).ToArray();
    return VideoFormatRegistry.Mux(VideoFormat.Defcon5, [encoder.DescribeStream()], packets);
  }

  [TestCase(8, 8)]
  [TestCase(64, 40)]
  [TestCase(320, 200)]
  [Category("Unit")]
  public void IndexedPicturesRoundTripExactlyThroughTheMuxedFile(int width, int height) {
    var frames = new[] { Picture(width, height, 1), Picture(width, height, 2), Picture(width, height, 2) };
    var file = Encode(width, height, frames);
    var container = Defcon5Container.FromBytes(file);
    var stream = Defcon5Container.Streams(container).Single();
    var decoder = Defcon5VideoDecoder.Create(stream);
    var packets = Defcon5Container.ReadPackets(container).ToArray();
    Assert.That(packets, Has.Length.EqualTo(frames.Length));
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var decoded), Is.True);
      Assert.That(decoded.PixelData, Is.EqualTo(frames[i].PixelData), $"frame {i}");
      Assert.That(decoded.ToRgb24(), Is.EqualTo(frames[i].ToRgb24()), $"frame {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void FreshHeaderUsesTheWholePaletteAsUpdateRangeAndTheGameSquareSizes() {
    var file = Encode(320, 200, Picture(320, 200, 3));
    Assert.Multiple(() => {
      Assert.That(BitConverter.ToUInt16(file, 0), Is.EqualTo(1));
      Assert.That(BitConverter.ToUInt16(file, 2), Is.EqualTo(40));
      Assert.That(BitConverter.ToUInt16(file, 4), Is.EqualTo(25));
      Assert.That(BitConverter.ToUInt16(file, 6), Is.Zero);
      Assert.That(BitConverter.ToUInt16(file, 12), Is.Zero);
      Assert.That(BitConverter.ToUInt16(file, 14), Is.EqualTo(256));
      Assert.That(file.AsSpan(784, 6).ToArray(), Is.EqualTo(new byte[] { 5, 32, 16, 8, 4, 2 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void FlatPictureIsPaintedWithSquaresInsteadOfLiterals() {
    var pixels = Enumerable.Repeat((byte)9, 320 * 200).ToArray();
    var picture = Defcon5VideoEncoder.EncodePicture(pixels, 320, 200, Defcon5VideoEncoder.SquareSizes);
    // 60 squares of 32 and 20 of 16 cover it: two bytes each plus the terminators.
    Assert.That(picture.Length, Is.LessThan(200));
    Assert.That(Defcon5Picture.DecodeIndices(picture, 320, 200, Defcon5VideoEncoder.SquareSizes), Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void SquaresAreNotPlacedWhereTheirOffsetCannotBeStored() {
    // 640x480 lies past the 16-bit pixel-pair offset limit from row 204 on; those rows stay literal.
    var pixels = Enumerable.Repeat((byte)3, 640 * 480).ToArray();
    var picture = Defcon5VideoEncoder.EncodePicture(pixels, 640, 480, Defcon5VideoEncoder.SquareSizes);
    Assert.That(Defcon5Picture.DecodeIndices(picture, 640, 480, Defcon5VideoEncoder.SquareSizes), Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void RgbInputWithFewColoursIsExactAndPaletteIsSentOnlyWhenItChanges() {
    var rgb = new byte[16 * 8 * 3];
    for (var i = 0; i < 16 * 8; ++i) {
      rgb[i * 3] = (byte)(i % 2 == 0 ? 255 : 0);
      rgb[i * 3 + 2] = (byte)(i % 3 == 0 ? 0x41 : 0x82);
    }
    var frame = new RawImage { Width = 16, Height = 8, Format = PixelFormat.Rgb24, PixelData = rgb };
    var encoder = Defcon5VideoEncoder.Create(Requested(16, 8));
    Assert.That(encoder.TryEncode(frame, 0, out var first), Is.True);
    Assert.That(encoder.TryEncode(frame, 1, out var second), Is.True);
    Assert.That(BitConverter.ToUInt16(first.Data.Span[2..]), Is.EqualTo(256));
    Assert.That(BitConverter.ToUInt16(second.Data.Span[2..]), Is.Zero);
    var decoder = Defcon5VideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(first, out var a), Is.True);
    Assert.That(decoder.TryDecode(second, out var b), Is.True);
    Assert.That(a.ToRgb24(), Is.EqualTo(rgb));
    Assert.That(b.ToRgb24(), Is.EqualTo(rgb));
  }

  [TestCase(12, 8)]
  [TestCase(8, 0)]
  [TestCase(2048, 8)]
  [Category("Unit")]
  public void UnrepresentableGeometryIsRefused(int width, int height)
    => Assert.Throws<NotSupportedException>(() => Defcon5VideoEncoder.Create(Requested(width, height)));

  [Test]
  [Category("Unit")]
  public void OversizedPictureAndWrongFrameAreRefused() {
    var encoder = Defcon5VideoEncoder.Create(Requested(640, 480));
    var noisy = new byte[640 * 480];
    new Random(5).NextBytes(noisy);
    var frame = new RawImage { Width = 640, Height = 480, Format = PixelFormat.Indexed8, PixelData = noisy, Palette = new byte[768], PaletteCount = 256 };
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(frame, 0, out _));
    Assert.Throws<InvalidDataException>(() => encoder.TryEncode(Picture(8, 8, 1), 0, out _));
  }

  [Test]
  [Category("ExternalTool")]
  public void NaGameToolDecodesTheEncodedFilePixelExactly() => VerifyWithNaGameTool();

  /// <summary>The check <see cref="NaGameToolOracle.VerifyEncoder"/> holds this encoder to.</summary>
  internal static void VerifyWithNaGameTool() {
    NaGameToolOracle.RequireAvailable();
    var frames = new[] { Picture(320, 200, 1), Picture(320, 200, 4), Picture(320, 200, 4) };
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".vid");
    try {
      File.WriteAllBytes(path, Encode(320, 200, frames));
      var pictures = NaGameToolOracle.DecodeImageSequence(path, "defcon5");
      Assert.That(pictures, Has.Count.EqualTo(frames.Length));
      for (var i = 0; i < frames.Length; ++i)
        Assert.That(pictures[i].Rgb, Is.EqualTo(frames[i].ToRgb24()), $"frame {i}");
    } finally {
      File.Delete(path);
    }
  }
}
