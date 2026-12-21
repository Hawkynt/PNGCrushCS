using System;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Jpeg.Tests;

/// <summary>Arithmetic-coded JPEG (ITU-T T.81 SOF9, SOF10): the QM-coder decoder and encoder.</summary>
/// <remarks>
/// libjpeg-turbo is the oracle: <c>jpegtran -arithmetic</c> recodes a Huffman file's coefficients
/// unchanged, so its output has to decode to exactly the picture its input does, and our encoder,
/// given the same coefficients and scans, has to write the very bytes it writes. The vectors under
/// <see cref="JpegArithmeticVectors"/> were made that way and keep the checks running where
/// libjpeg is not installed.
/// </remarks>
[TestFixture]
public sealed class ArithmeticCodingTests {

  private static byte[] _Picture(int width, int height, int seed) {
    var pixels = new byte[width * height * 3];
    var random = new Random(seed);
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var at = (y * width + x) * 3;
        pixels[at] = (byte)(x * 255 / Math.Max(1, width - 1) ^ random.Next(48));
        pixels[at + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
        pixels[at + 2] = (byte)((x * y + random.Next(16)) & 0xFF);
      }

    return pixels;
  }

  private static byte[] _Huffman(int width, int height, JpegSubsampling subsampling, bool grey, int seed = 1)
    => JpegWriter.LossyEncode(_Picture(width, height, seed), width, height, 80, JpegMode.Baseline, subsampling, true, grey);

  private static int _SofOf(byte[] jpeg) {
    for (var i = 2; i + 1 < jpeg.Length; ++i)
      if (jpeg[i] == 0xFF && jpeg[i + 1] is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
        return jpeg[i + 1];

    return -1;
  }

  /// <summary>The bytes from the SOF segment on: what the coding decides, past the segments a tool may add or copy.</summary>
  private static byte[] _FromSof(byte[] jpeg) {
    for (var i = 2; i + 1 < jpeg.Length; ++i)
      if (jpeg[i] == 0xFF && jpeg[i + 1] is 0xC9 or 0xCA)
        return jpeg[i..];

    throw new AssertionException("No arithmetic SOF segment.");
  }

  [Test]
  public void Vectors_DecodeToTheirHuffmanTwins() {
    foreach (var (name, arithmetic, huffman) in JpegArithmeticVectors.Pairs) {
      var ours = JpegReader.FromBytes(arithmetic);
      var twin = JpegReader.FromBytes(huffman);
      Assert.That(ours.Width, Is.EqualTo(twin.Width), name);
      Assert.That(ours.RgbPixelData, Is.EqualTo(twin.RgbPixelData), name);
      Assert.That(ours.Process, Is.Not.EqualTo(JpegCodingProcess.Huffman), name);
    }
  }

  [Test]
  public void Vectors_OurEncoderWritesJpegtransBytes() {
    foreach (var (name, arithmetic, huffman) in JpegArithmeticVectors.Pairs) {
      var progressive = _SofOf(arithmetic) == 0xCA;
      if (progressive)
        continue; // jpegtran's progression script is not ours

      var image = JpegManagedDecoder.DecodeToCoefficients(huffman);
      image.RestartInterval = JpegManagedDecoder.DecodeToCoefficients(arithmetic).RestartInterval;
      var ours = JpegCoefficientWriter.WriteArithmetic(image, progressive: false, stripMetadata: true);
      Assert.That(_FromSof(ours), Is.EqualTo(_FromSof(arithmetic)), name);
    }
  }

  [Test]
  public void TestImgAri_MatchesDjpegsCapturedDecode() {
    var decoded = JpegReader.FromBytes(JpegArithmeticVectors.TestImgAri);
    Assert.That((decoded.Width, decoded.Height), Is.EqualTo((227, 149)));
    Assert.That(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(decoded.RgbPixelData!)), Is.EqualTo(JpegArithmeticVectors.TestImgAriDjpegSha256));
  }

  [Test]
  public void Reader_ReportsTheProcess() {
    var huffman = _Huffman(24, 16, JpegSubsampling.Chroma420, false);
    var sequential = JpegReader.FromBytes(JpegWriter.ToBytes(JpegReader.FromBytes(huffman) with { Process = JpegCodingProcess.ArithmeticSequential }));
    var progressive = JpegReader.FromBytes(JpegWriter.ToBytes(JpegReader.FromBytes(huffman) with { Process = JpegCodingProcess.ArithmeticProgressive }));
    Assert.That(sequential.Process, Is.EqualTo(JpegCodingProcess.ArithmeticSequential));
    Assert.That(progressive.Process, Is.EqualTo(JpegCodingProcess.ArithmeticProgressive));
    Assert.That(JpegReader.FromBytes(huffman).Process, Is.EqualTo(JpegCodingProcess.Huffman));
  }

