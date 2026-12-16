using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.DataEastSegaCd;

namespace Hawkynt.FileFormats.Video.Tests.Formats.DataEastSegaCd;

/// <summary>Independent picture and audio checks against the NihAV game-tool AVI output.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class DataEastSegaCdOracleTests {

  [Test]
  public void RealFilesAndTheirRemuxesMatchNihav() {
    var root = Environment.GetEnvironmentVariable("DATA_EAST_SEGA_CD_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set DATA_EAST_SEGA_CD_SAMPLES to extracted Data East movie BIN files.");
    var oracle = _RequireOracle();
    var samples = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(path => Path.GetExtension(path).Equals(".bin", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(samples, Is.Not.Empty);
    foreach (var source in samples)
      _Compare(oracle, File.ReadAllBytes(source), Path.GetFileName(source));
  }

  internal static void CheckConstructedWriter() {
    var oracle = _RequireOracle();
    // Two Cobra Command records with real geometry, asymmetric stereo and distinct palettes.
    const int size = 0x6000;
    var file = new byte[2 * size];
    for (var i = 0; i < 2; ++i) {
      var record = file.AsSpan(i * size, size);
      record[..2000].Fill(0x11);
      record.Slice(0x800, 2000).Fill(0x82);
      record[0x1003] = i == 0 ? (byte)0x0e : (byte)0xe0;
      record.Slice(0x1040, 192 * 160 / 2).Fill(0x11);
    }
    _Compare(oracle, file, "constructed Cobra Command");
  }

  private static string _RequireOracle() {
    var executable = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
      Assert.Inconclusive("Set NIHAV_GAME_TOOL to the NihAV game-tool executable (0.6.0).");
    FFmpegOracle.RequireAvailable();
    return executable!;
  }

  private static void _Compare(string oracle, byte[] input, string name) {
    var container = DataEastSegaCdContainer.FromBytes(input);
    var streams = DataEastSegaCdContainer.Streams(container);
    var packets = DataEastSegaCdContainer.ReadPackets(container).ToArray();
    var video = streams[0];
    var audio = streams[1];
    var videoPackets = packets.Where(p => p.StreamIndex == 0).ToArray();
    var audioPackets = packets.Where(p => p.StreamIndex == 1).ToArray();
    Assert.That(VideoFormatRegistry.Detect(input), Is.EqualTo(VideoFormat.DataEastSegaCd), name);
    Assert.That(audioPackets.Length, Is.EqualTo(videoPackets.Length), name);
    var remux = VideoIO.Mux<DataEastSegaCdWriter>(streams, packets, DataEastSegaCdContainer.Metadata(container));
    Assert.That(remux, Is.EqualTo(input), name + ": remux bytes");

    var directory = Directory.CreateTempSubdirectory("data-east-sega-cd");
    try {
      var originalPath = Path.Combine(directory.FullName, "original.bin");
      var copyPath = Path.Combine(directory.FullName, "copy.bin");
      File.WriteAllBytes(originalPath, input);
      File.WriteAllBytes(copyPath, remux);
      var originalAvi = Path.Combine(directory.FullName, "original.avi");
      var copyAvi = Path.Combine(directory.FullName, "copy.avi");
      _Run(oracle, "-f", video.CodecId!, originalPath, originalAvi);
      _Run(oracle, "-f", video.CodecId!, copyPath, copyAvi);

      foreach (var path in new[] { originalAvi, copyAvi }) {
        var oracleStreams = VideoFormatRegistry.ReadStreams(File.ReadAllBytes(path));
        var oracleVideo = oracleStreams.Single(s => s.Kind == MediaStreamKind.Video);
        var oracleAudio = oracleStreams.Single(s => s.Kind == MediaStreamKind.Audio);
        Assert.That(oracleVideo.Width, Is.EqualTo(video.Width), name);
        Assert.That(oracleVideo.Height, Is.EqualTo(video.Height), name);
        Assert.That(oracleAudio.Channels, Is.EqualTo(audio.Channels), name);
        Assert.That(oracleAudio.SampleRate, Is.EqualTo(audio.SampleRate), name);
        Assert.That(oracleVideo.FrameRate.ToDouble(), Is.EqualTo(video.FrameRate.ToDouble()).Within(0.001), name);
        var (decoded, output, pixels) = FFmpegOracle.TryDecodePictures(path, video.Width, video.Height, videoPackets.Length);
        Assert.That(decoded, Is.True, name + ": " + output);
        var decoder = VideoFormatRegistry.CreateDecoder(video);
        var frameBytes = checked(video.Width * video.Height * 3);
        for (var i = 0; i < videoPackets.Length; ++i) {
          Assert.That(decoder.TryDecode(videoPackets[i], out var picture), Is.True, name);
          Assert.That(picture.PixelData.AsSpan().SequenceEqual(pixels.AsSpan(i * frameBytes, frameBytes)),
            Is.True, $"{name}: RGB24 frame {i}");
        }

        var raw = path + ".pcm";
        _Run(FFmpegOracle.ExecutablePath!, "-v", "error", "-y", "-i", path, "-map", "0:a:0",
          "-c:a", "pcm_u8", "-f", "u8", raw);
        var pcm = File.ReadAllBytes(raw);
        var expectedPcm = audioPackets.SelectMany(packet => DataEastSegaCdPcm.DecodeUnsigned8(packet.Data.Span)).ToArray();
        Assert.That(pcm.Length, Is.EqualTo(expectedPcm.Length), name + ": PCM sample count");
        Assert.That(pcm.AsSpan().SequenceEqual(expectedPcm), Is.True, name + ": PCM samples");
      }
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static void _Run(string executable, params string[] arguments) {
    var info = new ProcessStartInfo(executable) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    foreach (var argument in arguments)
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {executable}.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail($"{executable} timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
  }
}
