using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Mpeg.Tests;

/// <summary>Compares every picture of the public Xing films against FFmpeg's decode of the same file.</summary>
/// <remarks>
/// XMPG_SAMPLES names a directory holding the four AVI files of https://samples.ffmpeg.org/V-codecs/xmpg/.
/// Their packets carry no sequence header; it sits once in each stream's <c>strd</c> chunk, so the
/// comparison exercises the AVI reader's hand-over of that chunk as much as the decoder. FFmpeg's
/// planes go through this package's own MPEG-1 colour conversion, as in the MPEG-2 oracle tests, so
/// what is compared is the decode and not two YCbCr-to-RGB conversions. MPEG-1 leaves the inverse
/// transform's rounding to the decoder, so the films are held to a PSNR floor and a largest error.
/// </remarks>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class XmpgRealSampleOracleTests {

  [Test]
  [Explicit("Needs the historical XMPG films; set XMPG_SAMPLES to their directory.")]
  public void EveryPictureOfThePublicFilmsAgreesWithFFmpeg() {
    var samples = Environment.GetEnvironmentVariable("XMPG_SAMPLES");
    if (string.IsNullOrWhiteSpace(samples) || !Directory.Exists(samples))
      Assert.Inconclusive("Put the four films of https://samples.ffmpeg.org/V-codecs/xmpg/ under XMPG_SAMPLES.");
    FFmpegOracle.RequireAvailable();

    (string Name, int Pictures)[] films = [("ap11demo.avi", 917), ("cha_demo.avi", 650), ("ridedemo.avi", 381), ("v2demo.avi", 298)];
    foreach (var (name, pictures) in films) {
      var file = new FileInfo(Path.Combine(samples!, name));
      Assert.That(file.Exists, Is.True, file.FullName);
      _AssertAgrees(file, name, pictures);
    }
  }

  private static void _AssertAgrees(FileInfo file, string name, int pictures) {
    var stream = VideoFormatRegistry.ReadStreams(File.ReadAllBytes(file.FullName)).Single(XmpgVideoDecoder.Accepts);
    var (decoded, detail, planar) = FFmpegOracle.TryDecodeUnscaled(file.FullName, "yuv420p");
    Assert.That(decoded, Is.True, detail);

    var at = 0;
    var count = 0;
    var identical = 0;
    var largest = 0;
    double squared = 0;
    long samples = 0;
    foreach (var frame in VideoFormatRegistry.DecodeFrames(file, stream.Index)) {
      var (width, height) = (frame.Image.Width, frame.Image.Height);
      var pictureBytes = width * height * 3 / 2;
      Assert.That(pictureBytes, Is.LessThanOrEqualTo(planar.Length - at), $"{name}: FFmpeg has fewer pictures");
      var expected = _ToRgb(planar.AsSpan(at, pictureBytes), width, height);
      var actual = frame.Image.ToRgb24();
      Assert.That(actual.Length, Is.EqualTo(expected.Length), $"{name}, picture {count}");
      if (actual.AsSpan().SequenceEqual(expected))
        ++identical;
      for (var i = 0; i < actual.Length; ++i) {
        var difference = Math.Abs(actual[i] - expected[i]);
        largest = Math.Max(largest, difference);
        squared += difference * difference;
      }
      samples += actual.Length;
      at += pictureBytes;
      ++count;
    }

    Assert.That(count, Is.EqualTo(pictures), name);
    Assert.That(at, Is.EqualTo(planar.Length), $"{name}: FFmpeg has more pictures");
    var psnr = squared == 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 * samples / squared);
    TestContext.Out.WriteLine($"{name}: {count} pictures, {identical} identical, PSNR {psnr:F2} dB, largest error {largest}");
    Assert.That(psnr, Is.GreaterThanOrEqualTo(_MINIMUM_PSNR), name);
    Assert.That(largest, Is.LessThanOrEqualTo(_LARGEST_ERROR), name);
  }

  // Measured with FFmpeg n9.1: 59.65 to 60.84 dB per film, no sample more than 4 away. MPEG-1 lets
  // each decoder round its inverse transform its own way (IEEE 1180), so equality is not expected.
  private const double _MINIMUM_PSNR = 58;
  private const int _LARGEST_ERROR = 4;

  /// <summary>Places FFmpeg's cropped planes in macroblock-sized ones and converts them as this package does.</summary>
  private static byte[] _ToRgb(ReadOnlySpan<byte> planar, int width, int height) {
    var frame = new MpegFrame((width + 15) & ~15, (height + 15) & ~15, MpegChromaFormat.Yuv420);
    var (chromaWidth, chromaHeight) = (width / 2, height / 2);
    for (var y = 0; y < height; ++y)
      planar.Slice(y * width, width).CopyTo(frame.Luma.AsSpan(y * frame.LumaWidth));
    var cb = planar[(width * height)..];
    var cr = cb[(chromaWidth * chromaHeight)..];
    for (var y = 0; y < chromaHeight; ++y) {
      cb.Slice(y * chromaWidth, chromaWidth).CopyTo(frame.Cb.AsSpan(y * frame.ChromaWidth));
      cr.Slice(y * chromaWidth, chromaWidth).CopyTo(frame.Cr.AsSpan(y * frame.ChromaWidth));
    }
    return MpegColorConversion.ToRgb24(frame, width, height, isMpeg2: false);
  }
}
