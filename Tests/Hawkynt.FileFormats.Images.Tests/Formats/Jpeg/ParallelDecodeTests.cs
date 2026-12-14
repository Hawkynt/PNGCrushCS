using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Jpeg.Tests;

/// <summary>The decoder's parallel and vector paths, each against the plain path it stands in for.</summary>
/// <remarks>
/// A large picture is entropy-decoded in chunks that find their own way into step with the stream, its
/// progressive scans run side by side, and its blocks are transformed eight lanes at a time. None of
/// that may change a sample. A thread below normal priority makes the decoder keep to that thread and
/// the plain paths, so the same file decoded both ways has to come out the same — intact, cut short
/// and with bytes overwritten, where the parallel path's guesses meet data that makes no sense.
/// </remarks>
[TestFixture]
public sealed class ParallelDecodeTests {

  /// <summary>A picture with enough texture that its entropy data runs to a megabyte or so.</summary>
  private static byte[] _Photo(int width, int height, int seed) {
    var pixels = new byte[width * height * 3];
    var random = new Random(seed);
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 3;
      var noise = random.Next(64);
      pixels[at] = (byte)((x * 255 / width + noise) & 0xFF);
      pixels[at + 1] = (byte)((y * 255 / height + (x ^ y) % 48) & 0xFF);
      pixels[at + 2] = (byte)(((x + y) / 5 + noise) & 0xFF);
    }

