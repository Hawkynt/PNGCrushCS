using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Yop;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Yop;

/// <summary>Set YOP_SAMPLES to the directory of the complete films from samples.ffmpeg.org/game-formats/yop/.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class YopRealSampleOracleTests {

  [Test]
  public void FilmsMatchFFmpegAndComeBackByteForByte() {
    var root = Environment.GetEnvironmentVariable("YOP_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set YOP_SAMPLES to the directory of complete YOP films.");
    FFmpegOracle.RequireAvailable();
    var paths = Directory.EnumerateFiles(root!, "CIMOVI*").Where(static p => Path.GetExtension(p).Equals(".yop", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(paths, Is.Not.Empty);

    foreach (var path in paths) {
      var name = Path.GetFileName(path);
      var bytes = File.ReadAllBytes(path);
      Assert.That(VideoFormatRegistry.Detect(bytes).ToString(), Is.EqualTo("Yop"), name);
      var container = YopContainer.FromBytes(bytes);
      var streams = YopContainer.Streams(container);
      var packets = YopContainer.ReadPackets(container).ToArray();
      Assert.That(VideoIO.Mux<YopWriter>(streams, packets), Is.EqualTo(bytes), $"{name}: written back");

      var decoder = YopVideoDecoder.Create(streams[0]);
      var encoder = YopVideoEncoder.Create(streams[0]);
      var checker = YopVideoDecoder.Create(streams[0]);
      var pictures = new List<string>();
      foreach (var packet in packets.Where(static p => p.StreamIndex == 0)) {
        Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
        pictures.Add(Convert.ToHexString(MD5.HashData(picture.ToRgb24())).ToLowerInvariant());
        Assert.That(encoder.TryEncode(picture, packet.PresentationTimestamp, out var coded), Is.True);
        Assert.That(checker.TryDecode(coded, out var again), Is.True);
        Assert.That(again.PixelData.AsSpan().SequenceEqual(picture.PixelData), Is.True, $"{name}: encoded again");
        Assert.That(again.Palette, Is.EqualTo(picture.Palette), name);
      }

      Assert.That(pictures, Is.EqualTo(_PictureHashes(path)), $"{name}: pictures");
      var codec = new YopAdpcmCodec();
      Assert.That(packets.Where(static p => p.StreamIndex == 1).SelectMany(p => codec.Decode(p.Data.Span)).ToArray().AsSpan()
        .SequenceEqual(YopFilms.PlayWithFFmpeg(path)), Is.True, $"{name}: sound");
    }
  }

  private static string[] _PictureHashes(string path) {
    var info = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in new[] { "-v", "error", "-f", "yop", "-i", path, "-map", "0:v:0", "-pix_fmt", "rgb24", "-f", "framemd5", "-" })
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var errors = process.StandardError.ReadToEndAsync();
    var lines = process.StandardOutput.ReadToEnd().Split('\n');
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, errors.GetAwaiter().GetResult());
    return [.. lines.Where(static l => l.Length > 0 && l[0] != '#').Select(static l => l.Split(',')[^1].Trim())];
  }
}