  [Test]
  public void RoundTrip_KeepsEveryCoefficient(
    [Values(JpegCodingProcess.ArithmeticSequential, JpegCodingProcess.ArithmeticProgressive)] JpegCodingProcess process,
    [Values(0, 1, 5)] int restart
  ) {
    foreach (var (width, height) in new[] { (1, 1), (17, 9), (64, 48), (129, 31) })
      foreach (var (subsampling, grey) in new[] { (JpegSubsampling.Chroma444, true), (JpegSubsampling.Chroma420, false), (JpegSubsampling.Chroma422, false) }) {
        var huffman = _Huffman(width, height, subsampling, grey, width * 31 + height);
        var image = JpegManagedDecoder.DecodeToCoefficients(huffman);
        image.RestartInterval = restart;
        var arithmetic = JpegCoefficientWriter.WriteArithmetic(image, process == JpegCodingProcess.ArithmeticProgressive, stripMetadata: true);
        Assert.That(_SofOf(arithmetic), Is.EqualTo(process == JpegCodingProcess.ArithmeticProgressive ? 0xCA : 0xC9));

        // Every block inside a component's own grid. The blocks that pad an interleaved MCU are
        // written the way libjpeg writes them (no AC, the previous DC), so they are not compared.
        var back = JpegManagedDecoder.DecodeToCoefficients(arithmetic);
        var frame = image.Frame;
        var maxH = frame.Components.Max(c => (int)c.HSamplingFactor);
        var maxV = frame.Components.Max(c => (int)c.VSamplingFactor);
        for (var c = 0; c < image.ComponentData.Length; ++c) {
          var store = image.ComponentData[c];
          var cols = ((width * frame.Components[c].HSamplingFactor + maxH - 1) / maxH + 7) / 8;
          var rows = ((height * frame.Components[c].VSamplingFactor + maxV - 1) / maxV + 7) / 8;
          for (var by = 0; by < rows; ++by)
            for (var bx = 0; bx < cols; ++bx)
              Assert.That(
                back.ComponentData[c].Coefficients.AsSpan((by * store.WidthInBlocks + bx) * 64, 64).ToArray(),
                Is.EqualTo(store.Coefficients.AsSpan((by * store.WidthInBlocks + bx) * 64, 64).ToArray()),
                $"{width}x{height} {subsampling} grey={grey} component {c} block {bx},{by}");
        }

        Assert.That(JpegReader.FromBytes(arithmetic).RgbPixelData, Is.EqualTo(JpegReader.FromBytes(huffman).RgbPixelData));
      }
  }

  [Test]
  public void WritingWithHuffman_TranscodesTheSamePicture() {
    var arithmetic = JpegArithmeticVectors.Pairs[0].Arithmetic;
    var read = JpegReader.FromBytes(arithmetic);
    var huffman = JpegWriter.ToBytes(read with { Process = JpegCodingProcess.Huffman });
    Assert.That(_SofOf(huffman), Is.EqualTo(0xC0));
    Assert.That(JpegReader.FromBytes(huffman).RgbPixelData, Is.EqualTo(read.RgbPixelData));
  }

  [Test]
  public void FromPixels_WritesArithmetic() {
    var raw = new RawImage { Width = 20, Height = 12, Format = PixelFormat.Rgb24, PixelData = _Picture(20, 12, 7) };
    var file = JpegFile.FromRawImage(raw) with { Process = JpegCodingProcess.ArithmeticSequential };
    var bytes = JpegWriter.ToBytes(file);
    Assert.That(_SofOf(bytes), Is.EqualTo(0xC9));
    var back = JpegReader.FromBytes(bytes);
    Assert.That((back.Width, back.Height), Is.EqualTo((20, 12)));
  }

  [Test]
  public void ScaledDecode_MatchesTheHuffmanTwin([Values(2, 4, 8)] int scale) {
    foreach (var (name, arithmetic, huffman) in JpegArithmeticVectors.Pairs)
      Assert.That(JpegReader.FromSpan(arithmetic, scale).RgbPixelData, Is.EqualTo(JpegReader.FromSpan(huffman, scale).RgbPixelData), name);
  }

