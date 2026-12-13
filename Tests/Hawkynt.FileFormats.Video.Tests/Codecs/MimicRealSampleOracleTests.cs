using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares the published MSN webcam corpus without depending on the separate CAM container implementation.</summary>
[TestFixture]
[Category("Conformance")]
public sealed class MimicRealSampleOracleTests {

  [TestCase("ML20.cam")]
  [TestCase("libmimic-sample.cam")]
  [TestCase("mimic1-womenloveffmpeg.cam")]
  [TestCase("mimic2-womanloveffmpeg.cam")]
  [Explicit("Download the ML20 corpus from samples.ffmpeg.org/V-codecs/ML20/ to MIMIC_SAMPLES.")]
  public void NativePlanesMatchFFmpeg(string name) {
    var root = Environment.GetEnvironmentVariable("MIMIC_SAMPLES");
    if (string.IsNullOrEmpty(root))
      Assert.Inconclusive("Set MIMIC_SAMPLES to the ML20 sample directory.");
    var path = Path.Combine(root!, name);
    if (!File.Exists(path))
      Assert.Inconclusive($"Missing sample {path}.");
    FFmpegOracle.RequireAvailable();

    var bytes = File.ReadAllBytes(path);
    var decoder = MimicVideoDecoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ML20"),
    });
    using var expected = new MemoryStream();
    var count = 0;
    var at = 0;

    // Fixture-only packet extraction, using the documented 24-byte transport envelope in
    // FFmpeg libavformat/msnwc_tcp.c. A connection banner may precede the first record.
    while (at + 24 <= bytes.Length) {
      var header = bytes.AsSpan(at, 24);
      if (BinaryPrimitives.ReadUInt16LittleEndian(header) != 24 || !header.Slice(12, 4).SequenceEqual("ML20"u8)) {
        if (count != 0)
          Assert.Fail($"Unexpected CAM envelope at {at}.");
        ++at;
        continue;
      }

      var size = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
      Assert.That(size, Is.GreaterThanOrEqualTo(20u));
      Assert.That(size, Is.LessThanOrEqualTo((uint)(bytes.Length - at - 24)));
      var data = bytes.AsMemory(at + 24, (int)size);
      at += 24 + (int)size;
      var key = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[12..]) == 0;
      if (count == 0 && !key)
        continue;
      Assert.That(decoder.TryDecode(new(0, data, IsKeyFrame: key), out var picture), Is.True);
      expected.Write(picture.PixelData);
      ++count;
    }

    Assert.That(count, Is.GreaterThan(0));
    var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "yuv420p", tolerateDiagnostics: true, withoutSimd: true);
    Assert.That(decoded, Is.True, detail);
    Assert.That(samples, Is.EqualTo(expected.ToArray()), $"{count} pictures");
  }
}
