using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.PhotoMotion;

namespace Hawkynt.FileFormats.Video.Tests.Formats.PhotoMotion;

/// <summary>Set PHOTOMOTION_SAMPLES to a directory of films, such as those of samples.ffmpeg.org/game-formats/alg-mm/.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class PhotoMotionRealSampleOracleTests {

  [Test]
  public void FilmsMatchFFmpegAndComeBackByteForByte() {
    var root = Environment.GetEnvironmentVariable("PHOTOMOTION_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set PHOTOMOTION_SAMPLES to a directory of PhotoMotion films.");
    FFmpegOracle.RequireAvailable();
    var paths = Directory.EnumerateFiles(root!).Where(static p => Path.GetExtension(p).ToLowerInvariant() is ".mm" or ".mmm").ToArray();
    Assert.That(paths, Is.Not.Empty);

    foreach (var path in paths) {
      var name = Path.GetFileName(path);
      var bytes = File.ReadAllBytes(path);
      Assert.That(VideoFormatRegistry.Detect(bytes).ToString(), Is.EqualTo("PhotoMotion"), name);
      var container = PhotoMotionContainer.FromBytes(bytes);
      var streams = PhotoMotionContainer.Streams(container);
      var packets = PhotoMotionContainer.ReadPackets(container).ToArray();
      Assert.That(VideoIO.Mux<PhotoMotionWriter>(streams, packets).AsSpan().SequenceEqual(bytes), Is.True, $"{name}: written back");

      var decoder = PhotoMotionVideoDecoder.Create(streams[0]);
      var encoder = PhotoMotionVideoEncoder.Create(streams[0]);
      var checker = PhotoMotionVideoDecoder.Create(encoder.DescribeStream());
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
      var sound = packets.Where(static p => p.StreamIndex == 1).SelectMany(static p => p.Data.ToArray()).ToArray();
      Assert.That(sound.AsSpan().SequenceEqual(_Run(path, "-map", "0:a:0", "-f", "u8", "-")), Is.True, $"{name}: sound");
    }
  }

  private static string[] _PictureHashes(string path)
    => [.. System.Text.Encoding.ASCII.GetString(_Run(path, "-map", "0:v:0", "-fps_mode", "passthrough", "-pix_fmt", "rgb24", "-f", "framemd5", "-")).Split('\n')
      .Where(static l => l.Length > 0 && l[0] != '#').Select(static l => l.Split(',')[^1].Trim())];

  private static byte[] _Run(string path, params string[] output) {
    var info = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in (string[])["-v", "error", "-f", "mm", "-i", path, .. output])
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var errors = process.StandardError.ReadToEndAsync();
    using var result = new MemoryStream();
    process.StandardOutput.BaseStream.CopyTo(result);
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, errors.GetAwaiter().GetResult());
    return result.ToArray();
  }
}