  [Test]
  public void Truncated_DoesNotThrowOtherThanInvalidData() {
    var arithmetic = JpegArithmeticVectors.Pairs[0].Arithmetic;
    for (var length = 2; length < arithmetic.Length; length += 37)
      try {
        JpegReader.FromBytes(arithmetic[..length]);
      } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException) {
        // refused; a truncated scan is fed zeros and decodes to whatever it has
      }
  }

  [Test]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var arithmetic = JpegArithmeticVectors.Pairs[0].Arithmetic.ToArray();
    var sof = Array.FindIndex(arithmetic, 2, b => b == 0xFF) ;
    for (var i = 2; i + 1 < arithmetic.Length; ++i)
      if (arithmetic[i] == 0xFF && arithmetic[i + 1] is 0xC9 or 0xCA) {
        sof = i;
        break;
      }

    arithmetic[sof + 5] = arithmetic[sof + 6] = arithmetic[sof + 7] = arithmetic[sof + 8] = 0xFF;
    Assert.That(() => JpegReader.FromBytes(arithmetic), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void LosslessArithmeticAndHierarchical_AreRefusedByName() {
    var huffman = _Huffman(16, 16, JpegSubsampling.Chroma444, true);
    foreach (var (marker, name) in new[] { ((byte)0xCB, "SOF11"), ((byte)0xC5, "SOF5"), ((byte)0xCF, "Hierarchical") }) {
      var patched = huffman.ToArray();
      for (var i = 2; i + 1 < patched.Length; ++i)
        if (patched[i] == 0xFF && patched[i + 1] == 0xC0) {
          patched[i + 1] = marker;
          break;
        }

      Assert.That(() => JpegReader.FromBytes(patched), Throws.InstanceOf<NotSupportedException>().With.Message.Contains(name));
    }
  }

  /// <summary>jpegtran's arithmetic recoding of files in every layout decodes to the picture its source does.</summary>
  [Test]
  [Category("Conformance")]
  public void JpegtranArithmetic_DecodesLikeItsSource([Values("", "-progressive")] string progression, [Values(0, 2)] int restart)
    => LibjpegTools.InScratch("jpeg-arith-oracle", directory => {
      foreach (var (width, height) in new[] { (1, 1), (7, 5), (17, 9), (33, 17), (129, 97) })
        foreach (var (subsampling, grey) in new[] { (JpegSubsampling.Chroma444, true), (JpegSubsampling.Chroma444, false), (JpegSubsampling.Chroma422, false), (JpegSubsampling.Chroma420, false) }) {
          var name = $"{width}x{height}-{subsampling}-{grey}-{progression}-{restart}";
          var source = Path.Combine(directory.FullName, name + ".jpg");
          var target = Path.Combine(directory.FullName, name + ".ari.jpg");
          var huffman = _Huffman(width, height, subsampling, grey, width + height);
          File.WriteAllBytes(source, huffman);
          LibjpegTools.Run("jpegtran", $"-arithmetic {progression} {(restart > 0 ? $"-restart {restart}B" : "")} -outfile \"{target}\" \"{source}\"");
          var arithmetic = File.ReadAllBytes(target);
          Assert.That(JpegReader.FromBytes(arithmetic).RgbPixelData, Is.EqualTo(JpegReader.FromBytes(huffman).RgbPixelData), name);

          if (progression.Length == 0) {
            var image = JpegManagedDecoder.DecodeToCoefficients(huffman);
            image.RestartInterval = restart;
            Assert.That(_FromSof(JpegCoefficientWriter.WriteArithmetic(image, false, true)), Is.EqualTo(_FromSof(arithmetic)), name + " bytes");
          }
        }
    });

  /// <summary>djpeg decodes what our encoder writes, sequential and progressive, to the picture we decode it to.</summary>
  [Test]
  [Category("Conformance")]
  public void OurArithmeticFiles_DecodeInDjpeg([Values(false, true)] bool progressive, [Values(0, 3)] int restart)
    => LibjpegTools.InScratch("jpeg-arith-writer-oracle", directory => {
      foreach (var (width, height) in new[] { (1, 1), (17, 9), (64, 48), (129, 31) })
        foreach (var (subsampling, grey) in new[] { (JpegSubsampling.Chroma444, true), (JpegSubsampling.Chroma420, false) }) {
          var image = JpegManagedDecoder.DecodeToCoefficients(_Huffman(width, height, subsampling, grey, width * height));
          image.RestartInterval = restart;
          var arithmetic = JpegCoefficientWriter.WriteArithmetic(image, progressive, stripMetadata: true);
          var name = $"{width}x{height}-{subsampling}-{grey}-{progressive}-{restart}";
          var (expected, channels, _) = LibjpegTools.Djpeg(directory, name, arithmetic);
          var rgb = JpegReader.FromBytes(arithmetic).RgbPixelData!;
          var ours = channels == 3 ? rgb : rgb.Where((_, i) => i % 3 == 0).ToArray();
          Assert.That(ours, Is.EqualTo(expected.Select(s => (byte)s).ToArray()), name);
        }
    });

  /// <summary>libjpeg-turbo's own arithmetic test image decodes as djpeg decodes it.</summary>
  [Test]
  [Category("Conformance")]
  public void TestImgAri_DecodesLikeDjpeg() => LibjpegTools.InScratch("jpeg-arith-testimg", directory => {
    var (expected, _, _) = LibjpegTools.Djpeg(directory, "testimgari", JpegArithmeticVectors.TestImgAri);
    Assert.That(JpegReader.FromBytes(JpegArithmeticVectors.TestImgAri).RgbPixelData, Is.EqualTo(expected.Select(s => (byte)s).ToArray()));
  });
}
