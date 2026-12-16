using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.EligeFx;

namespace Hawkynt.FileFormats.Video.Tests.Formats.EligeFx;

/// <summary>Checks the original PCMania corpus without redistributing the game assets.</summary>
[TestFixture]
[Category("ExternalTool")]
[Category("Conformance")]
public sealed class EligeFxOracleTests {

  [TestCase("1.mov")]
  [TestCase("2.mov")]
  [TestCase("3_1.mov")]
  [TestCase("3_2.mov")]
  [TestCase("3_3.mov")]
  [TestCase("4_1.mov")]
  [TestCase("4_2.mov")]
  [TestCase("4_3.mov")]
  [TestCase("4_4.mov")]
  [TestCase("5_1.mov")]
  [TestCase("5_2.mov")]
  [TestCase("5_3.mov")]
  [TestCase("5_4.mov")]
  [TestCase("6.mov")]
  public void OriginalAndRemuxHaveIdenticalPicturesAndPacketCount(string name) {
    var corpus = Environment.GetEnvironmentVariable("ELIGE_FX_SAMPLES");
    if (string.IsNullOrWhiteSpace(corpus))
      Assert.Inconclusive("Set ELIGE_FX_SAMPLES to the original PCMania anima/muere directory.");

    var executable = RequireOracle();
    var input = Path.Combine(corpus!, name);
    Assert.That(File.Exists(input), Is.True, $"Missing corpus member: {input}");
    var data = File.ReadAllBytes(input);
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.EligeFx));
    var container = EligeFxContainer.FromBytes(data);
    var streams = EligeFxContainer.Streams(container);
    var stream = streams.Single();
    var directory = Directory.CreateTempSubdirectory("fxcorpus");
    try {
      // Ask the independent reader first: a valid mask-bearing sample must not disappear
      // from the comparison merely because our packet walker cannot yet handle it.
      var originalAvi = Path.Combine(directory.FullName, "original.avi");
      Convert(executable, input, originalAvi);
      var oracleStreams = VideoFormatRegistry.ReadStreams(File.ReadAllBytes(originalAvi));
      var oracleVideo = oracleStreams.Single(s => s.Kind == MediaStreamKind.Video);
      Assert.Multiple(() => {
        Assert.That(stream.Width, Is.EqualTo(oracleVideo.Width));
        Assert.That(stream.Height, Is.EqualTo(oracleVideo.Height));
        Assert.That(oracleStreams.Any(s => s.Kind == MediaStreamKind.Audio), Is.False,
          "The documented FX layout has no audio stream.");
      });

      var packets = EligeFxContainer.ReadPackets(container).ToArray();
      Assert.That(packets, Is.Not.Empty);
      var remux = VideoFormatRegistry.Mux(VideoFormat.EligeFx, streams, packets, EligeFxContainer.Metadata(container));
      Assert.That(remux, Is.EqualTo(data), "Packet-copy remux must preserve the entire original FX file.");
      var remuxPath = Path.Combine(directory.FullName, "remux.mov");
      File.WriteAllBytes(remuxPath, remux);
      var remuxAvi = Path.Combine(directory.FullName, "remux.avi");
      Convert(executable, remuxPath, remuxAvi);

      var (originalDecoded, originalDiagnostic, expected) = FFmpegOracle.TryDecodePictures(
        originalAvi, stream.Width, stream.Height, packets.Length);
      Assert.That(originalDecoded, Is.True, originalDiagnostic);
      var (remuxDecoded, remuxDiagnostic, actual) = FFmpegOracle.TryDecodePictures(
        remuxAvi, stream.Width, stream.Height, packets.Length);
      Assert.That(remuxDecoded, Is.True, remuxDiagnostic);
      Assert.That(actual, Is.EqualTo(expected), "Every expanded RGB24 frame must match after remux.");

      var changedSignature = (byte[])data.Clone();
      changedSignature[0] ^= 1;
      Assert.That(VideoFormatRegistry.Detect(changedSignature), Is.Not.EqualTo(VideoFormat.EligeFx));

      // Cut through a frame rather than a header; completed packets must remain accessible.
      var cutFrame = Array.FindLastIndex(packets, p => p.Data.Length > 1);
      if (cutFrame >= 0) {
        var offset = 32 + packets.Take(cutFrame).Sum(p => p.Data.Length);
        var truncated = data[..(offset + packets[cutFrame].Data.Length / 2)];
        using var walk = EligeFxContainer.ReadPackets(EligeFxContainer.FromBytes(truncated)).GetEnumerator();
        for (var i = 0; i < cutFrame; ++i) {
          Assert.That(walk.MoveNext(), Is.True);
          Assert.That(walk.Current.Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()));
        }

        Assert.Throws<InvalidDataException>(() => walk.MoveNext());
      }
    } finally {
      directory.Delete(recursive: true);
    }
  }

  internal static string RequireOracle() {
    var executable = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(executable))
      Assert.Inconclusive("Set NIHAV_GAME_TOOL to the na_game_tool 0.6.0 executable.");

    FFmpegOracle.RequireAvailable();
    return executable!;
  }

  internal static void Convert(string executable, string input, string output) {
    var start = new ProcessStartInfo(executable) {
      UseShellExecute = false,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
    };
    foreach (var argument in new[] { "-f", "fx", input, output })
      start.ArgumentList.Add(argument);

    using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start na_game_tool.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(60_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("na_game_tool did not finish in 60 seconds.");
    }

    Assert.That(process.ExitCode, Is.Zero, stdout.Result + stderr.Result);
    Assert.That(File.Exists(output), Is.True, "na_game_tool did not produce an AVI file.");
  }
}
