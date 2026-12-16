using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Crh;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Crh;

[TestFixture]
[Category("ExternalTool")]
[Category("Conformance")]
public sealed class CrhRealSampleOracleTests {

  [TestCase("crh-de", 200, "CRH_DARK_EARTH_SAMPLES")]
  [TestCase("crh-nc", 240, "CRH_NIGHTMARE_CREATURES_SAMPLES")]
  public void CompleteRealClipsAndPacketCopiesMatchNihav(string variant, int height, string corpusVariable) {
    var tool = Environment.GetEnvironmentVariable("CRH_NIHAV_TOOL");
    var root = Environment.GetEnvironmentVariable(corpusVariable);
    if (string.IsNullOrWhiteSpace(tool) || string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive($"Set CRH_NIHAV_TOOL to na_game_tool and {corpusVariable} to the corresponding game corpus.");

    FFmpegOracle.RequireAvailable();
    var files = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(p => Path.GetExtension(p).Equals(".crh", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var temp = Directory.CreateTempSubdirectory("crh-oracle-");
      try {
        var data = File.ReadAllBytes(path);
        var container = CrhContainer.FromBytes(data);
        var streams = CrhContainer.Streams(container);
        Assert.That(streams[0].Height, Is.EqualTo(height), path);
        Assert.That(streams[0].CodecId, Is.EqualTo(variant), path);
        var packets = CrhContainer.ReadPackets(container).ToArray();
        var frames = packets.Where(p => p.StreamIndex == 0).ToArray();
        var copy = Path.Combine(temp.FullName, "copy.crh");
        File.WriteAllBytes(copy, VideoIO.Mux<CrhWriter>(streams, packets));
        Assert.That(File.ReadAllBytes(copy), Is.EqualTo(data), path);

        var originalAvi = Path.Combine(temp.FullName, "original.avi");
        var copyAvi = Path.Combine(temp.FullName, "copy.avi");
        _Run(tool!, variant, path, originalAvi);
        _Run(tool!, variant, copy, copyAvi);
        var (decoded, detail, expected) = FFmpegOracle.TryDecodePictures(originalAvi, 320, height, frames.Length);
        Assert.That(decoded, Is.True, detail);
        var (copyDecoded, copyDetail, copied) = FFmpegOracle.TryDecodePictures(copyAvi, 320, height, frames.Length);
        Assert.That(copyDecoded, Is.True, copyDetail);
        Assert.That(copied, Is.EqualTo(expected), path);

        var decoder = CrhVideoDecoder.Create(streams[0]);
        for (var index = 0; index < frames.Length; ++index) {
          Assert.That(decoder.TryDecode(frames[index], out var picture), Is.True);
          Assert.That(picture.ToRgb24(), Is.EqualTo(expected.AsSpan(index * 320 * height * 3, 320 * height * 3).ToArray()),
            $"{path}, frame {index}");
        }

        var audio = AviContainer.FromFile(new FileInfo(originalAvi));
        var track = AviContainer.Streams(audio).Single(s => s.Kind == MediaStreamKind.Audio);
        Assert.That(track.SampleRate, Is.EqualTo(streams[1].SampleRate), path);
        Assert.That(track.Channels, Is.EqualTo(streams[1].Channels), path);
        Assert.That(track.BitsPerSample, Is.EqualTo(16), path);
        var expectedAudio = AviContainer.ReadPackets(audio, track.Index).SelectMany(p => p.Data.ToArray()).ToArray();
        var samples = packets.Where(p => p.StreamIndex == 1)
          .SelectMany(p => CrhAudioDecoder.Decode(p.Data.Span, streams[1].Channels)).ToArray();
        var actualAudio = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; ++i)
          BinaryPrimitives.WriteInt16LittleEndian(actualAudio.AsSpan(i * 2), samples[i]);
        Assert.That(actualAudio, Is.EqualTo(expectedAudio), path);
      } finally {
        temp.Delete(recursive: true);
      }
    }
  }

  private static void _Run(string tool, string variant, string input, string output) {
    var info = new ProcessStartInfo(tool) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in new[] { "-f", variant, input, output })
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(300_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail($"NihAV timed out on {input}.");
    }
    Assert.That(process.ExitCode, Is.Zero, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
    Assert.That(File.Exists(output), Is.True, output);
  }
}
