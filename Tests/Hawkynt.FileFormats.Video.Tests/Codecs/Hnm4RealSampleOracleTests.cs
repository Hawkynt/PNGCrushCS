using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Frame-exact RGB comparison against FFmpeg on the native HNM4 sample corpus.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
[Category("FFmpegOracle")]
public sealed class Hnm4RealSampleOracleTests {

  [Test]
  [Explicit("Set HNM4_SAMPLES to a directory of native HNM4 films, including FATE boundary-runs.hnm.")]
  public void EveryPictureMatchesFFmpeg() {
    var directory = Environment.GetEnvironmentVariable("HNM4_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set HNM4_SAMPLES to the FATE hnm4 and FFmpeg losteden-hnm4 corpus.");
    FFmpegOracle.RequireAvailable();

    var paths = Directory.EnumerateFiles(directory!, "*", SearchOption.AllDirectories)
      .Where(static path => string.Equals(Path.GetExtension(path), ".hnm", StringComparison.OrdinalIgnoreCase))
      .OrderBy(static path => path, StringComparer.Ordinal).ToArray();
    Assert.That(paths, Is.Not.Empty);
    foreach (var path in paths)
      _Compare(path);
  }

  private static void _Compare(string path) {
    var data = File.ReadAllBytes(path);
    Assert.That(data.Length >= 64 && data.AsSpan(0, 4).SequenceEqual("HNM4"u8), Is.True, path);
    var width = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8));
    var height = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(10));
    var frameCount = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(16));
    Assert.That(frameCount, Is.Positive, path);

    var decoder = Hnm4VideoDecoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, CodecId = "hnm4video",
      Width = width, Height = height, BitsPerPixel = 8,
      CodecPrivateData = new byte[] { width == 640 ? (byte)0x4a : (byte)0x40 },
    });

    // Test-only packet extraction using the documented 64-byte header and 24-bit chunk lengths.
    // This deliberately does not require the separate native container implementation (#1224).
    var (decoded, detail, theirs) = FFmpegOracle.TryDecodePictures(path, width, height, frameCount, "hnm");
    Assert.That(decoded, Is.True, $"{path}: {detail}");
    var frameBytes = checked(width * height * 3);
    var at = 64;
    var picture = 0;
    while (at < data.Length && picture < frameCount) {
      var superLength = _Length(data, at);
      Assert.That(superLength >= 4 && superLength <= data.Length - at, Is.True, $"{path}: superchunk at {at}");
      var end = at + superLength;
      at += 4;
      while (at < end && picture < frameCount) {
        var length = _Length(data, at);
        Assert.That(length >= 8 && length <= end - at, Is.True, $"{path}: chunk at {at}");
        var id = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at + 4));
        if (id is 0x4c50 or 0x5a49 or 0x5549 &&
            decoder.TryDecode(new(0, data.AsMemory(at, length)), out var frame)) {
          var expected = theirs.AsSpan(picture * frameBytes, frameBytes);
          var palette = frame.Palette!;
          for (var i = 0; i < frame.PixelData.Length; ++i)
            if (!palette.AsSpan(frame.PixelData[i] * 3, 3).SequenceEqual(expected.Slice(i * 3, 3)))
              Assert.Fail($"{path}: frame {picture}, pixel {i} differs from FFmpeg.");
          ++picture;
        }
        at += length;
      }
    }
    Assert.That(picture, Is.EqualTo(frameCount), path);
    TestContext.Out.WriteLine($"{Path.GetFileName(path)}: {picture} frames match FFmpeg exactly");
  }

  private static int _Length(byte[] data, int at) {
    Assert.That(data.Length - at, Is.GreaterThanOrEqualTo(4));
    return (int)(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at)) & 0x00ffffff);
  }
}
