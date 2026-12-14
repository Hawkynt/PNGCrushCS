using System;
using System.Diagnostics;
using System.Linq;

namespace FileFormat.Jpeg.Tests;

/// <summary>
/// Wall-clock timings of the lossy encoder on camera-sized pictures.
/// </summary>
/// <remarks>
/// Advisory only: for each mode they print the fastest of a few runs, the one least disturbed by
/// whatever else the machine is doing, and fail solely when an encode takes absurdly long, so a
/// slow build agent cannot turn them red. The figures quoted in the encoder's history come from
/// these.
/// </remarks>
[TestFixture]
[Category("Performance")]
public sealed class JpegEncoderPerformanceTests {

  /// <summary>A photograph-like picture: smooth gradients with some texture, so every stage has work.</summary>
  private static byte[] _Photo(int width, int height) {
    var pixels = new byte[width * height * 3];
    var random = new Random(12345);
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 3;
      var noise = random.Next(24);
      pixels[at] = (byte)((x * 255 / width + noise) & 0xFF);
      pixels[at + 1] = (byte)((y * 255 / height + (x ^ y) % 32) & 0xFF);
      pixels[at + 2] = (byte)(((x + y) / 7 + noise) & 0xFF);
    }

    return pixels;
  }

  [TestCase(4000, 3000, JpegMode.Baseline, JpegSubsampling.Chroma420)]
  [TestCase(4000, 3000, JpegMode.Progressive, JpegSubsampling.Chroma420)]
  [TestCase(6000, 4000, JpegMode.Baseline, JpegSubsampling.Chroma420)]
  [TestCase(6000, 4000, JpegMode.Baseline, JpegSubsampling.Chroma444)]
  [TestCase(6000, 4000, JpegMode.Progressive, JpegSubsampling.Chroma420)]
  public void Encode_CameraSizedPicture(int width, int height, JpegMode mode, JpegSubsampling subsampling) {
    var pixels = _Photo(width, height);
    JpegWriter.LossyEncode(pixels, 256, 256, 90, mode, subsampling, true, false); // warm the JIT

    var times = new double[7];
    var size = 0;
    for (var run = 0; run < times.Length; ++run) {
      var watch = Stopwatch.StartNew();
      size = JpegWriter.LossyEncode(pixels, width, height, 90, mode, subsampling, true, false).Length;
      times[run] = watch.Elapsed.TotalMilliseconds;
    }

    var fastest = times.Min();
    TestContext.Out.WriteLine($"{width}x{height} {mode} {subsampling}: fastest of {times.Length} {fastest:F0} ms, {size} bytes");
    Assert.That(fastest, Is.LessThan(60_000));
  }
}
