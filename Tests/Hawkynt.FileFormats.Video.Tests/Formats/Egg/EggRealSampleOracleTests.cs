using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Egg;

[TestFixture]
public sealed class EggRealSampleOracleTests {

  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void EverySampleAndItsPacketCopyProduceIdenticalOraclePictures() {
    var directory = Environment.GetEnvironmentVariable("EGG_SAMPLES");
    var executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)
        || string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
      Assert.Inconclusive("Set EGG_SAMPLES and NA_GAME_TOOL to the sample directory and NihAV executable.");

    var samples = Directory.GetFiles(directory!, "*.egg").OrderBy(static path => path, StringComparer.Ordinal).ToArray();
    Assert.That(samples, Is.Not.Empty);
    var scratch = Directory.CreateTempSubdirectory("egg-oracle");
    try {
      foreach (var sample in samples) {
        var original = File.ReadAllBytes(sample);
        Assert.That(VideoFormatRegistry.Detect(original), Is.EqualTo(VideoFormat.Egg), sample);
        var corrupt = (byte[])original.Clone();
        corrupt[0] ^= 1;
        Assert.That(VideoFormatRegistry.Detect(corrupt), Is.Not.EqualTo(VideoFormat.Egg), sample);

        var packets = VideoFormatRegistry.ReadPackets(original).ToArray();
        Assert.That(VideoFormatRegistry.ReadStreams(original).Single().DeclaredFrameCount, Is.EqualTo(packets.Length));
        var copyPath = Path.Combine(scratch.FullName, "copy.egg");
        File.WriteAllBytes(copyPath, EggPacketFixture.Assemble(packets));
        var originalAvi = Path.Combine(scratch.FullName, "original.avi");
        var copyAvi = Path.Combine(scratch.FullName, "copy.avi");
        _Convert(executable!, sample, originalAvi);
        _Convert(executable!, copyPath, copyAvi);

        var expected = File.ReadAllBytes(originalAvi);
        var actual = File.ReadAllBytes(copyAvi);
        var expectedStream = VideoFormatRegistry.ReadStreams(expected).Single();
        var actualStream = VideoFormatRegistry.ReadStreams(actual).Single();
        Assert.That(expectedStream.Kind, Is.EqualTo(MediaStreamKind.Video), sample);
        Assert.That(actualStream.Kind, Is.EqualTo(MediaStreamKind.Video), sample);
        Assert.That((actualStream.Width, actualStream.Height, actualStream.Codec),
          Is.EqualTo((expectedStream.Width, expectedStream.Height, expectedStream.Codec)), sample);
        var expectedPictures = VideoFormatRegistry.ReadPackets(expected).ToArray();
        var actualPictures = VideoFormatRegistry.ReadPackets(actual).ToArray();
        Assert.That(expectedPictures.Length, Is.EqualTo(packets.Length), sample);
        Assert.That(actualPictures.Length, Is.EqualTo(expectedPictures.Length), sample);
        for (var i = 0; i < expectedPictures.Length; ++i)
          Assert.That(actualPictures[i].Data.Span.SequenceEqual(expectedPictures[i].Data.Span), Is.True,
            $"{sample}: oracle picture {i} differs after packet copy.");

        if (packets.Length != 0) {
          var cut = original[..^1];
          using var reader = VideoFormatRegistry.ReadPackets(cut).GetEnumerator();
          for (var i = 0; i < packets.Length - 1; ++i) {
            Assert.That(reader.MoveNext(), Is.True, sample);
            Assert.That(reader.Current.Data.Span.SequenceEqual(packets[i].Data.Span), Is.True, sample);
          }

          Assert.Throws<InvalidDataException>(() => reader.MoveNext());
        }

        File.Delete(originalAvi);
        File.Delete(copyAvi);
      }
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  private static void _Convert(string executable, string input, string output) {
    var info = new ProcessStartInfo(executable) {
      UseShellExecute = false,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
    };
    foreach (var argument in new[] { "-f", "egg", input, output })
      info.ArgumentList.Add(argument);

    using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start NihAV.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120000)) {
      process.Kill(entireProcessTree: true);
      process.WaitForExit();
      Assert.Fail($"NihAV timed out on {input}.");
    }

    Assert.That(process.ExitCode, Is.Zero, $"{input}: {stdout.GetAwaiter().GetResult()} {stderr.GetAwaiter().GetResult()}");
    Assert.That(File.Exists(output), Is.True, $"NihAV did not write {output}.");
  }
}
