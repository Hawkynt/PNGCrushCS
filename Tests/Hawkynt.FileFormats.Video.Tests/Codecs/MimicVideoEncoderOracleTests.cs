using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class MimicVideoEncoderOracleTests {

  [TestCase(160, 120)]
  [TestCase(320, 240)]
  [Category("Conformance")]
  public void FFmpegReadsNativePlanesFromAvi(int width, int height) {
    FFmpegOracle.RequireAvailable();
    var encoder = MimicVideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height,
      TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var decoder = MimicVideoDecoder.Create(encoder.DescribeStream());
    var frameBytes = width * height * 3 / 2;
    var pixels = new byte[frameBytes];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        pixels[y * width + x] = (byte)(32 + (x + y) % 192);
    pixels.AsSpan(width * height, width * height / 4).Fill(96);
    pixels.AsSpan(width * height * 5 / 4).Fill(170);
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels };
    using var expected = new MemoryStream();
    var packets = Enumerable.Range(0, 3).Select(index => {
      if (index == 2)
        pixels[0] = 230;
      Assert.That(encoder.TryEncode(image, index, out var packet), Is.True);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      expected.Write(decoded.PixelData);
      return packet;
    }).ToArray();

    var directory = Directory.CreateTempSubdirectory("mimic-oracle");
    try {
      var input = Path.Combine(directory.FullName, "clip.avi");
      var output = Path.Combine(directory.FullName, "decoded.yuv");
      File.WriteAllBytes(input, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var start = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
        RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
      };
      foreach (var argument in new[] {
        "-hide_banner", "-loglevel", "error", "-y", "-c:v", "mimic", "-i", input,
        "-map", "0:v:0", "-fps_mode", "passthrough", "-f", "rawvideo", "-pix_fmt", "yuv420p", output,
      })
        start.ArgumentList.Add(argument);

      using var process = Process.Start(start);
      Assert.That(process, Is.Not.Null);
      var stdout = process!.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60_000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("FFmpeg timed out decoding Mimic.");
      }
      Assert.That(process.ExitCode, Is.Zero, stdout.Result + stderr.Result);
      Assert.That(stderr.Result, Is.Empty);
      Assert.That(File.ReadAllBytes(output), Is.EqualTo(expected.ToArray()));
    } finally {
      directory.Delete(recursive: true);
    }
  }
}
