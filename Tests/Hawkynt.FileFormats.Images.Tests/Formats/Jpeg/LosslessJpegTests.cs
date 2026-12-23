using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;

namespace FileFormat.Jpeg.Tests;

/// <summary>Lossless JPEG (ITU-T T.81 process 14, SOF3): decoder and encoder, against libjpeg-turbo.</summary>
[TestFixture]
public sealed class LosslessJpegTests {

  private static ushort[] _Picture(int width, int height, int channels, int precision, int seed) {
    var maximum = (1 << precision) - 1;
    var random = new Random(seed);
    var samples = new ushort[width * height * channels];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        for (var c = 0; c < channels; ++c) {
          var smooth = (long)x * (c + 2) * maximum / Math.Max(1, width - 1) / 3 + (long)y * maximum / Math.Max(1, height - 1) / 2;
          samples[(y * width + x) * channels + c] = (ushort)((smooth + random.Next(Math.Max(1, maximum / 12))) % (maximum + 1));
        }

    return samples;
  }

  /// <summary>Samples as djpeg's PNM holds them: a byte each up to 255, two big-endian above.</summary>
  private static byte[] _Raster(ushort[] samples, int precision)
    => precision > 8 ? samples.SelectMany(s => new[] { (byte)(s >> 8), (byte)s }).ToArray() : samples.Select(s => (byte)s).ToArray();

  [Test]
  public void Vectors_DecodeToDjpegsSamples() {
    foreach (var (name, jpeg, sha) in JpegLosslessVectors.Files) {
      var decoded = JpegReader.FromBytes(jpeg);
      Assert.That(decoded.Process, Is.EqualTo(JpegCodingProcess.Lossless), name);
      Assert.That(decoded.Samples, Is.Not.Null, name);
      Assert.That(Convert.ToHexStringLower(SHA256.HashData(_Raster(decoded.Samples!, decoded.SamplePrecision))), Is.EqualTo(sha), name);
    }
  }

  [Test]
  public void Vectors_WrittenBackUnchanged() {
    foreach (var (name, jpeg, _) in JpegLosslessVectors.Files)
      Assert.That(JpegWriter.ToBytes(JpegReader.FromBytes(jpeg)), Is.EqualTo(jpeg), name);
  }

  [Test]
  public void Vectors_ReportPredictorAndPointTransform() {
    var file = JpegReader.FromBytes(JpegLosslessVectors.Files[1].Jpeg);
    Assert.That((file.LosslessPredictor, file.LosslessPointTransform, file.SamplePrecision), Is.EqualTo((4, 2, 12)));
  }

  [Test]
  public void RoundTrip_EveryPredictorAndPrecision(
    [Values(1, 2, 3, 4, 5, 6, 7)] int predictor,
    [Values(2, 7, 8, 12, 16)] int precision,
    [Values(1, 3)] int channels
  ) {
    foreach (var (width, height) in new[] { (1, 1), (5, 3), (31, 17) }) {
      var samples = _Picture(width, height, channels, precision, width * 7 + precision);
      var jpeg = JpegLosslessEncoder.Encode(samples, width, height, channels, precision, predictor, 0);
      var decoded = JpegReader.FromBytes(jpeg);
      Assert.That(decoded.Samples, Is.EqualTo(samples), $"{width}x{height}");
      Assert.That(decoded.SamplePrecision, Is.EqualTo(precision));
      Assert.That(decoded.IsGrayscale, Is.EqualTo(channels == 1));
    }
  }

  [Test]
  public void PointTransform_DropsTheLowBits([Values(1, 3)] int pointTransform) {
    var samples = _Picture(19, 7, 3, 12, 3);
    var jpeg = JpegLosslessEncoder.Encode(samples, 19, 7, 3, 12, 4, pointTransform);
    var expected = samples.Select(s => (ushort)(s >> pointTransform << pointTransform)).ToArray();
    Assert.That(JpegReader.FromBytes(jpeg).Samples, Is.EqualTo(expected));
  }