    return pixels;
  }

  /// <summary>Decodes on a thread of the given priority: normal lets the decoder spread out, below normal keeps it on that thread.</summary>
  private static (int Width, int Height, byte[]? Pixels, string? Error) _DecodeAt(byte[] jpeg, int scale, ThreadPriority priority) {
    (int, int, byte[]?, string?) result = default;
    var thread = new Thread(() => {
      try {
        var file = JpegReader.FromSpan(jpeg, scale);
        result = (file.Width, file.Height, file.RgbPixelData, null);
      } catch (Exception ex) {
        result = (0, 0, null, ex.GetType().Name + ": " + ex.Message);
      }
    }) { Priority = priority };
    thread.Start();
    thread.Join();
    return result;
  }

  private static void _AssertSameBothWays(byte[] jpeg, string label) {
    foreach (var scale in new[] { 1, 8 }) {
      var plain = _DecodeAt(jpeg, scale, ThreadPriority.BelowNormal);
      var parallel = _DecodeAt(jpeg, scale, ThreadPriority.Normal);
      Assert.That(parallel.Error, Is.EqualTo(plain.Error), $"{label} 1/{scale}: error");
      Assert.That((parallel.Width, parallel.Height), Is.EqualTo((plain.Width, plain.Height)), $"{label} 1/{scale}: size");
      if (plain.Pixels == null)
        continue;

      var first = Enumerable.Range(0, plain.Pixels.Length).FirstOrDefault(i => parallel.Pixels![i] != plain.Pixels[i], -1);
      Assert.That(first, Is.EqualTo(-1), $"{label} 1/{scale}: first different sample");
    }
  }

  /// <summary>Sequential files of every chroma layout, whole, cut short and with bytes overwritten.</summary>
  [Test]
  [Category("Unit")]
  public void SequentialFile_DecodesTheSameInParallelAsOnOneThread(
    [Values(JpegSubsampling.Chroma444, JpegSubsampling.Chroma422, JpegSubsampling.Chroma420)] JpegSubsampling subsampling,
    [Values(false, true)] bool grey
  ) {
    if (grey && subsampling != JpegSubsampling.Chroma444)
      Assert.Ignore("A grey picture has no chroma to subsample.");

    var jpeg = JpegWriter.LossyEncode(_Photo(1600, 1200, 7), 1600, 1200, 95, JpegMode.Baseline, subsampling, true, grey);
    Assert.That(jpeg.Length, Is.GreaterThan(600_000), "enough entropy data for the decode to be spread out");
    _AssertSameBothWays(jpeg, "whole");

    foreach (var cut in new[] { 0.31, 0.77, 0.999 })
      _AssertSameBothWays(jpeg[..(int)(jpeg.Length * cut)], $"cut at {cut}");

    var random = new Random(11);
    for (var trial = 0; trial < 3; ++trial) {
      var damaged = (byte[])jpeg.Clone();
      for (var i = 0; i < 12; ++i)
        damaged[random.Next(jpeg.Length / 10, jpeg.Length - 4)] = (byte)random.Next(256);

      _AssertSameBothWays(damaged, $"damaged {trial}");
    }
  }

  /// <summary>Progressive files, whose scans run side by side, the same way.</summary>
  [Test]
  [Category("Unit")]
  public void ProgressiveFile_DecodesTheSameInParallelAsOnOneThread(
    [Values(JpegSubsampling.Chroma444, JpegSubsampling.Chroma420)] JpegSubsampling subsampling
  ) {
    var baseline = JpegWriter.LossyEncode(_Photo(1600, 1200, 9), 1600, 1200, 92, JpegMode.Baseline, subsampling, true, false);
    var jpeg = JpegCoefficientWriter.Write(JpegManagedDecoder.DecodeToCoefficients(baseline), JpegMode.Progressive, optimizeHuffman: true, stripMetadata: true);
    _AssertSameBothWays(jpeg, "whole");
    _AssertSameBothWays(jpeg[..(int)(jpeg.Length * 0.6)], "cut short");
  }

  /// <summary>Large files made by libjpeg, sequential and progressive, sample for sample against djpeg.</summary>
  [Test]
  [Category("Conformance")]
  public void LargeFilesMadeByLibjpeg_DecodeToDjpegsSamples([Values("", "-progressive")] string mode, [Values("2x2", "2x1", "1x1")] string sampling) {
    var directory = Directory.CreateTempSubdirectory("jpeg-parallel-oracle");
    try {
      const int width = 1500, height = 1100;
      var ppm = Path.Combine(directory.FullName, "photo.ppm");
      File.WriteAllBytes(ppm, [.. Encoding.ASCII.GetBytes($"P6\n{width} {height}\n255\n"), .. _Photo(width, height, 3)]);
      var jpeg = Path.Combine(directory.FullName, "photo.jpg");
      var pnm = Path.Combine(directory.FullName, "photo.pnm");
      _Run("cjpeg", $"-quality 95 -sample {sampling},1x1,1x1 {mode} -outfile \"{jpeg}\" \"{ppm}\"");
      _Run("djpeg", $"-pnm -outfile \"{pnm}\" \"{jpeg}\"");

      var expected = File.ReadAllBytes(pnm);
      expected = expected[^(width * height * 3)..];
      var actual = _DecodeAt(File.ReadAllBytes(jpeg), 1, ThreadPriority.Normal);
      Assert.That(actual.Error, Is.Null);
      var first = Enumerable.Range(0, expected.Length).FirstOrDefault(i => actual.Pixels![i] != expected[i], -1);
      Assert.That(first, Is.EqualTo(-1), "first sample that differs from djpeg's");
    } finally {
      try { directory.Delete(recursive: true); } catch (IOException) { /* the temp tree is the OS's problem now */ }
    }
  }

  private static void _Run(string tool, string arguments) {
    using var process = ExternalTool.StartOrIgnore(tool, arguments);
    var complaint = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, $"{tool} {arguments}: {complaint}");
  }

  /// <summary>The vector inverse DCT against the scalar one, on ordinary blocks and on coefficients large enough to overflow.</summary>
  [Test]
  [Category("Unit")]
  public void VectorInverseDct_MatchesTheScalarOne() {
    if (!JpegDctVector.IsSupported)
      Assert.Ignore("This processor has no AVX2.");

    var random = new Random(5);
    var quant = new int[64];
    for (var trial = 0; trial < 20000; ++trial) {
      var coefficients = new short[64];
      var kind = trial % 5;
      for (var i = 0; i < 64; ++i) {
        quant[i] = kind == 4 ? random.Next(1, 65536) : random.Next(1, 100);
        coefficients[i] = kind switch {
          0 => i == 0 ? (short)random.Next(-1024, 1024) : (short)0,
          1 => i < 10 ? (short)random.Next(-200, 200) : (short)0,
          2 => random.Next(4) == 0 ? (short)random.Next(-1024, 1024) : (short)0,
          3 => i % 8 == 0 || i < 8 ? (short)random.Next(-500, 500) : (short)0,
          _ => (short)random.Next(short.MinValue, short.MaxValue + 1),
        };
      }

      var expected = new byte[16 * 8];
      var actual = new byte[16 * 8];
      JpegDct.InverseDctScalar(coefficients, quant, expected, 3, 16);
      JpegDctVector.InverseDct(coefficients, quant, actual, 3, 16);
      Assert.That(actual, Is.EqualTo(expected), $"trial {trial} (kind {kind})");
    }
  }
}
