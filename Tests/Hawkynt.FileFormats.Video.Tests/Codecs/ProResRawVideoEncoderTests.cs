using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mp4;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class ProResRawVideoEncoderTests {

  // Measured bounds on the twelve-bit test mosaic, in linear sensor units (the decoder's output).
  [TestCase("aprh", 2, 2, 0)]
  [TestCase("aprh", 34, 18, 2)]
  [TestCase("aprn", 34, 18, 7)]
  [TestCase("aprh", 1920, 1080, 3)]
  [TestCase("aprn", 1920, 1080, 11)]
  [Category("Unit")]
  public void DecodedFramesStayWithinTheDocumentedBound(string tag, int width, int height, int bound) {
    var stream = _Stream(tag, width, height);
    var mosaic = _Mosaic(width, height, 1550);
    var encoder = ProResRawVideoEncoder.Create(stream);
    Assert.That(encoder.TryEncode(mosaic, 0, out var packet), Is.True);
    var decoder = ProResRawVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.That((frame.Width, frame.Height, frame.Format), Is.EqualTo((width, height, PixelFormat.Cfa16)));
    Assert.That(_MaximumError(mosaic.PixelData, frame.PixelData), Is.LessThanOrEqualTo(bound));
  }

  [Test]
  [Category("Unit")]
  public void TheFrameHasTheTileLayoutTheDecoderExpects() {
    var stream = _Stream("aprh", 34, 18);
    var packet = ProResRawVideoEncoder.Create(stream).EncodeFrame(_Mosaic(34, 18, 1));
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadUInt32BigEndian(packet), Is.EqualTo(packet.Length));
      Assert.That(packet.AsSpan(4, 4).ToArray(), Is.EqualTo("prrf"u8.ToArray()));
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(8)), Is.EqualTo(72));
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(16)), Is.EqualTo(34));
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(18)), Is.EqualTo(18));
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(78)), Is.EqualTo(4 << 1), "flags: alignment 4, no matrix, default curve");
      // Three 16-pixel columns per row split into tiles of two blocks and one block; two rows.
      var lengths = Enumerable.Range(0, 4).Select(i => (int)BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(80 + 2 * i))).ToArray();
      Assert.That(80 + 8 + lengths.Sum(), Is.EqualTo(packet.Length));
      Assert.That(packet[88], Is.EqualTo(8 << 3), "tile header length");
      Assert.That(packet[89], Is.EqualTo(1), "RAW HQ tile scale");
    });
  }

  [Test]
  [Category("Unit")]
  public void CameraMetadataSurvivesADecodeEncodeCycle() {
    var stream = _Stream("aprn", 16, 16);
    var first = ProResRawVideoEncoder.Create(stream);
    var mosaic = _Mosaic(16, 16, 2);
    mosaic = new() {
      Width = mosaic.Width, Height = mosaic.Height, Format = mosaic.Format, CfaInfo = mosaic.CfaInfo, PixelData = mosaic.PixelData,
      Metadata = new() {
        TextEntries = [
          new("ProRes RAW White Balance Red", "1.75"), new("ProRes RAW White Balance Blue", "1.5"),
          new("ProRes RAW Camera to XYZ Matrix", "0.5,0.25,0.125,0,1,0,0.0625,0,2"), new("ProRes RAW Gain", "2"),
          new("ProRes RAW CCT", "5600"), new("ProRes RAW Vendor", "atm0"), new("ProRes RAW Crop", "1,2,3,4"),
          new("ProRes RAW White Level", "4095"),
        ],
      },
    };
    var decoder = ProResRawVideoDecoder.Create(first.DescribeStream());
    Assert.That(decoder.TryDecode(new(0, first.EncodeFrame(mosaic)), out var decoded), Is.True);
    Assert.That(decoder.TryDecode(new(0, ProResRawVideoEncoder.Create(stream).EncodeFrame(decoded)), out var again), Is.True);
    var expected = mosaic.Metadata!.TextEntries.Append(new("ProRes RAW Black Level", "256")).OrderBy(e => e.Keyword).ToArray();
    Assert.That(decoded.Metadata!.TextEntries.OrderBy(e => e.Keyword).ToArray(), Is.EqualTo(expected));
    Assert.That(again.Metadata!.TextEntries.OrderBy(e => e.Keyword).ToArray(), Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void ExtremeContrastDecodesWithoutOverflowOrTruncatedSymbols() {
    const int width = 64, height = 32;
    var pixels = new byte[width * height * 2];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(2 * (y * width + x)),
          (ushort)(((x / 16 + y / 16) & 1) == 0 ? 0 : (x ^ y) % 3 == 0 ? 65535 : 0));
    var mosaic = new RawImage { Width = width, Height = height, Format = PixelFormat.Cfa16, CfaInfo = new(RawCfaPattern.Rggb, 16), PixelData = pixels };
    foreach (var tag in new[] { "aprh", "aprn" }) {
      var encoder = ProResRawVideoEncoder.Create(_Stream(tag, width, height));
      Assert.That(ProResRawVideoDecoder.Create(encoder.DescribeStream()).TryDecode(new(0, encoder.EncodeFrame(mosaic)), out var frame), Is.True);
      Assert.That(frame.PixelData.Length, Is.EqualTo(pixels.Length));
    }
  }

  [Test]
  [Category("Unit")]
  public void ADevelopedPictureIsSampledOntoTheBayerSites() {
    var rgb = new byte[2 * 2 * 3];
    for (var i = 0; i < 4; ++i) {
      rgb[3 * i] = 200;
      rgb[3 * i + 1] = 100;
      rgb[3 * i + 2] = 50;
    }
    var encoder = ProResRawVideoEncoder.Create(_Stream("aprh", 2, 2));
    var packet = encoder.EncodeFrame(new() { Width = 2, Height = 2, Format = PixelFormat.Rgb24, PixelData = rgb });
    Assert.That(ProResRawVideoDecoder.Create(encoder.DescribeStream()).TryDecode(new(0, packet), out var frame), Is.True);
    var samples = Enumerable.Range(0, 4).Select(i => (int)BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(2 * i))).ToArray();
    var expected = new[] { 200 * 257, 100 * 257, 100 * 257, 50 * 257 };
    for (var i = 0; i < 4; ++i)
      Assert.That(samples[i], Is.EqualTo(expected[i]).Within(16), $"site {i}");
  }

  [Test]
  [Category("Unit")]
  public void WhatTheFormatCannotHoldIsRefused() {
    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => ProResRawVideoEncoder.Create(_Stream("aprh", 3, 2)));
      Assert.Throws<NotSupportedException>(() => ProResRawVideoEncoder.Create(_Stream("aprh", 70000, 2)));
      Assert.Throws<NotSupportedException>(() => ProResRawVideoEncoder.Create(_Stream("apcn", 2, 2)));
      var encoder = ProResRawVideoEncoder.Create(_Stream("aprn", 4, 4));
      var grbg = new RawImage { Width = 4, Height = 4, Format = PixelFormat.Cfa16, CfaInfo = new(RawCfaPattern.Grbg, 16), PixelData = new byte[32] };
      Assert.Throws<NotSupportedException>(() => encoder.EncodeFrame(grbg));
      Assert.Throws<InvalidDataException>(() => encoder.EncodeFrame(_Mosaic(6, 4, 0)));
    });
  }

  [TestCase("aprn")]
  [TestCase("aprh")]
  [Category("Unit")]
  public void TheMovieSampleEntryDispatchesBackToTheDecoder(string tag) {
    var encoder = VideoFormatRegistry.CreateEncoder(_Stream(tag, 18, 16));
    Assert.That(encoder.TryEncode(_Mosaic(18, 16, 3), 0, out var packet), Is.True);
    var movie = VideoFormatRegistry.Mux(VideoFormat.Mp4, [encoder.DescribeStream()], [packet with { Duration = 1 }]);
    var container = Mp4Reader.FromBytes(movie);
    var described = Mp4Container.Streams(container).Single();
    Assert.That(described.Codec.ToString(), Is.EqualTo(tag));
    var read = Mp4Container.ReadPackets(container, described.Index).Single();
    Assert.That(read.Data.ToArray(), Is.EqualTo(packet.Data.ToArray()));
    Assert.That(VideoFormatRegistry.CreateDecoder(described).TryDecode(read, out var frame), Is.True);
    Assert.That((frame.Width, frame.Height), Is.EqualTo((18, 16)));
  }

  /// <summary>
  /// FFmpeg's prores_raw decoder reads what this encoder writes, frame for frame and sample for
  /// sample identical to this package's decoder, across the tile-halving widths, the cropped last
  /// row, extreme contrast and both profiles.
  /// </summary>
  [Test]
  [Category("ExternalTool")]
  public void FFmpegDecodesEveryFrameAsThisPackagesDecoderDoes() {
    FFmpegOracle.RequireComponent("decoder", "prores_raw");
    // The decoder arrived in FFmpeg 8.0, but 8.0.x (8.0.4 measured, as on ubuntu-latest) predates the
    // 2026 tile-indexing and curve fix and decodes even a flat frame differently; 9.1 has the fix.
    // That is a property of the binary, not of these frames, so it is probed rather than read from
    // the version string, and a build without the fix is inconclusive.
    var (probeOk, probeDetail) = _CompareWithFFmpeg("aprh", 32, 16, [_Flat(32, 16, 1000)]);
    if (!probeOk)
      Assert.Inconclusive($"{FFmpegOracle.Banner} does not decode a flat ProRes RAW frame as the current decoder does: {probeDetail}");

    foreach (var (tag, width, height) in new[] { ("aprh", 34, 18), ("aprn", 34, 18), ("aprh", 272, 34), ("aprn", 720, 486) }) {
      var frames = new[] { _Mosaic(width, height, 7), _Mosaic(width, height, 8), _Flat(width, height, 40000) };
      var (ok, detail) = _CompareWithFFmpeg(tag, width, height, frames);
      Assert.That(ok, Is.True, $"{tag} {width}x{height}: {detail}");
    }
  }

  private static (bool Same, string Detail) _CompareWithFFmpeg(string tag, int width, int height, RawImage[] frames) {
    var encoder = ProResRawVideoEncoder.Create(_Stream(tag, width, height));
    var decoder = ProResRawVideoDecoder.Create(encoder.DescribeStream());
    var packets = frames.Select((f, i) => encoder.TryEncode(f, i, out var p) ? p with { Duration = 1 } : throw new InvalidOperationException()).ToArray();
    var expected = packets.SelectMany(p => decoder.TryDecode(p, out var frame) ? frame.PixelData : throw new InvalidOperationException()).ToArray();
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".mov");
    try {
      File.WriteAllBytes(path, VideoFormatRegistry.Mux(VideoFormat.Mp4, [encoder.DescribeStream()], packets));
      var (decoded, output, pictures) = FFmpegOracle.TryDecodeUnscaled(path, "bayer_rggb16le", withoutSimd: true, uncropped: true);
      if (!decoded)
        return (false, output);
      if (pictures.Length != expected.Length)
        return (false, $"{pictures.Length} bytes instead of {expected.Length}");
      for (var i = 0; i < expected.Length; ++i)
        if (expected[i] != pictures[i])
          return (false, $"first difference at byte {i}");
      return (true, string.Empty);
    } finally {
      File.Delete(path);
    }
  }

  private static MediaStreamInfo _Stream(string tag, int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
    Width = width, Height = height, TimeBase = new(1, 25), FrameRate = new(25, 1),
  };

  private static RawImage _Flat(int width, int height, ushort value) {
    var pixels = new byte[width * height * 2];
    for (var i = 0; i < width * height; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(2 * i), value);
    return new() { Width = width, Height = height, Format = PixelFormat.Cfa16, CfaInfo = new(RawCfaPattern.Rggb, 16), PixelData = pixels };
  }

  /// <summary>A twelve-bit mosaic: per-site colour levels over smooth gradients and a little noise.</summary>
  private static RawImage _Mosaic(int width, int height, int seed) {
    var random = new Random(seed);
    var pixels = new byte[width * height * 2];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var site = ((y & 1) << 1) | (x & 1);
        var level = 300 + site * 400 + 1500.0 * x / Math.Max(1, width) + 800.0 * Math.Sin(y * 0.11) + random.Next(-20, 21);
        BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(2 * (y * width + x)), (ushort)Math.Clamp(level, 0, 4095));
      }
    return new() { Width = width, Height = height, Format = PixelFormat.Cfa16, CfaInfo = new(RawCfaPattern.Rggb, 12), PixelData = pixels };
  }

  private static int _MaximumError(byte[] expected, byte[] actual) {
    var worst = 0;
    for (var i = 0; i < expected.Length; i += 2)
      worst = Math.Max(worst, Math.Abs(BinaryPrimitives.ReadUInt16LittleEndian(expected.AsSpan(i)) - BinaryPrimitives.ReadUInt16LittleEndian(actual.AsSpan(i))));
    return worst;
  }
}