  [Test]
  public void RawImage_SixteenBitsRoundTrip() {
    var samples = _Picture(9, 5, 3, 16, 11);
    var pixels = samples.SelectMany(s => new[] { (byte)(s >> 8), (byte)s }).ToArray();
    var raw = new RawImage { Width = 9, Height = 5, Format = PixelFormat.Rgb48, PixelData = pixels };
    var file = JpegFile.FromRawImageLossless(raw, predictor: 6);
    var bytes = JpegWriter.ToBytes(file);
    var back = JpegFile.ToRawImage(JpegReader.FromBytes(bytes));
    Assert.That(back.Format, Is.EqualTo(PixelFormat.Rgb48));
    Assert.That(back.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  public void RawImage_GreyEightBitsRoundTrip() {
    var grey = Enumerable.Range(0, 12 * 4).Select(i => (byte)(i * 5)).ToArray();
    var raw = new RawImage { Width = 12, Height = 4, Format = PixelFormat.Gray8, PixelData = grey };
    var back = JpegFile.ToRawImage(JpegReader.FromBytes(JpegWriter.ToBytes(JpegFile.FromRawImageLossless(raw))));
    Assert.That(back.Format, Is.EqualTo(PixelFormat.Gray8));
    Assert.That(back.PixelData, Is.EqualTo(grey));
  }

  [Test]
  public void ScaledDecode_GivesTheReducedSize() {
    var jpeg = JpegLosslessVectors.Files[2].Jpeg;
    var full = JpegReader.FromBytes(jpeg);
    var half = JpegReader.FromSpan(jpeg, 2);
    Assert.That((half.Width, half.Height), Is.EqualTo(((full.Width + 1) / 2, (full.Height + 1) / 2)));
  }

  [Test]
  public void Planes_AreHandedOut() {
    var planes = JpegManagedDecoder.DecodeToPlanes(JpegLosslessVectors.Files[4].Jpeg, upsample: false);
    Assert.That(planes.Planes, Has.Length.EqualTo(3));
    Assert.That(planes.Planes[0], Has.Length.EqualTo(24 * 16));
    Assert.That(planes.Planes[1], Has.Length.EqualTo(12 * 8));
  }

  [Test]
  public void Transcode_IsRefused()
    => Assert.That(() => JpegManagedDecoder.DecodeToCoefficients(JpegLosslessVectors.Files[0].Jpeg), Throws.InstanceOf<NotSupportedException>());

  [Test]
  public void YCbCr_IsRefusedByName()
    => Assert.That(() => JpegReader.FromBytes(JpegLosslessVectors.YCbCr), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("YCbCr"));

  [Test]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var jpeg = JpegLosslessVectors.Files[0].Jpeg.ToArray();
    var sof = Enumerable.Range(2, jpeg.Length - 3).First(i => jpeg[i] == 0xFF && jpeg[i + 1] == 0xC3);
    jpeg[sof + 5] = jpeg[sof + 6] = jpeg[sof + 7] = jpeg[sof + 8] = 0xFF;
    Assert.That(() => JpegReader.FromBytes(jpeg), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void Truncated_IsReadOrRefused() {
    foreach (var (_, jpeg, _) in JpegLosslessVectors.Files)
      for (var length = 2; length < jpeg.Length; length += 13)
        try {
          JpegReader.FromBytes(jpeg[..length]);
        } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException) {
          // refused
        }
  }

  [Test]
  public void Encoder_RefusesBadParameters() {
    var samples = new ushort[4];
    Assert.That(() => JpegLosslessEncoder.Encode(samples, 2, 2, 1, 8, 0, 0), Throws.InstanceOf<ArgumentException>());
    Assert.That(() => JpegLosslessEncoder.Encode(samples, 2, 2, 1, 8, 8, 0), Throws.InstanceOf<ArgumentException>());
    Assert.That(() => JpegLosslessEncoder.Encode(samples, 2, 2, 1, 1, 1, 0), Throws.InstanceOf<ArgumentException>());
    Assert.That(() => JpegLosslessEncoder.Encode(samples, 2, 2, 1, 8, 1, 8), Throws.InstanceOf<ArgumentException>());
    Assert.That(() => JpegLosslessEncoder.Encode([300, 0, 0, 0], 2, 2, 1, 8, 1, 0), Throws.InstanceOf<ArgumentException>());
  }

  /// <summary>cjpeg's lossless files at every predictor, several precisions, point transforms and restarts decode to its input.</summary>
  [Test]
  [Category("Conformance")]
  public void CjpegFiles_DecodeToTheirSource(
    [Values(1, 2, 3, 4, 5, 6, 7)] int predictor,
    [Values(2, 8, 12, 16)] int precision
  ) => LibjpegTools.InScratch("ljpeg-cjpeg", directory => {
    foreach (var (width, height, channels) in new[] { (1, 1, 1), (7, 5, 3), (33, 17, 1), (40, 9, 3) })
      foreach (var (pointTransform, restart) in new[] { (0, 0), (1, 2) }) {
        var samples = _Picture(width, height, channels, precision, predictor * 13 + width);
        var name = $"{width}x{height}x{channels}-p{precision}-psv{predictor}-pt{pointTransform}-r{restart}";
        var pnm = LibjpegTools.WritePnm(directory, name, samples, width, height, channels, (1 << precision) - 1);
        var output = Path.Combine(directory.FullName, name + ".jpg");
        var options = $"-precision {precision} -lossless {predictor},{pointTransform} {(restart > 0 ? $"-restart {restart}" : "")}";
        LibjpegTools.Run("cjpeg", $"{options} -outfile \"{output}\" \"{pnm}\"");
        var decoded = JpegReader.FromBytes(File.ReadAllBytes(output));
        var expected = samples.Select(s => (ushort)(s >> pointTransform << pointTransform)).ToArray();
        Assert.That(decoded.Samples, Is.EqualTo(expected), name);
      }
  });

  /// <summary>djpeg decodes our lossless files to the samples they were made from.</summary>
  [Test]
  [Category("Conformance")]
  public void OurFiles_DecodeInDjpeg([Values(1, 4, 7)] int predictor, [Values(3, 8, 10, 16)] int precision)
    => LibjpegTools.InScratch("ljpeg-djpeg", directory => {
      foreach (var (width, height, channels) in new[] { (1, 1, 1), (7, 5, 3), (33, 17, 1), (40, 9, 3) }) {
        var samples = _Picture(width, height, channels, precision, predictor + width);
        var name = $"{width}x{height}x{channels}-p{precision}-psv{predictor}";
        var (expected, djpegChannels, maximum) = LibjpegTools.Djpeg(directory, name, JpegLosslessEncoder.Encode(samples, width, height, channels, precision, predictor, 0));
        Assert.That((djpegChannels, maximum), Is.EqualTo((channels, (1 << precision) - 1)), name);
        Assert.That(expected, Is.EqualTo(samples), name);
      }
    });

  /// <summary>Real lossless files from a directory named by LOSSLESS_JPEG_SAMPLES (e.g. the codestreams of rii-mango's DICOM test set) decode as djpeg decodes them.</summary>
  [Test]
  [Category("Conformance")]
  public void SampleDirectory_DecodesLikeDjpeg() {
    var path = Environment.GetEnvironmentVariable("LOSSLESS_JPEG_SAMPLES");
    if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
      Assert.Ignore("LOSSLESS_JPEG_SAMPLES names no directory of lossless JPEG files");

    LibjpegTools.InScratch("ljpeg-samples", directory => {
      foreach (var file in Directory.GetFiles(path!, "*.jpg")) {
        var (expected, _, _) = LibjpegTools.DjpegFile(directory, Path.GetFileNameWithoutExtension(file), file);
        Assert.That(JpegReader.FromBytes(File.ReadAllBytes(file)).Samples, Is.EqualTo(expected), file);
      }
    });
  }
}
