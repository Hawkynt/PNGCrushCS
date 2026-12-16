using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
[Category("Unit")]
public sealed class DxaVideoTests {
  private static MediaStreamInfo _Stream(int width = 4, int height = 4) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("DEXA"),
    Width = width, Height = height, BitsPerPixel = 8,
    TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };

  private static byte[] _Packet(byte method, byte[] bytes) {
    using var buffer = new MemoryStream();
    using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, true))
      zlib.Write(bytes);
    var result = new byte[9 + (int)buffer.Length];
    "FRAM"u8.CopyTo(result);
    result[4] = method;
    BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(5), (int)buffer.Length);
    buffer.ToArray().CopyTo(result, 9);
    return result;
  }

  private static byte[] _Block(byte opcode, byte[] data, byte[] motion, byte[] mask) {
    var payload = new byte[13 + data.Length + motion.Length + mask.Length];
    BinaryPrimitives.WriteInt32BigEndian(payload, data.Length);
    BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(4), motion.Length);
    BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(8), mask.Length);
    payload[12] = opcode;
    data.CopyTo(payload, 13);
    motion.CopyTo(payload, 13 + data.Length);
    mask.CopyTo(payload, 13 + data.Length + motion.Length);
    return payload;
  }

  [Test]
  public void RegistryRecognizesDxa() {
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream()), Is.InstanceOf<DxaVideoDecoder>());
    Assert.That(VideoFormatRegistry.CreateEncoder(_Stream()), Is.InstanceOf<DxaVideoEncoder>());
  }

  [TestCase(3)]
  [TestCase(5)]
  public void XorAndRepeatUseTheLastIndicesAndPalette(int method) {
    var decoder = DxaVideoDecoder.Create(_Stream());
    var first = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
    Assert.That(decoder.TryDecode(new(0, _Packet(2, first)), out var original), Is.True);
    Assert.That(decoder.TryDecode(new(0, _Packet((byte)method, Enumerable.Repeat((byte)1, 16).ToArray())), out var changed), Is.True);
    var repeat = new byte[776];
    "CMAP"u8.CopyTo(repeat);
    repeat[4] = 123;
    "NULL"u8.CopyTo(repeat.AsSpan(772));
    Assert.That(decoder.TryDecode(new(0, repeat), out var repeated), Is.True);
    Assert.That(repeated.PixelData, Is.EqualTo(first.Select(i => (byte)(i ^ 1))));
    Assert.That(repeated.Palette![0], Is.EqualTo(123));
    Assert.That(original.Palette![0], Is.Zero);
    Assert.That(original.PixelData, Is.EqualTo(first));
    Assert.That(changed.PixelData, Is.EqualTo(repeated.PixelData));
  }

  [TestCase(0)]
  [TestCase(5)]
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(3)]
  [TestCase(4)]
  [TestCase(8)]
  [TestCase(10)]
  [TestCase(11)]
  [TestCase(12)]
  [TestCase(13)]
  [TestCase(14)]
  [TestCase(15)]
  [TestCase(32)]
  [TestCase(33)]
  [TestCase(34)]
  public void BlockOpcodesProduceExpectedPixels(int opcode) {
    var decoder = DxaVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, _Packet(2, new byte[16])), out _);
    byte[] data = opcode switch {
      1 => [9], 2 => [9], 3 => Enumerable.Repeat((byte)9, 16).ToArray(),
      8 => [9, 9, 9, 9], >= 10 and <= 15 => [9],
      32 => [0, 9], 33 => [0, 9, 8], 34 => [0, 9, 8, 7], _ => [],
    };
    byte[] motion = opcode == 4 ? [0] : [];
    byte[] mask = opcode switch {
      1 => [0x80, 0], 8 => [0x55], 10 => [0x08], 11 => [0x08],
      12 => [0x08], 13 => [0x08], 14 => [0x08], 15 => [0x08],
      32 => [0, 1], 33 or 34 => [0, 0, 0, 1], _ => [],
    };
    Assert.That(decoder.TryDecode(new(0, _Packet(13, _Block((byte)opcode, data, motion, mask))), out var frame), Is.True);
    var expected = new byte[16];
    if (opcode is 2 or 3 or 8)
      Array.Fill(expected, (byte)9);
    else if (opcode is 1 or 32 or 33 or 34)
      expected[0] = 9;
    else if (opcode is >= 10 and <= 15)
      expected[opcode switch { 12 => 4, 13 or 15 => 8, _ => 12 }] = 9;
    Assert.That(frame.PixelData, Is.EqualTo(expected));
  }

  [Test]
  public void Method12InterleavesBlockOpcodesAndOperands() {
    var decoder = DxaVideoDecoder.Create(_Stream(8, 4));
    decoder.TryDecode(new(0, _Packet(2, new byte[32])), out _);
    // Fill the left block; set only the first pixel of the right block.
    Assert.That(decoder.TryDecode(new(0, _Packet(12, [2, 9, 1, 0x80, 0, 7])), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] {
      9, 9, 9, 9, 7, 0, 0, 0,
      9, 9, 9, 9, 0, 0, 0, 0,
      9, 9, 9, 9, 0, 0, 0, 0,
      9, 9, 9, 9, 0, 0, 0, 0,
    }));
  }

  [Test]
  public void Method12PartitionedReferenceVariantIsAccepted() {
    var decoder = DxaVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, _Packet(2, new byte[16])), out _);
    Assert.That(decoder.TryDecode(new(0, _Packet(12, _Block(2, [9], [], []))), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo(9));
  }

  [Test]
  public void InvalidDeltaDoesNotPoisonReference() {
    var decoder = DxaVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, _Packet(2, new byte[16])), out _);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(12, _Block(4, [], [0x10], []))), out _));
    Assert.That(decoder.TryDecode(new(0, "NULL"u8.ToArray()), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo(0));
  }

  [TestCase(4, 4)]
  [TestCase(1920, 1080)]
  public void EncoderRoundTripsAndRepeats(int width, int height) {
    var encoder = DxaVideoEncoder.Create(_Stream(width, height));
    var decoder = DxaVideoDecoder.Create(encoder.DescribeStream());
    var pixels = new byte[width * height];
    pixels[^1] = 1;
    var image = new RawImage {
      Width = width, Height = height, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = [0, 0, 0, 255, 0, 0], PaletteCount = 2,
    };
    Assert.That(encoder.TryEncode(image, 0, out var first), Is.True);
    Assert.That(first.IsKeyFrame, Is.True);
    Assert.That(decoder.TryDecode(first, out var decoded), Is.True);
    Assert.That(decoded.ToRgb24(), Is.EqualTo(image.ToRgb24()));
    Assert.That(encoder.TryEncode(image, 1, out var repeat), Is.True);
    Assert.That(repeat.Data.ToArray(), Is.EqualTo("NULL"u8.ToArray()));
    Assert.That(decoder.TryDecode(repeat, out decoded), Is.True);
    Assert.That(decoded.ToRgb24(), Is.EqualTo(image.ToRgb24()));
  }

  [Test]
  public void AChangedIndexChoosesXorAndPeriodicKeysCarryThePalette() {
    var encoder = DxaVideoEncoder.Create(_Stream(16, 16));
    var pixels = new byte[256];
    new Random(1262).NextBytes(pixels);
    var palette = Enumerable.Range(0, 768).Select(i => (byte)i).ToArray();
    var picture = new RawImage {
      Width = 16, Height = 16, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = palette, PaletteCount = 256,
    };
    encoder.TryEncode(picture, 0, out var first);
    pixels[0] ^= 1;
    encoder.TryEncode(picture, 1, out var delta);
    Assert.That(delta.IsKeyFrame, Is.False);
    Assert.That(delta.Data.Span[4], Is.EqualTo(3));
    var decoder = DxaVideoDecoder.Create(encoder.DescribeStream());
    decoder.TryDecode(first, out _);
    decoder.TryDecode(delta, out var changed);
    Assert.That(changed.PixelData, Is.EqualTo(pixels));
    for (var i = 2; i < 30; ++i)
      encoder.TryEncode(picture, i, out _);
    encoder.TryEncode(picture, 30, out var key);
    Assert.That(key.IsKeyFrame, Is.True);
    Assert.That(key.Data.Span.StartsWith("CMAP"u8), Is.True);
    DxaVideoDecoder.Create(encoder.DescribeStream()).TryDecode(key, out var seek);
    Assert.That(seek.ToRgb24(), Is.EqualTo(picture.ToRgb24()));
  }

  [Test]
  public void TrueColourConversionUsesTheExistingQuantizer() {
    const int width = 32, height = 16;
    var rgb = new byte[width * height * 3];
    for (var i = 0; i < width * height; ++i) {
      rgb[i * 3] = (byte)i;
      rgb[i * 3 + 1] = (byte)(i >> 8);
      rgb[i * 3 + 2] = 123;
    }
    var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
    var quantized = ColorQuantizer.Quantize(picture.ToBgra32(), width * height, 256);
    var encoder = DxaVideoEncoder.Create(_Stream(width, height));
    encoder.TryEncode(picture, 0, out var packet);
    DxaVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var decoded);
    Assert.That(decoded.PixelData, Is.EqualTo(ColorQuantizer.PackIndices(quantized.Indices, PixelFormat.Indexed8)));
    Assert.That(decoded.Palette!.AsSpan(0, quantized.Palette.Length).ToArray(), Is.EqualTo(quantized.Palette));
  }

  [Test]
  public void OddDimensionsAreRefused() {
    Assert.Throws<NotSupportedException>(() => DxaVideoDecoder.Create(_Stream(5, 4)));
    Assert.Throws<NotSupportedException>(() => DxaVideoEncoder.Create(_Stream(5, 4)));
  }
}
