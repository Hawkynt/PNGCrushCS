using System;
using FileFormat.Jpeg;
using NUnit.Framework;

namespace FileFormat.Jpeg.Tests;

/// <summary>Decoding at a half, a quarter and an eighth of the size.</summary>
/// <remarks>
/// A reduced inverse DCT gives each output sample the mean of the full-size samples it stands for,
/// before those were rounded and clamped. So the reference is the full decode box-filtered by the
/// scale, and the two agree to within that rounding. The tolerances are libjpeg-turbo's: its
/// djpeg -scale 1/N, run on the files these tests make and on camera-sized ones, came out bit for bit
/// equal to this decoder at every scale, and differs from the box-filtered full decode by a mean
/// of about half a level and at most three.
/// </remarks>
[TestFixture]
public sealed class ScaledDecodeTests {

  private const int _WIDTH = 101;
  private const int _HEIGHT = 67;

  private static byte[] _Picture(int width, int height) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var o = (y * width + x) * 3;
        pixels[o] = (byte)(40 + 180 * x / width);
        pixels[o + 1] = (byte)(30 + 200 * y / height);
        pixels[o + 2] = (byte)(200 - 150 * (x + y) / (width + height));
      }

    return pixels;
  }

  private static byte[] _Encode(JpegMode mode, JpegSubsampling subsampling, bool grayscale = false) {
    var pixels = _Picture(_WIDTH, _HEIGHT);
    if (grayscale) {
      // The encoder takes one byte a pixel for a grey picture.
      var gray = new byte[_WIDTH * _HEIGHT];
      for (var i = 0; i < gray.Length; ++i)
        gray[i] = pixels[i * 3 + 1];
      pixels = gray;
    }

    return JpegWriter.LossyEncode(pixels, _WIDTH, _HEIGHT, 92, mode, subsampling, optimizeHuffman: true, grayscale);
  }

  private static (double Mean, int Max) _CompareWithBoxedFull(JpegFile full, JpegFile scaled, int scale) {
    const int channels = 3;
    double total = 0;
    var max = 0;
    var count = 0;
    for (var y = 0; y < scaled.Height; ++y)
      for (var x = 0; x < scaled.Width; ++x)
        for (var c = 0; c < channels; ++c) {
          long sum = 0;
          var samples = 0;
          for (var sy = y * scale; sy < Math.Min(full.Height, (y + 1) * scale); ++sy)
            for (var sx = x * scale; sx < Math.Min(full.Width, (x + 1) * scale); ++sx) {
              sum += full.RgbPixelData![(sy * full.Width + sx) * 3 + c];
              ++samples;
            }

          var expected = (int)Math.Round(sum / (double)samples);
          var actual = scaled.RgbPixelData![(y * scaled.Width + x) * 3 + c];
          var difference = Math.Abs(expected - actual);
          total += difference;
          max = Math.Max(max, difference);
          ++count;
        }

    return (total / count, max);
  }

  [Test]
  [Category("Unit")]
  public void FromSpan_ScaleOne_IsTheFullDecode() {
    var bytes = _Encode(JpegMode.Baseline, JpegSubsampling.Chroma420);

    var full = JpegReader.FromSpan(bytes);
    var scaled = JpegReader.FromSpan(bytes, 1);

    Assert.That(scaled.Width, Is.EqualTo(full.Width));
    Assert.That(scaled.Height, Is.EqualTo(full.Height));
    Assert.That(scaled.RgbPixelData, Is.EqualTo(full.RgbPixelData));
    Assert.That(scaled.RawJpegBytes, Is.Not.Null);
  }

  [TestCase(3)]
  [TestCase(0)]
  [TestCase(16)]
  [Category("Unit")]
  public void FromSpan_ScaleThatTheDctDoesNotOffer_Throws(int scale) {
    var bytes = _Encode(JpegMode.Baseline, JpegSubsampling.Chroma444);

    Assert.Throws<ArgumentOutOfRangeException>(() => JpegReader.FromSpan(bytes, scale));
  }

  [Test]
  [Category("Unit")]
  public void FromSpan_Reduced_KeepsNoStreamToTranscode() {
    var bytes = _Encode(JpegMode.Baseline, JpegSubsampling.Chroma420);

    Assert.That(JpegReader.FromSpan(bytes, 4).RawJpegBytes, Is.Null);
  }

  [TestCase(JpegMode.Baseline, JpegSubsampling.Chroma444, 2)]
  [TestCase(JpegMode.Baseline, JpegSubsampling.Chroma444, 4)]
  [TestCase(JpegMode.Baseline, JpegSubsampling.Chroma444, 8)]
  [TestCase(JpegMode.Baseline, JpegSubsampling.Chroma420, 2)]
  [TestCase(JpegMode.Baseline, JpegSubsampling.Chroma420, 4)]
  [TestCase(JpegMode.Baseline, JpegSubsampling.Chroma420, 8)]
  [TestCase(JpegMode.Progressive, JpegSubsampling.Chroma444, 8)]
  [Category("Unit")]
  public void FromSpan_Reduced_IsTheFullDecodeBoxFiltered(JpegMode mode, JpegSubsampling subsampling, int scale) {
    var bytes = _Encode(mode, subsampling);

    var full = JpegReader.FromSpan(bytes);
    var scaled = JpegReader.FromSpan(bytes, scale);

    Assert.That(scaled.Width, Is.EqualTo((_WIDTH + scale - 1) / scale));
    Assert.That(scaled.Height, Is.EqualTo((_HEIGHT + scale - 1) / scale));
    var (mean, max) = _CompareWithBoxedFull(full, scaled, scale);
    Assert.That(mean, Is.LessThan(1.0), $"mean difference {mean:F2}");
    Assert.That(max, Is.LessThanOrEqualTo(4), $"largest difference {max}");
  }

  [Test]
  [Category("Unit")]
  public void FromSpan_Reduced_UnevenlySubsampledChroma_IsUpsampled() {
    // 4:2:2 halves chroma across but not down, which no square block reduction can make up, so its
    // chroma is reduced like luma and stretched across afterwards: close, not exact.
    var bytes = _Encode(JpegMode.Baseline, JpegSubsampling.Chroma422);

    var full = JpegReader.FromSpan(bytes);
    var scaled = JpegReader.FromSpan(bytes, 4);

    Assert.That(scaled.Width, Is.EqualTo((_WIDTH + 3) / 4));
    var (mean, _) = _CompareWithBoxedFull(full, scaled, 4);
    Assert.That(mean, Is.LessThan(3.0), $"mean difference {mean:F2}");
  }

  [TestCase(2)]
  [TestCase(8)]
  [Category("Unit")]
  public void FromSpan_Reduced_Grayscale(int scale) {
    var bytes = _Encode(JpegMode.Baseline, JpegSubsampling.Chroma444, grayscale: true);

    var full = JpegReader.FromSpan(bytes);
    var scaled = JpegReader.FromSpan(bytes, scale);

    Assert.That(scaled.IsGrayscale, Is.True);
    var (mean, _) = _CompareWithBoxedFull(full, scaled, scale);
    Assert.That(mean, Is.LessThan(1.0));
  }

  [Test]
  [Category("Unit")]
  public void FromSpan_Eighth_OfAProgressiveFile_MatchesTheBaselineOfTheSameCoefficients() {
    // Lossless transcoding keeps every coefficient, so the two files hold the same DC values and an
    // eighth-size decode of unsubsampled components — which reads nothing else — must come out
    // byte for byte the same, even though the progressive one skips its AC scans and the baseline
    // one reads through them.
    var baseline = _Encode(JpegMode.Baseline, JpegSubsampling.Chroma444);
    var progressive = JpegWriter.LosslessTranscode(baseline, JpegMode.Progressive, optimizeHuffman: true, stripMetadata: true);

    var fromBaseline = JpegReader.FromSpan(baseline, 8);
    var fromProgressive = JpegReader.FromSpan(progressive, 8);

    Assert.That(fromProgressive.RgbPixelData, Is.EqualTo(fromBaseline.RgbPixelData));
  }

  [Test]
  [Category("Unit")]
  public void FromSpan_Eighth_OfSubsampledChroma_NeedsNoUpsampling() {
    // At an eighth, 4:2:0 chroma is reduced by a quarter instead and so arrives at the picture's own
    // size. Interpolating a 7-sample chroma row to 13, which is what happened before, put colour
    // fringes of up to fifteen levels along the edges.
    var bytes = _Encode(JpegMode.Baseline, JpegSubsampling.Chroma420);

    var (_, max) = _CompareWithBoxedFull(JpegReader.FromSpan(bytes), JpegReader.FromSpan(bytes, 8), 8);

    Assert.That(max, Is.LessThanOrEqualTo(3));
  }
}
