using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Cup;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Cup;

/// <summary>Compares real CUP pictures and audio and packet-copy output against an independent decoder.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class CupRealSampleOracleTests {

  [Test]
  public void RealPicturesMatchNihav() => CheckCorpus(false);

  [Test]
  public void RealAudioMatchesNihav() => CheckCorpus(false, audio: true);

  internal static void CheckCorpus(bool remux, bool audio = false) {
    var root = Environment.GetEnvironmentVariable("CUP_SAMPLES");
    var executable = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set CUP_SAMPLES to the CUP sample corpus from samples.ffmpeg.org/game-formats/cup.");
    if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
      Assert.Inconclusive("Set NIHAV_GAME_TOOL to the built na_game_tool 0.6.0 executable.");
    FFmpegOracle.RequireAvailable();

    var paths = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(path => Path.GetExtension(path).Equals(".cup", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(paths, Is.Not.Empty);
    var compared = 0;
    foreach (var path in paths) {
      var bytes = File.ReadAllBytes(path);
      var container = CupContainer.FromBytes(bytes);
      var streams = CupContainer.Streams(container);
      var stream = streams[0];
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Cup), path);
      if (audio && streams.Count == 1)
        continue;
      var directory = Directory.CreateTempSubdirectory("cup-oracle-");
      try {
        var input = path;
        if (remux) {
          input = Path.Combine(directory.FullName, "copy.cup");
          var output = VideoIO.Mux<CupWriter>(streams, CupContainer.ReadPackets(container), CupContainer.Metadata(container));
          Assert.That(output, Is.EqualTo(bytes), path);
          File.WriteAllBytes(input, output);
        }

        var avi = Path.Combine(directory.FullName, "output.avi");
        _Run(executable!, "-f", "cup", input, avi);
        if (audio) {
          var pcm = Path.Combine(directory.FullName, "output.pcm");
          _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y", "-i", avi,
            "-map", "0:a:0", "-ac", "1", "-ar", "11025", "-f", "s16le", pcm);
          using var expected = new MemoryStream();
          foreach (var block in CupContainer.RenderAudio(container)) {
            Assert.That(block.StartSample * 2, Is.EqualTo(expected.Length), path);
            var samples = new byte[checked(block.Samples.Length * 2)];
            for (var i = 0; i < block.Samples.Length; ++i)
              BinaryPrimitives.WriteInt16LittleEndian(samples.AsSpan(i * 2), block.Samples.Span[i]);
            expected.Write(samples);
          }
          Assert.That(File.ReadAllBytes(pcm), Is.EqualTo(expected.ToArray()), path);
        } else {
          var decoder = VideoFormatRegistry.CreateDecoder(stream);
          var packets = CupContainer.ReadPackets(container, 0).ToArray();
          using var expected = new MemoryStream();
          foreach (var packet in packets) {
            Assert.That(decoder.TryDecode(packet, out var image), Is.True, path);
            Assert.That(image.Width, Is.EqualTo(stream.Width), path);
            Assert.That(image.Height, Is.EqualTo(stream.Height), path);
            expected.Write(image.ToRgb24());
          }
          var (decoded, diagnostic, pixels) = FFmpegOracle.TryDecodePictures(avi, stream.Width, stream.Height, packets.Length);
          Assert.That(decoded, Is.True, path + ": " + diagnostic);
          Assert.That(pixels, Is.EqualTo(expected.ToArray()), path);
        }
        ++compared;
      } finally {
        directory.Delete(recursive: true);
      }
    }
    Assert.That(compared, Is.GreaterThan(0), "No matching CUP samples were compared.");
  }

  private static void _Run(string executable, params string[] arguments) {
    var start = new ProcessStartInfo(executable) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Oracle did not start.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("Oracle timed out: " + executable);
    }
    Assert.That(process.ExitCode, Is.Zero, stdout.Result + stderr.Result);
  }
}
