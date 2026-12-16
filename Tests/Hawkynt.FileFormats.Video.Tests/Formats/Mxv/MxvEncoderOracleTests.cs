using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Mxv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mxv;

/// <summary>Compares original legacy MXV videos and their packet-copy remuxes through NihAV.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class MxvEncoderOracleTests {

  [Test]
  public void LegacyCorpusRoundTripsThroughNihav() {
    var tool = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    var samples = Environment.GetEnvironmentVariable("MXV_SAMPLE_DIR");
    if (string.IsNullOrEmpty(tool) || string.IsNullOrEmpty(samples))
      Assert.Ignore("Set NA_GAME_TOOL to the executable and MXV_SAMPLE_DIR to the legacy MXV corpus.");
    Assert.That(File.Exists(tool), Is.True, "NA_GAME_TOOL does not name an executable file.");
    Assert.That(Directory.Exists(samples), Is.True, "MXV_SAMPLE_DIR does not name a directory.");
    FFmpegOracle.RequireAvailable();

    var tested = 0;
    foreach (var path in Directory.EnumerateFiles(samples!, "*", SearchOption.AllDirectories)
        .Where(static path => Path.GetExtension(path).Equals(".mxv", StringComparison.OrdinalIgnoreCase))) {
      var data = File.ReadAllBytes(path);
      if (MxvContainer.MatchesSignature(data) != true)
        continue;
      if (data.Length >= 17 && data.AsSpan(13, 4).SequenceEqual("FHDR"u8))
        continue;

      var container = MxvContainer.FromBytes(data);
      var streams = MxvContainer.Streams(container);
      var video = streams.FirstOrDefault(static stream => stream.Kind == MediaStreamKind.Video);
      if (video == null)
        continue; // This test uses NihAV's AVI output, not its audio-only output.

      var audio = streams.FirstOrDefault(static stream => stream.Kind == MediaStreamKind.Audio);
      var frames = checked((int)video.DeclaredFrameCount!.Value);
      var directory = Directory.CreateTempSubdirectory("mxv-oracle");
      try {
        var remux = Path.Combine(directory.FullName, "copy.mxv");
        var expectedAvi = Path.Combine(directory.FullName, "original.avi");
        var actualAvi = Path.Combine(directory.FullName, "copy.avi");
        File.WriteAllBytes(remux, VideoIO.Mux<MxvWriter>(streams, MxvContainer.ReadPackets(container)));
        _Convert(tool!, path, expectedAvi);
        _Convert(tool!, remux, actualAvi);

        var expected = FFmpegOracle.TryDecodePictures(expectedAvi, video.Width, video.Height, frames);
        var actual = FFmpegOracle.TryDecodePictures(actualAvi, video.Width, video.Height, frames);
        Assert.That(expected.Decoded, Is.True, $"{path}: {expected.Output}");
        Assert.That(actual.Decoded, Is.True, $"{remux}: {actual.Output}");
        Assert.That(actual.Pictures, Is.EqualTo(expected.Pictures), path);

        var expectedBytes = File.ReadAllBytes(expectedAvi);
        var actualBytes = File.ReadAllBytes(actualAvi);
        foreach (var avi in new[] { expectedBytes, actualBytes }) {
          var aviVideo = VideoFormatRegistry.ReadStreams(avi).Single(static stream => stream.Kind == MediaStreamKind.Video);
          Assert.That((aviVideo.Width, aviVideo.Height), Is.EqualTo((video.Width, video.Height)), path);
          Assert.That(VideoFormatRegistry.ReadPackets(avi, aviVideo.Index).Count(), Is.EqualTo(frames), path);
        }

        if (audio != null) {
          var source = _Measure(MxvContainer.ReadPackets(container, audio.Index));
          foreach (var avi in new[] { expectedBytes, actualBytes }) {
            var aviAudio = VideoFormatRegistry.ReadStreams(avi).Single(static stream => stream.Kind == MediaStreamKind.Audio);
            Assert.That((aviAudio.SampleRate, aviAudio.Channels, aviAudio.BitsPerSample),
              Is.EqualTo((audio.SampleRate, audio.Channels, audio.BitsPerSample)), path);
            Assert.That(_Measure(VideoFormatRegistry.ReadPackets(avi, aviAudio.Index)), Is.EqualTo(source), path);
          }
        }

        ++tested;
      } finally {
        directory.Delete(recursive: true);
      }
    }

    Assert.That(tested, Is.GreaterThan(0), "No legacy MXV video was found in the configured corpus.");
  }

  private static (long Bytes, string Hash) _Measure(IEnumerable<CodedPacket> packets) {
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    long length = 0;
    foreach (var packet in packets) {
      hash.AppendData(packet.Data.Span);
      length += packet.Data.Length;
    }
    return (length, Convert.ToHexString(hash.GetHashAndReset()));
  }

  private static void _Convert(string tool, string input, string output) {
    using var process = Process.Start(new ProcessStartInfo(tool, ["-ifmt", "yo-mxv", input, "-ofmt", "avi", output]) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    });
    Assert.That(process, Is.Not.Null, "Could not start na_game_tool.");
    var stdout = process!.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail($"na_game_tool timed out: {input}");
    }
    Assert.That(process.ExitCode, Is.Zero, $"{input}: {stdout.GetAwaiter().GetResult()}\n{stderr.GetAwaiter().GetResult()}");
    Assert.That(File.Exists(output), Is.True, $"na_game_tool did not write {output}.");
  }
}
