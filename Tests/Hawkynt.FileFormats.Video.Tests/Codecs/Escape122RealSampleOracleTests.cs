using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares INTROSND.RPL with published NihAV native indexed-frame checksums.</summary>
[TestFixture]
[Category("Conformance")]
public sealed class Escape122RealSampleOracleTests {

  [Test]
  [Explicit("Point ESCAPE122_SAMPLES at a directory containing INTROSND.RPL.")]
  public void AllFramesDecodeAndTheFirstSixMatchNihav() {
    var root = Environment.GetEnvironmentVariable("ESCAPE122_SAMPLES");
    if (string.IsNullOrWhiteSpace(root))
      Assert.Inconclusive("Set ESCAPE122_SAMPLES to the directory containing INTROSND.RPL.");

    // Published expected outputs from NihAV's test_escape122, commit eda2fb2ffb58391a4a7b0bd24d97b260e0401309.
    // The checksum covers the index raster followed by the 768-byte RGB palette.
    string[] expected = [
      "26550b92fd6d69e442e692da5d3772d7",
      "23cdd0fd7eecc973d3c6b2f0efff8259",
      "48df421d6bb3cfaffde6eaa4d667c14a",
      "73242dffe991da8b3626d3a554ed4205",
      "36afa58b421580c09232c16494dc9659",
      "c76b37de51ab2a182fb675592d3fef13",
    ];
    var bytes = File.ReadAllBytes(Path.Combine(root!, "INTROSND.RPL"));
    var stream = VideoFormatRegistry.ReadStreams(bytes).Single(static s => s.Kind == MediaStreamKind.Video);
    Assert.That(stream.Codec.Value, Is.EqualTo(122u));
    var decoder = Escape122VideoDecoder.Create(stream);
    var count = 0;
    foreach (var packet in VideoFormatRegistry.ReadPackets(bytes, stream.Index)) {
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Indexed8));
      Assert.That(frame.PixelData, Has.Length.EqualTo(stream.Width * stream.Height));
      if (count < expected.Length) {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        hash.AppendData(frame.PixelData);
        hash.AppendData(frame.Palette!);
        Assert.That(Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), Is.EqualTo(expected[count]),
          $"NihAV native picture {count}");
      }
      ++count;
    }
    Assert.That(count, Is.GreaterThanOrEqualTo(expected.Length));
  }
}
