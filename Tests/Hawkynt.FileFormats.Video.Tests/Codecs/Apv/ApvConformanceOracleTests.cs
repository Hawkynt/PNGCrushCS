using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Apv.Tests;

/// <summary>
/// Decodes every <c>.apv</c> file in a directory here and in FFmpeg, and requires the same samples.
/// </summary>
/// <remarks>
/// Meant for OpenAPV's decoder conformance set (<c>test/bitstream</c> of
/// <c>github.com/AcademySoftwareFoundation/openapv</c>: tile_A to tile_E, qp_A to qp_F, syn_A and
/// syn_B — 4K and 8K, up to 43 MB a file, too large to carry here) and FFmpeg's FATE <c>apv/</c>
/// samples. Set <c>APV_SAMPLES</c> to the directory. All thirteen conformance streams and both FATE
/// samples were compared this way when the decoder was written, every frame identical; OpenAPV's own
/// <c>oapv_app_dec</c> agreed with FFmpeg on every one of them.
/// </remarks>
[TestFixture]
[Category("ExternalTool")]
[Category("Slow")]
public sealed class ApvConformanceOracleTests {

  [Test]
  public void EveryLocalStreamDecodesAsFFmpegDecodesIt() {
    var directory = Environment.GetEnvironmentVariable("APV_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set APV_SAMPLES to a directory holding .apv streams, such as OpenAPV's test/bitstream.");

    FFmpegOracle.RequireComponent("decoder", "apv");
    var failures = new List<string>();
    var compared = 0;
    foreach (var path in Directory.GetFiles(directory!, "*.apv").OrderBy(static p => p, StringComparer.Ordinal)) {
      var name = Path.GetFileName(path);
      var units = FileFormat.ApvVideo.ApvVideoContainer.ReadPackets(FileFormat.ApvVideo.ApvVideoContainer.FromBytes(File.ReadAllBytes(path)))
        .Select(static p => p.Data).ToList();
      var first = ApvVideoDecoder.DecodePrimary(units[0].Span, out var header);
      var frameBytes = first.ToPlanarLittleEndian().Length;
      var (decoded, detail, theirs) = FFmpegOracle.TryDecodePicturesAs(
        path, header.Width, header.Height, units.Count, ApvFixtures.FFmpegPixelFormat(header.ChromaFormatIdc, header.BitDepth), frameBytes);
      if (!decoded) {
        failures.Add($"{name}: FFmpeg did not decode it ({detail})");
        continue;
      }

      for (var i = 0; i < units.Count; ++i) {
        var ours = ApvVideoDecoder.DecodePrimary(units[i].Span, out _).ToPlanarLittleEndian();
        if (!ours.AsSpan().SequenceEqual(theirs.AsSpan(i * frameBytes, frameBytes)))
          failures.Add($"{name}: frame {i} differs");
      }

      compared += units.Count;
      TestContext.Out.WriteLine($"{name}: {units.Count} frames of {header.Width}x{header.Height}, profile {header.ProfileIdc}, identical");
    }

    Assert.That(failures, Is.Empty);
    Assert.That(compared, Is.Positive, "the directory held no .apv stream");
  }

  /// <summary>
  /// OpenAPV's own decoder reads what the encoder writes, for every profile, to exactly the samples
  /// <see cref="ApvVideoDecoder"/> reconstructs. Set <c>OAPV_APP_DEC</c> to an <c>oapv_app_dec</c>
  /// binary (OpenAPV builds it as <c>build/bin/oapv_app_dec</c>).
  /// </summary>
  [TestCase(2, 10)]
  [TestCase(2, 12)]
  [TestCase(3, 10)]
  [TestCase(3, 12)]
  [TestCase(4, 10)]
  [TestCase(4, 12)]
  [TestCase(0, 10)]
  public void OpenApvDecodesTheEncodersOutputToTheSameSamples(int chroma, int depth) {
    var tool = Environment.GetEnvironmentVariable("OAPV_APP_DEC");
    if (string.IsNullOrWhiteSpace(tool) || !File.Exists(tool))
      Assert.Inconclusive("Set OAPV_APP_DEC to OpenAPV's oapv_app_dec.");

    const int width = 272, height = 136;
    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(width, height), new(chroma, depth, Qp: 18, TileWidthInMbs: 16, TileHeightInMbs: 8, Metadata: ApvMetadataTests.Payloads()));
    var units = Enumerable.Range(0, 2).Select(n => encoder.EncodeAccessUnit(ApvFixtures.Picture(width, height, chroma, depth, n))).ToList();
    var expected = units.SelectMany(static u => ApvVideoDecoder.DecodePrimary(u, out _).ToPlanarLittleEndian()).ToArray();

    var directory = Directory.CreateTempSubdirectory("apv-oapv-");
    try {
      var input = Path.Combine(directory.FullName, "in.apv");
      var output = Path.Combine(directory.FullName, "out.yuv");
      var size = new byte[4];
      using (var file = File.Create(input))
        foreach (var unit in units) {
          System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(size, (uint)unit.Length);
          file.Write(size);
          file.Write(unit);
        }

      using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(tool!, ["-i", input, "-o", output]) {
        RedirectStandardOutput = true, RedirectStandardError = true,
      })!;
      var log = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, log);
      Assert.That(File.ReadAllBytes(output), Is.EqualTo(expected));
    } finally {
      directory.Delete(recursive: true);
    }
  }
}
