using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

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
    // The reference decoder copies a reverse literal from the bytes before its cursor, so the
    // byte the cursor stands on (pixels[^1]) is skipped and the leading byte lands in the guard row.
    byte[] data = [6, 0xFF, 0xFF, 0, .. pixels, 8, 18, 1, 0, 3];
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.PixelData[0], Is.EqualTo(17));
      Assert.That(frame.PixelData[1], Is.EqualTo(29));
      Assert.That(frame.PixelData[^2], Is.Zero);
      Assert.That(frame.PixelData[^1], Is.Zero);
      Assert.That(frame.PixelData, Has.None.EqualTo(71));
    });
  }

  [TestCase(0x3E, 10)]
  [TestCase(0xBE, 8)]
  public void PacketPrefixesAndPositiveScrollAreDecoded(int type, int commandLength) {
    var decoder = BmvVideoDecoder.Create(_Stream());
    var pixels = new byte[_PIXELS];
    pixels[0] = 9;
    pixels[1] = 7;
    pixels[^1] = 4;
    byte[] initial = [3, 3, 0, 1, 18, 8, .. pixels];
    Assert.That(decoder.TryDecode(new(0, initial), out _), Is.True);

    var audio = new byte[65];
    var commands = new byte[commandLength];
    var palette = new byte[768];
    palette[7 * 3 + 1] = 100;
    // Scroll +1: copy N-1 pixels, then one literal. The literal code is
    // stored in the high nibble of the last copy code byte.
    byte[] delta = [(byte)type, 1, .. audio, .. commands, .. palette, 1, 0,
      0, 0, 1, 18, 0x48, 23];
    Assert.That(decoder.TryDecode(new(0, delta), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.PixelData[0], Is.EqualTo(7));
      Assert.That(frame.PixelData[^2], Is.EqualTo(4));
      Assert.That(frame.PixelData[^1], Is.EqualTo(23));
      Assert.That(frame.Palette![7 * 3 + 1], Is.EqualTo(100));
    });
  }

  [Test]
  public void FailedPacketDoesNotChangeTheReferenceFrameOrPalette() {
    var decoder = BmvVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, new byte[] { 3, 0x27, 11, 42, 0x33, 0x03, 0x20, 0x81 }), out var original), Is.True);
    var palette = new byte[768];
    palette[0] = 200;
    // One valid literal followed by an unterminated run.
    byte[] bad = [0x0A, .. palette, 0x05, 99];
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, bad), out _));
    Assert.That(decoder.TryDecode(new(0, new byte[] { 2, 2, 0, 1, 18, 8 }), out var after), Is.True);
    Assert.Multiple(() => {
      Assert.That(after.PixelData, Is.EqualTo(original.PixelData));
      Assert.That(after.Palette, Is.EqualTo(original.Palette));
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
  [Category("Conformance")]
  [Explicit("Point BMV_SAMPLES at the FATE and game-format BMV samples.")]
  public void EveryRealSampleFrameMatchesFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var directory = Environment.GetEnvironmentVariable("BMV_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive("Set BMV_SAMPLES to the directory containing SURFING-partial.BMV.");

    var files = Directory.EnumerateFiles(directory!, "*", SearchOption.AllDirectories)
      .Where(path => string.Equals(Path.GetExtension(path), ".bmv", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "rgb24", tolerateDiagnostics: true);
      Assert.That(decoded, Is.True, detail);
      var data = File.ReadAllBytes(path);
      var decoder = BmvVideoDecoder.Create(_Stream());
      var position = 0;
      var frameCount = 0;
      while (position < data.Length) {
        var type = data[position++];
        if (type == 0)
          continue;
        if (type == 1)
          break;
        // Test-side framing until the container from #1242 is available.
        if (position > data.Length - 3)
          break;
        var length = data[position] | data[position + 1] << 8 | data[position + 2] << 16;
        position += 3;
        if (length > data.Length - position)
          break; // FATE's partial sample can end inside its last record.
        var packet = new byte[length + 1];
        packet[0] = type;
        data.AsSpan(position, length).CopyTo(packet.AsSpan(1));
        position += length;
        Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
        var rgb = frame.ToRgb24();
        Assert.That(samples.Length - frameCount * rgb.Length, Is.GreaterThanOrEqualTo(rgb.Length));
        Assert.That(samples.AsSpan(frameCount * rgb.Length, rgb.Length).SequenceEqual(rgb), Is.True,
          $"{Path.GetFileName(path)} frame {frameCount}");
        ++frameCount;
      }

      Assert.That(frameCount, Is.GreaterThan(0));
      Assert.That(samples.Length, Is.EqualTo(frameCount * _PIXELS * 3));
    }
  }

  [Test]
  public void UnsupportedGeometryIsRefused() {
    Assert.Throws<NotSupportedException>(() => BmvVideoDecoder.Create(_Stream(639)));
    Assert.Throws<NotSupportedException>(() => BmvVideoEncoder.Create(_Stream(639)));
  }
}
