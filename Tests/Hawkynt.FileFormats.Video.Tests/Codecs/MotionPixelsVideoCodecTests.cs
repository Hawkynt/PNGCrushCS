using System;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class MotionPixelsVideoCodecTests {

  private static MediaStreamInfo _Stream(int width, int height, string tag = "MVI1") => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
    Width = width, Height = height, BitsPerPixel = 16, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1), CodecPrivateData = new byte[] { 5, 0 },
  };

  private static MediaStreamInfo _AviStream(int width, int height, string tag, ushort flags = 4) {
    var format = new byte[40];
    BinaryPrimitives.WriteUInt32LittleEndian(format, 40);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(4), width);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(8), height);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(14), 16);
    BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(16), (tag == "MVI2" ? 0x32690000u : 0x31690000u) | flags);
    return new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag), Handler = CodecTag.FromCharacters(tag),
      Width = width, Height = height, BitsPerPixel = 16, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
      CodecPrivateData = format,
    };
  }

  private static byte[] _Packet(params (int Value, int Bits)[] fields) {
    var bits = new List<int>();
    foreach (var (value, count) in fields)
      for (var i = count - 1; i >= 0; --i)
        bits.Add((value >> i) & 1);
    var result = new byte[(bits.Count + 31) / 32 * 4];
    for (var i = 0; i < bits.Count; ++i)
      result[(i / 32) * 4 + 3 - (i % 32) / 8] |= (byte)(bits[i] << (7 - i % 8));
    return result;
  }

  [TestCase("MVI1")]
  [TestCase("MVI2")]
  [Category("Unit")]
  public void GivenFillWhenDecodedThenRgb555IsExpanded(string tag) {
    var stream = _Stream(2, 1, tag);
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
    var decoder = MotionPixelsVideoDecoder.Create(stream);
    // One small rectangle, offset zero, width two, height one, pure red, no deltas.
    var packet = _Packet((0, 12), (1, 12), (0, 2), (1, 4), (0, 4), (0x7C00, 15), (0, 4));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 255, 0, 0, 255, 0, 0 }));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out var repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(frame.PixelData));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0 }), out _));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(frame.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void GivenNewTreeWhenDecodedThenPreviousTreeIsNotUsed() {
    var decoder = MotionPixelsVideoDecoder.Create(_Stream(2, 1));
    var single = _Packet((0, 12), (0, 12), (1, 4), (0, 15), (8, 4), (1, 18));
    var two = _Packet((0, 12), (0, 12), (2, 4), (0, 15), (1, 4),
      (9, 4), (7, 4), (4, 3), (1, 18), (1, 1));
    Assert.That(decoder.TryDecode(new(0, single), out var first), Is.True);
    Assert.That(first.PixelData, Is.EqualTo(new byte[] { 0, 0, 0, 0, 8, 0 }));
    Assert.That(decoder.TryDecode(new(0, two), out var second), Is.True);
    Assert.That(second.PixelData, Is.EqualTo(new byte[] { 0, 0, 0, 8, 16, 8 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenMaximumNativeChromaDeltasWhenDecodedThenChromaUsesSignedSixBitRange() {
    var decoder = MotionPixelsVideoDecoder.Create(_Stream(13, 1));
    var packet = _Packet((0, 24), (1, 4), (0, 15), (14, 4), (1, 18));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(8 * 3, 3).ToArray(), Is.EqualTo(new byte[] { 255, 165, 255 }));
    Assert.That(frame.PixelData.AsSpan(12 * 3, 3).ToArray(), Is.EqualTo(new byte[] { 255, 115, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenRetainedRectangleWhenDecodedThenOnlyTheFillChanges() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MVI1"),
      Width = 2, Height = 1, CodecPrivateData = new byte[] { 5, 2 },
    };
    var decoder = MotionPixelsVideoDecoder.Create(stream);
    var first = _Packet((0, 24), (0, 12), (1, 12), (0, 2), (1, 4), (0, 4), (0x7C00, 15), (0, 4));
    var second = _Packet((0, 12), (1, 12), (0, 2), (0, 4), (0, 4),
      (0, 12), (1, 12), (1, 2), (0, 4), (0, 4), (0x001F, 15), (0, 4));
    Assert.That(decoder.TryDecode(new(0, first), out _), Is.True);
    Assert.That(decoder.TryDecode(new(0, second), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 255, 0, 0, 0, 0, 255 }));
  }

  [TestCase("MVI1")]
  [TestCase("MVI2")]
  [Category("Unit")]
  public void GivenAviWhenMuxedThenRegistryDecodesItsPackets(string tag) {
    var encoder = VideoFormatRegistry.CreateEncoder(_AviStream(2, 1, tag));
    var pixels = new byte[] { 255, 0, 0, 0, 0, 255 };
    var image = new RawImage { Width = 2, Height = 1, Format = PixelFormat.Rgb24, PixelData = pixels };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [packet]);
    var decoded = VideoFormatRegistry.DecodeFrames(avi).Single();
    Assert.That(decoded.Image.PixelData, Is.EqualTo(pixels));
  }

  [TestCase("MVI1")]
  [TestCase("MVI2")]
  [Category("Unit")]
  public void GivenMatroskaVfwWrapperWhenRemuxedThenCodecAndPacketsArePreserved(string tag) {
    var encoder = VideoFormatRegistry.CreateEncoder(_AviStream(4, 4, tag));
    var pixels = new byte[48];
    for (var i = 0; i < pixels.Length; i += 3)
      pixels[i + (i < 24 ? 0 : 2)] = 255;
    var picture = new RawImage { Width = 4, Height = 4, Format = PixelFormat.Rgb24, PixelData = pixels };
    Assert.That(encoder.TryEncode(picture, 0, out var first), Is.True);
    Assert.That(encoder.TryEncode(picture, 1, out var repeat), Is.True);
    var avi = VideoFormatRegistry.Mux(VideoFormat.Avi, [encoder.DescribeStream()], [first, repeat]);
    var mkv = VideoFormatRegistry.Mux(VideoFormat.Matroska, VideoFormatRegistry.ReadStreams(avi), VideoFormatRegistry.ReadPackets(avi));
    var stream = VideoFormatRegistry.ReadStreams(mkv).Single();
    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters(tag)));
    Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(encoder.DescribeStream().CodecPrivateData.ToArray()));
    var remuxed = VideoFormatRegistry.Mux(VideoFormat.Avi, [stream], VideoFormatRegistry.ReadPackets(mkv));
    Assert.That(VideoFormatRegistry.ReadPackets(remuxed).Select(p => p.Data.ToArray()).ToArray(),
      Is.EqualTo(new[] { first.Data.ToArray(), repeat.Data.ToArray() }));
    foreach (var frame in VideoFormatRegistry.DecodeFrames(remuxed))
      Assert.That(frame.Image.PixelData, Is.EqualTo(pixels));
    Assert.That(VideoFormatRegistry.DecodeFrames(mkv).Count(), Is.EqualTo(2));
  }

  [TestCase("MVI1")]
  [TestCase("MVI2")]
  [Category("Unit")]
  public void GivenVfwIntraFlagAndFillMapWhenDecodedThenRowsAreBottomUp(string tag) {
    var decoder = MotionPixelsVideoDecoder.Create(_AviStream(2, 2, tag));
    var packet = _Packet((1, 1), (0, 12), (2, 12),
      (0, 2), (1, 4), (0, 4), (0x7C00, 15),
      (2, 2), (1, 4), (0, 4), (0x001F, 15), (0, 4));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 0, 0, 255, 0, 0, 255, 255, 0, 0, 255, 0, 0 }));
    var repeat = _Packet((0, 1), (0, 12), (1, 12), (0, 2), (1, 4), (1, 4), (0, 24), (0, 4));
    Assert.That(decoder.TryDecode(new(0, repeat), out var repeated), Is.True);
    Assert.That(repeated.PixelData, Is.EqualTo(frame.PixelData));
    var unsupported = _Packet((1, 1), (0, 24), (1, 4));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, unsupported), out _));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out repeated), Is.True);
    Assert.That(repeated.PixelData, Is.EqualTo(frame.PixelData));
  }

  [TestCase("MVI1")]
  [TestCase("MVI2")]
  [Category("Unit")]
  public void GivenVfwOrientationFlagWhenDecodedThenRowsAreTopDown(string tag) {
    var decoder = MotionPixelsVideoDecoder.Create(_AviStream(2, 2, tag, 0x2004));
    var packet = _Packet((1, 1), (0, 12), (2, 12),
      (0, 2), (1, 4), (0, 4), (0x7C00, 15),
      (2, 2), (1, 4), (0, 4), (0x001F, 15), (0, 4));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 255, 0, 0, 255, 0, 0, 0, 0, 255, 0, 0, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenMismatchedHandlerAndCompressionSuffixWhenCreatedThenItIsRefused() {
    var format = _AviStream(2, 2, "MVI2").CodecPrivateData;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MVI1"),
      Handler = CodecTag.FromCharacters("MVI1"), Width = 2, Height = 2, CodecPrivateData = format,
    };
    Assert.Throws<InvalidDataException>(() => MotionPixelsVideoDecoder.Create(stream));
  }

  [TestCase("MVI1")]
  [TestCase("MVI2")]
  [Category("Unit")]
  public void GivenVfwRgbDeltasWhenDecodedThenFieldsReconstructRgbRamp(string tag) {
    var decoder = MotionPixelsVideoDecoder.Create(_AviStream(4, 4, tag, 0x2000));
    // Origin RGB555 black, one implicit +1 symbol. Nine vertical symbols plus
    // eighteen on odd rows in field zero; eighteen on even rows in field one.
    var packet = _Packet((1, 1), (0, 24), (1, 4), (0, 15), (8, 4), (27, 18), (18, 18));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    var expected = new byte[48];
    for (var y = 0; y < 4; ++y)
      for (var x = 0; x < 4; ++x) {
        var sample = (byte)(((x + y) << 3) | ((x + y) >> 2));
        expected.AsSpan((y * 4 + x) * 3, 3).Fill(sample);
      }
    Assert.That(frame.PixelData, Is.EqualTo(expected));
    // A one-symbol stream still needs the declared number of symbols.
    var shortField = _Packet((1, 1), (0, 24), (1, 4), (0, 15), (8, 4), (26, 18), (18, 18));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, shortField), out _));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(expected));
  }

  [TestCase(0x2200)]
  [TestCase(0x2080)]
  [Category("Unit")]
  public void GivenExtendedVfwMapsWhenDecodedThenSecondChunkAndInterFrameAreIndependent(int flags) {
    var decoder = MotionPixelsVideoDecoder.Create(_AviStream(128, 128, "MVI2", (ushort)flags));
    // Extended intra parameters: RGB, no lowres, smooth, no serial or crop.
    // Two 8192-pixel chunks, each containing one large fill.
    var intra = _Packet((1, 1), (0, 3), (0, 1), (1, 1), (0, 1), (0, 1),
      (1, 8), (0, 8), (0, 13), (127, 8), (63, 8), (0x7C00, 15),
      (1, 8), (0, 8), (0, 13), (127, 8), (63, 8), (0x001F, 15), (0, 4));
    Assert.That(decoder.TryDecode(new(0, intra), out var frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(0, 3).ToArray(), Is.EqualTo(new byte[] { 255, 0, 0 }));
    Assert.That(frame.PixelData.AsSpan(8192 * 3, 3).ToArray(), Is.EqualTo(new byte[] { 0, 0, 255 }));
    // Inter: two empty skip maps; first fill chunk empty, second changes one pixel.
    var inter = _Packet((0, 1), (0, 16), (0, 16), (0, 16), (0, 8), (1, 8),
      (0, 13), (0, 4), (0, 4), (0x03E0, 15), (0, 4));
    Assert.That(decoder.TryDecode(new(0, inter), out frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(0, 3).ToArray(), Is.EqualTo(new byte[] { 255, 0, 0 }));
    Assert.That(frame.PixelData.AsSpan(8192 * 3, 6).ToArray(), Is.EqualTo(new byte[] { 0, 255, 0, 0, 0, 255 }));
  }

  [TestCase(1)]
  [TestCase(2)]
  [TestCase(3)]
  [TestCase(4)]
  [Category("Unit")]
  public void GivenVfwSubsamplingWhenDecodedThenZeroDeltasUseBothFields(int mode) {
    var decoder = MotionPixelsVideoDecoder.Create(_AviStream(4, 4, "MVI1", (ushort)(0x2000 | mode)));
    // A black fill at the origin avoids ambiguity about the RGB-to-YUV table.
    // Field counts: vertical 9/7/7/5, horizontal 6 luma per field plus
    // the chroma positions for each block geometry.
    var first = mode switch { 1 => 19, 2 => 17, 3 => 13, _ => 11 };
    var second = mode == 1 ? 10 : 6;
    var packet = _Packet((1, 1), (0, 24), (1, 4), (0, 15), (7, 4), (first, 18), (second, 18));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[48]));
  }

  [Test]
  [Category("Unit")]
  public void GivenClassicLowResolutionSpanWhenDecodedThenTwoPixelsShareOneDelta() {
    var decoder = MotionPixelsVideoDecoder.Create(_AviStream(4, 4, "MVI2", 0x2804));
    var packet = _Packet((1, 1),
      (0, 12), (1, 12), (0, 4), (3, 4), (3, 4), (0, 15),
      (0, 12), (1, 12), (13, 4), (1, 4), (0, 4),
      (1, 4), (9, 4), (1, 18), (0, 18));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(13 * 3, 6).ToArray(), Is.EqualTo(new byte[] { 0, 8, 0, 8, 16, 8 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenExtendedLowResolutionSpanWhenDecodedThenFullSampleUpdatesChroma() {
    var decoder = MotionPixelsVideoDecoder.Create(_AviStream(4, 4, "MVI2", 0x2200));
    var packet = _Packet((1, 1), (2, 3), (1, 1), (1, 1), (0, 1), (0, 1),
      (0, 8), (1, 8), (0, 13), (3, 4), (3, 4), (0, 15),
      (0, 8), (1, 8), (5, 13), (1, 4), (0, 4),
      (1, 4), (9, 4), (3, 18), (0, 18));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(5 * 3, 6).ToArray(), Is.EqualTo(new byte[] { 0, 8, 0, 16, 8, 16 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenCroppedExtendedPictureWhenDecodedThenBorderRowsAreNotPainted() {
    var decoder = MotionPixelsVideoDecoder.Create(_AviStream(4, 6, "MVI2", 0x2200));
    var packet = _Packet((1, 1), (2, 3), (0, 1), (1, 1), (0, 1), (1, 1), (1, 8), (1, 8),
      (0, 8), (1, 8), (0, 13), (3, 4), (3, 4), (0x7C00, 15), (0, 4));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(0, 12).ToArray(), Is.EqualTo(new byte[12]));
    Assert.That(frame.PixelData.AsSpan(12, 3).ToArray(), Is.EqualTo(new byte[] { 255, 0, 0 }));
    Assert.That(frame.PixelData.AsSpan(60, 12).ToArray(), Is.EqualTo(new byte[12]));
  }

  [Test]
  [Category("Unit")]
  public void GivenCompoundGoldenPictureWhenDecodedThenLaterMapUsesIndependentBase() {
    var decoder = MotionPixelsVideoDecoder.Create(_AviStream(4, 4, "MVI1", 0x3004));
    var change = _Packet((1, 1), (0, 24), (0, 12), (1, 12),
      (0, 4), (3, 4), (3, 4), (0x7C00, 15), (0, 4));
    var basis = _Packet((1, 1), (0, 24), (0, 12), (1, 12),
      (0, 4), (3, 4), (3, 4), (0x001F, 15), (0, 4));
    var compound = new byte[change.Length + basis.Length + 4];
    change.CopyTo(compound, 0);
    basis.CopyTo(compound, change.Length);
    BinaryPrimitives.WriteInt32LittleEndian(compound.AsSpan(compound.Length - 4), change.Length);
    Assert.That(decoder.TryDecode(new(0, compound), out var frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(0, 3).ToArray(), Is.EqualTo(new byte[] { 0, 0, 255 }));
    var inter = _Packet((0, 1), (0, 24), (0, 12), (1, 12),
      (0, 4), (3, 4), (3, 4),
      (0, 12), (1, 12), (0, 4), (0, 4), (0, 4), (0x03E0, 15), (0, 4));
    Assert.That(decoder.TryDecode(new(0, inter), out frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(0, 6).ToArray(), Is.EqualTo(new byte[] { 0, 255, 0, 0, 0, 255 }));
    Assert.That(decoder.TryDecode(new(0, inter), out frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(0, 6).ToArray(), Is.EqualTo(new byte[] { 0, 255, 0, 0, 0, 255 }));
  }

  [TestCase(0x0024)]
  [TestCase(0x4004)]
  [TestCase(0x8004)]
  [Category("Unit")]
  public void GivenOptionalVfwModeWhenCreatedThenItIsRefused(int flags)
    => Assert.Throws<NotSupportedException>(() => MotionPixelsVideoDecoder.Create(_AviStream(2, 2, "MVI2", (ushort)flags)));

  [Test]
  [Category("Unit")]
  public void GivenDenseVfwPictureWhenEncodedThenTiledFillHasBoundedError() {
    const int width = 129, height = 129;
    var encoder = MotionPixelsVideoEncoder.Create(_AviStream(width, height, "MVI2"));
    var pixels = new byte[width * height * 3];
    new Random(1467).NextBytes(pixels);
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(encoder.DescribeStream().CodecPrivateData.Span[16..]), Is.EqualTo(0x32690004u));
    Assert.That(MotionPixelsVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData.Length, Is.EqualTo(pixels.Length));
    for (var i = 0; i < pixels.Length; ++i)
      Assert.That(Math.Abs(pixels[i] - decoded.PixelData[i]), Is.LessThanOrEqualTo(135));
  }

  [TestCase(0x0204)]
  [TestCase(0x2084)]
  [Category("Unit")]
  public void GivenExtendedWriterFlagsWhenEncodedThenChunkedPicturesAndRepeatsRoundTrip(int flags) {
    const int width = 128, height = 128;
    var stream = _AviStream(width, height, "MVI2", (ushort)flags);
    var encoder = MotionPixelsVideoEncoder.Create(stream);
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < width * height; ++i)
      pixels[i * 3 + (i < 8192 ? 0 : 2)] = 255;
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
    Assert.That(encoder.TryEncode(image, 0, out var first), Is.True);
    Assert.That(first.IsKeyFrame, Is.True);
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(encoder.DescribeStream().CodecPrivateData.Span[16..]),
      Is.EqualTo((ushort)flags));
    var decoder = MotionPixelsVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(first, out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(pixels));
    Assert.That(encoder.TryEncode(image, 1, out var repeat), Is.True);
    Assert.That(repeat.IsKeyFrame, Is.False);
    Assert.That(repeat.Data.IsEmpty, Is.False);
    Assert.That(decoder.TryDecode(repeat, out frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(pixels));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void GivenIdenticalQuantizedSourceWhenEncodedThenExplicitRepeatPreservesPicture(bool avi) {
    var stream = avi ? _AviStream(4, 4, "MVI1") : _Stream(4, 4);
    var encoder = MotionPixelsVideoEncoder.Create(stream);
    var decoder = MotionPixelsVideoDecoder.Create(encoder.DescribeStream());
    var pixels = new byte[48];
    Array.Fill(pixels, (byte)66);
    var image = new RawImage { Width = 4, Height = 4, Format = PixelFormat.Rgb24, PixelData = pixels };
    Assert.That(encoder.TryEncode(image, 0, out var first), Is.True);
    Assert.That(decoder.TryDecode(first, out var picture), Is.True);
    Assert.That(encoder.TryEncode(image, 1, out var repeat), Is.True);
    Assert.That(repeat.IsKeyFrame, Is.False);
    Assert.That(repeat.Data.IsEmpty, Is.False);
    Assert.That(decoder.TryDecode(repeat, out var same), Is.True);
    Assert.That(same.PixelData, Is.EqualTo(picture.PixelData));
  }

  [TestCase(1, 1)]
  [TestCase(3, 5)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void GivenRgbWhenEncodedThenFrameIsIndependentlyDecodable(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = MotionPixelsVideoEncoder.Create(stream);
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < pixels.Length; i += 3) {
      pixels[i] = 255;
      pixels[i + 1] = 66;
      pixels[i + 2] = 0;
    }
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    var decoder = MotionPixelsVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void GivenDensePictureWhenEncodedThenRectangleCountDoesNotOverflow() {
    const int width = 129, height = 129;
    var encoder = MotionPixelsVideoEncoder.Create(_Stream(width, height));
    var pixels = new byte[width * height * 3];
    new Random(1467).NextBytes(pixels);
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(MotionPixelsVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData.Length, Is.EqualTo(pixels.Length));
  }
}
