using System;
using System.Diagnostics;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Ubb2;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ubb2;

[TestFixture]
[Category("ExternalTool")]
public sealed class Ubb2RealSampleOracleTests {

  [Test]
  public void RealSamplesAgreeWithNihavAndSurvivePacketCopy() {
    var tool = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL");
    var samples = Environment.GetEnvironmentVariable("UBB2_SAMPLES");
    if (string.IsNullOrWhiteSpace(tool) || string.IsNullOrWhiteSpace(samples) || !Directory.Exists(samples))
      Assert.Inconclusive("Set NIHAV_GAME_TOOL and UBB2_SAMPLES to an oracle executable and a directory of real UBB2 files.");
    FFmpegOracle.RequireAvailable();

    var paths = Directory.EnumerateFiles(samples!, "*", SearchOption.AllDirectories)
      .Where(p => Path.GetExtension(p).Equals(".ubb", StringComparison.OrdinalIgnoreCase)
        || Path.GetExtension(p).Equals(".hnm", StringComparison.OrdinalIgnoreCase)).ToArray();
    if (paths.Length == 0)
      Assert.Inconclusive("No UBB/HNM files found.");

    var folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    Directory.CreateDirectory(folder);
    var measured = 0;
    try {
      foreach (var path in paths) {
        var data = File.ReadAllBytes(path);
        if (Ubb2Container.MatchesSignature(data) != true)
          continue;
        ++measured;
        Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Ubb2), path);
        var container = Ubb2Container.FromBytes(data);
        var streams = Ubb2Container.Streams(container);
        var packets = Ubb2Container.ReadPackets(container).ToArray();
        var copy = VideoIO.Mux<Ubb2Writer>(streams, packets);
        var copiedPackets = Ubb2Container.ReadPackets(Ubb2Container.FromBytes(copy)).ToArray();
        Assert.That(copiedPackets.Length, Is.EqualTo(packets.Length), path);
        for (var i = 0; i < packets.Length; ++i) {
          Assert.That(copiedPackets[i].Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()), path);
          Assert.That(copiedPackets[i].ContainerPrivateData.ToArray(), Is.EqualTo(packets[i].ContainerPrivateData.ToArray()), path);
          Assert.That(copiedPackets[i].PresentationTimestamp, Is.EqualTo(packets[i].PresentationTimestamp), path);
          Assert.That(copiedPackets[i].StreamIndex, Is.EqualTo(packets[i].StreamIndex), path);
        }
        var copyPath = Path.Combine(folder, "copy.ubb");
        var originalAvi = Path.Combine(folder, "original.avi");
        var copiedAvi = Path.Combine(folder, "copy.avi");
        File.WriteAllBytes(copyPath, copy);
        _Run(tool!, "-f", "hnm5", path, originalAvi);
        _Run(tool!, "-f", "hnm5", copyPath, copiedAvi);

        var frames = VideoFormatRegistry.DecodeFrames(data).ToArray();
        Assert.That(frames, Is.Not.Empty, path);
        var video = streams[0];
        Assert.That(frames.All(f => f.Image.Width == video.Width && f.Image.Height == video.Height), Is.True, path);
        var expected = frames.SelectMany(f => f.Image.ToRgb24()).ToArray();
        var (decoded, detail, pictures) = FFmpegOracle.TryDecodePictures(originalAvi, video.Width, video.Height, frames.Length);
        Assert.That(decoded, Is.True, path + ": " + detail);
        Assert.That(pictures, Is.EqualTo(expected), path + ": managed RGB24");
        var (copyDecoded, copyDetail, copyPictures) = FFmpegOracle.TryDecodePictures(copiedAvi, video.Width, video.Height, frames.Length);
        Assert.That(copyDecoded, Is.True, path + ": " + copyDetail);
        Assert.That(copyPictures, Is.EqualTo(pictures), path + ": remux RGB24");

        if (streams.Count > 1) {
          var originalPcm = Path.Combine(folder, "original.pcm");
          var copiedPcm = Path.Combine(folder, "copy.pcm");
          _Run(FFmpegOracle.ExecutablePath!, "-v", "error", "-y", "-i", originalAvi, "-map", "0:a:0", "-f", "s16le", originalPcm);
          _Run(FFmpegOracle.ExecutablePath!, "-v", "error", "-y", "-i", copiedAvi, "-map", "0:a:0", "-f", "s16le", copiedPcm);
          var oraclePcm = File.ReadAllBytes(originalPcm);
          Assert.That(File.ReadAllBytes(copiedPcm), Is.EqualTo(oraclePcm), path + ": remux PCM");
          Assert.That(streams[1].Channels, Is.InRange(1, 2), path + ": inferred channel count");
          var decoder = new Ubb2AudioDecoder(streams[1].Channels);
          var samples16 = packets.Where(p => p.StreamIndex == 1).SelectMany(decoder.Decode).ToArray();
          var managedPcm = new byte[checked(samples16.Length * 2)];
          for (var i = 0; i < samples16.Length; ++i)
            BinaryPrimitives.WriteInt16LittleEndian(managedPcm.AsSpan(i * 2), samples16[i]);
          Assert.That(managedPcm, Is.EqualTo(oraclePcm), path + ": managed PCM16");
        }
        File.Delete(originalAvi);
        File.Delete(copiedAvi);
      }
      Assert.That(measured, Is.GreaterThan(0), "No supplied files have the UBB2 signature.");
    } finally {
      Directory.Delete(folder, recursive: true);
    }
  }

  private static void _Run(string executable, params string[] arguments) {
    var start = new ProcessStartInfo(executable) { UseShellExecute = false };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Oracle did not start.");
    if (!process.WaitForExit(120000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("Oracle exceeded the two-minute timeout.");
    }
    Assert.That(process.ExitCode, Is.Zero, executable);
  }
}
