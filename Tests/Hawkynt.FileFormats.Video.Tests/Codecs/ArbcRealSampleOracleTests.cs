using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares every picture of each published ARBC AVI, without silently skipping missing files or frames.</summary>
[TestFixture]
[Category("Conformance")]
public sealed class ArbcRealSampleOracleTests {
  [TestCase("ED.AVI")]
  [TestCase("LOBBY1.AVI")]
  [TestCase("LOBBY2.avi")]
  [TestCase("LOBBY3.avi")]
  [TestCase("LOBBY4.avi")]
  [TestCase("MAPWsND.avi")]
  [TestCase("PUMBAK24.avi")]
  [Explicit("Point ARBC_SAMPLES at the AVI files from https://samples.ffmpeg.org/V-codecs/ARBC/.")]
  public void EveryPictureMatchesFFmpeg(string name) {
    var directory = Environment.GetEnvironmentVariable("ARBC_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive("Set ARBC_SAMPLES to the directory containing the seven published AVI files.");

    var path = Path.Combine(directory!, name);
    Assert.That(File.Exists(path), Is.True, $"Missing ARBC corpus file: {name}");
    FFmpegOracle.RequireAvailable();

    var bytes = File.ReadAllBytes(path);
    var stream = VideoFormatRegistry.ReadStreams(bytes).Single(ArbcVideoDecoder.Accepts);
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    var pictures = new List<byte[]>();
    foreach (var packet in VideoFormatRegistry.ReadPackets(bytes, stream.Index))
      if (decoder.TryDecode(packet, out var picture))
        pictures.Add(picture.PixelData);

    Assert.That(pictures, Is.Not.Empty, name);
    var (decoded, detail, expected) = FFmpegOracle.TryDecodeUnscaled(path, "rgb24");
    Assert.That(decoded, Is.True, detail);
    var frameBytes = checked(stream.Width * stream.Height * 3);
    Assert.That(expected.LongLength, Is.EqualTo((long)frameBytes * pictures.Count), $"{name}: frame count");
    for (var i = 0; i < pictures.Count; ++i)
      Assert.That(pictures[i].AsSpan().SequenceEqual(expected.AsSpan(i * frameBytes, frameBytes)),
        Is.True, $"{name}: RGB24 picture {i}");
  }
}
