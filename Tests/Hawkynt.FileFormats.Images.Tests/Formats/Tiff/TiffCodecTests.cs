using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Tiff.Tests;

/// <summary>The compressions TIFF borrows from other formats and from libtiff's extensions: ZSTD, LZMA, JBIG, WebP, JPEG XL, JPEG 2000, LERC, SGILOG and PixarLog.</summary>
/// <remarks>
/// The fixtures are GDAL's autotest TIFFs (MIT) and libtiff's logluv-3c-16b.tiff, plus files written for
/// these tests with libtiff 4.7.2 (logl, logluv24/32, pixar8/16/f, bilevel_JBIG through tiffcp) and with
/// tifffile 2026.12.12 and imagecodecs 2026.11.11 (rgb/gray_JPEG2000, bilevel). The expected digests are the
/// first sixteen hex digits of SHA-256 over the samples tifffile decodes, interleaved and little-endian
/// (for the masked LERC floats, with the masked pixels set to NaN 0x7FC00000 as libtiff sets them);
/// the .libtiff.hex files are what libtiff's scanline interface returns, as floats for SGILOG.
/// </remarks>
[TestFixture]
public sealed class TiffCodecTests {

  private static string _Path(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "TiffCodecs", name);

  private static TiffFile _Read(string name) => TiffReader.FromFile(new FileInfo(_Path(name)));

  private static string _Digest(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data))[..16];

  [TestCase("byte_ZSTD.tif", "b55a841b7b95be90")]
  [TestCase("byte_ZSTD_tiled.tif", "b55a841b7b95be90")]
  [TestCase("rgbsmall_ZSTD_separate.tif", "a960be1dace1a1a8")]
  [TestCase("byte_LZMA.tif", "b55a841b7b95be90")]
  [TestCase("byte_LZMA_tiled.tif", "b55a841b7b95be90")]
  [TestCase("rgbsmall_LZMA.tif", "a960be1dace1a1a8")]
  [TestCase("rgbsmall_LZMA_tiled_separate.tif", "a960be1dace1a1a8")]
  [TestCase("rgbsmall_WEBP.tif", "a960be1dace1a1a8")]
  [TestCase("rgbsmall_WEBP_RGBA_alpha_omitted.tif", "3c0dee8df32922ae")]
  [TestCase("webp_lossless_rgba_alpha_fully_opaque.tif", "3f08979d8b3a4700")]
  [TestCase("byte_JXL.tif", "b55a841b7b95be90")]
  [TestCase("byte_jxl_deprecated_50002.tif", "b55a841b7b95be90")]
  [TestCase("byte_jxl_dng_1_7_52546.tif", "b55a841b7b95be90")]
  [TestCase("rgbsmall_JXL_separate.tif", "a960be1dace1a1a8")]
  [TestCase("jxl-rgbi.tif", "da22a7e6f718e079")]
  [TestCase("rgb_JPEG2000.tif", "cece34d8b2c2ce96")]
  [TestCase("gray_JPEG2000.tif", "450e9fac62e919e1")]
  [TestCase("byte_LERC.tif", "b55a841b7b95be90")]
  [TestCase("byte_LERC_DEFLATE.tif", "b55a841b7b95be90")]
  [TestCase("byte_LERC_ZSTD.tif", "b55a841b7b95be90")]
  [TestCase("rgbsmall_LERC.tif", "a960be1dace1a1a8")]
  [TestCase("lerc_int8.tif", "eee8881cc41fe915")]
  [TestCase("lerc_int16.tif", "838622c2ac973bcb")]
  [TestCase("lerc_uint16.tif", "838622c2ac973bcb")]
  [TestCase("lerc_int32.tif", "c854128ceed3ae92")]
  [TestCase("lerc_uint32.tif", "c854128ceed3ae92")]
  [TestCase("lerc_float32_with_mask.tif", "d9ee5917063c3941")]
  [TestCase("lerc_float64_with_mask.tif", "8003a1935698dbd0")]
  [Category("Unit")]
  public void DecodesAsTifffileDoes(string name, string digest)
    => Assert.That(_Digest(_Read(name).PixelData), Is.EqualTo(digest));

  [Test]
  [Category("Unit")]
  public void JbigStripsDecodeToTheBitsTheyWereMadeFrom() {
    var jbig = _Read("bilevel_JBIG.tif");
    var plain = _Read("bilevel.tif");

    Assert.That(jbig.BitsPerSample, Is.EqualTo(1));
    Assert.That(jbig.PixelData, Is.EqualTo(plain.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void ADamagedZstandardStripIsRefused()
    => Assert.That(() => _Read("byte_zstd_corrupted.tif"), Throws.InstanceOf<InvalidDataException>());

  [Test]
  [Category("Unit")]
  public void A34712StripThatIsNotAJpeg2000CodestreamIsRefused()
    => Assert.That(() => _Read("unsupported_codec_jp2000.tif"), Throws.InstanceOf<InvalidDataException>());

  /// <summary>libtiff's scanlines as written by gen dump: a header line, then each row's bytes in hex.</summary>
  private static byte[] _Libtiff(string name) {
    var lines = File.ReadAllLines(_Path(name));
    return lines.Skip(1).SelectMany(l => Convert.FromHexString(l.Trim())).ToArray();
  }

  [TestCase("pixar8.tif", "pixar8.libtiff.hex")]
  [TestCase("pixar16.tif", "pixar16.libtiff.hex")]
  [TestCase("pixarf.tif", "pixarf.libtiff.hex")]
  [TestCase("logl.tif", "logl.libtiff.hex")]
  [TestCase("uint16_sgilog.tif", "uint16_sgilog.libtiff.hex")]
  [Category("Unit")]
  public void DecodesAsLibtiffDoes(string name, string expected)
    => Assert.That(_Read(name).PixelData, Is.EqualTo(_Libtiff(expected)));

  [TestCase("logluv32.tif", "logluv32.libtiff.hex")]
  [TestCase("logluv24.tif", "logluv24.libtiff.hex")]
  [TestCase("logluv-3c-16b.tiff", "logluv-3c-16b.libtiff.hex")]
  [Category("Unit")]
  public void LogLuvDecodesToLibtiffsXyzTurnedLinearRgb(string name, string expected) {
    var xyz = _Libtiff(expected);
    TiffSgiLog.XyzToRgb(xyz);
    var file = _Read(name);

    Assert.That(file.SampleFormat, Is.EqualTo(3));
    Assert.That(file.SamplesPerPixel, Is.EqualTo(3));
    Assert.That(file.PixelData, Is.EqualTo(xyz));
  }

  [Test]
  [Category("Unit")]
  public void FloatSamplesBecomeFloatPixels() {
    var raw = TiffFile.ToRawImage(_Read("logl.tif"));

    Assert.That(raw.Format, Is.EqualTo(PixelFormat.GrayF32));
    Assert.That(BinaryPrimitives.ReadSingleLittleEndian(raw.PixelData), Is.EqualTo(5000f).Within(5000f * 0.004f));
  }

  [TestCase(5000.0)]
  [TestCase(1.0)]
  [TestCase(0.001)]
  [TestCase(-3.5)]
  [Category("Unit")]
  public void LogLStaysWithinItsStep(double y) {
    var code = TiffSgiLog.LogL16FromY(y);
    var back = TiffSgiLog.LogL16ToY(code);

    // One step is 2^(1/256); the code truncates and decoding takes the middle of the step.
    Assert.That(back / y, Is.InRange(Math.Pow(2, -1.0 / 512) / 1.000001, Math.Pow(2, 1.0 / 512) * 1.000001));
  }

  [Test]
  [Category("Unit")]
  public void LogLuv24NeutralGreyDecodesNeutral() {
    // Le 512 is luminance 2^(-4 + 0.5/64); bin index 0x3FFF is outside the table and falls back to neutral.
    var (x, y, z) = TiffSgiLog.LogLuv24ToXyz(512u << 14 | 0x3FFF);

    Assert.That(y, Is.EqualTo((float)Math.Exp(Math.Log(2) / 64.0 * 512.5 - Math.Log(2) * 12.0)));
    // libtiff's neutral (u', v') = (4/19, 9/19) is the equal-energy white point: X = Y = Z.
    Assert.That(x / y, Is.EqualTo(1f).Within(1e-5));
    Assert.That(z / y, Is.EqualTo(1f).Within(1e-5));
  }

  private static TiffFile _Synthetic(int width, int height, int samples, int bits, Func<int, int> sample) {
    var data = new byte[width * height * samples * bits / 8];
    for (var i = 0; i < width * height * samples; ++i)
      if (bits == 8)
        data[i] = (byte)sample(i);
      else
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), (ushort)sample(i));
    return new TiffFile {
      Width = width, Height = height, SamplesPerPixel = samples, BitsPerSample = bits, PixelData = data,
      ColorMode = samples == 1 ? TiffColorMode.Grayscale : TiffColorMode.Rgb,
    };
  }

  [TestCase(TiffCompression.Zstd, 3, 8)]
  [TestCase(TiffCompression.Zstd, 1, 16)]
  [TestCase(TiffCompression.Lzma, 3, 8)]
  [TestCase(TiffCompression.Lzma, 1, 16)]
  [TestCase(TiffCompression.WebP, 3, 8)]
  [TestCase(TiffCompression.WebP, 4, 8)]
  [TestCase(TiffCompression.JpegXl, 3, 8)]
  [TestCase(TiffCompression.JpegXl, 1, 8)]
  [TestCase(TiffCompression.Jpeg2000, 3, 8)]
  [TestCase(TiffCompression.Jpeg2000, 1, 8)]
  [TestCase(TiffCompression.Lerc, 3, 8)]
  [TestCase(TiffCompression.Lerc, 1, 16)]
  [Category("Unit")]
  public void LosslessCompressionsRoundTrip(TiffCompression compression, int samples, int bits) {
    var file = _Synthetic(37, 21, samples, bits, i => (i * 37 + i / 7 * 11) % (bits == 8 ? 256 : 65536));
    var bytes = TiffWriter.ToBytes(file, compression, stripRowCount: 8);

    Assert.That(TiffReader.FromBytes(bytes).PixelData, Is.EqualTo(file.PixelData));
  }

  [TestCase(TiffCompression.Zstd)]
  [TestCase(TiffCompression.Lzma)]
  [Category("Unit")]
  public void ByteStreamCompressionsTakeThePredictor(TiffCompression compression) {
    var file = _Synthetic(40, 9, 3, 8, i => i % 251);
    var bytes = TiffWriter.ToBytes(file, compression, TiffPredictor.HorizontalDifferencing, stripRowCount: 4, tileWidth: 16, tileHeight: 16);

    Assert.That(TiffReader.FromBytes(bytes).PixelData, Is.EqualTo(file.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void LercFloatsRoundTrip() {
    var file = _Floats(17, 6, 1);
    var back = TiffReader.FromBytes(TiffWriter.ToBytes(file, TiffCompression.Lerc, stripRowCount: 4));

    Assert.That(back.SampleFormat, Is.EqualTo(3));
    Assert.That(back.PixelData, Is.EqualTo(file.PixelData));
  }

  [Test]
  [Category("Integration")]
  public void LibtiffReadsTheJbigThisWrites() {
    var plain = _Read("bilevel.tif");
    var source = Path.Combine(Path.GetTempPath(), $"tiffcodec-{Guid.NewGuid():N}.tif");
    var target = Path.ChangeExtension(source, ".plain.tif");
    try {
      File.WriteAllBytes(source, TiffWriter.ToBytes(plain, TiffCompression.Jbig, stripRowCount: 0));
      using (var process = ExternalTool.StartOrIgnore("tiffcp", $"-c none \"{source}\" \"{target}\"")) {
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.EqualTo(0), process.StandardError.ReadToEnd());
      }

      Assert.That(TiffFile.ToRawImage(TiffReader.FromFile(new FileInfo(target))).PixelData, Is.EqualTo(TiffFile.ToRawImage(plain).PixelData));
    } finally {
      File.Delete(source);
      File.Delete(target);
    }
  }

  [Test]
  [Category("Unit")]
  public void JbigRoundTrips() {
    var plain = _Read("bilevel.tif");
    var bytes = TiffWriter.ToBytes(plain, TiffCompression.Jbig, stripRowCount: 0);

    // Compared as pictures: the padding bits at the end of each row are not part of it.
    Assert.That(TiffFile.ToRawImage(TiffReader.FromBytes(bytes)).PixelData, Is.EqualTo(TiffFile.ToRawImage(plain).PixelData));
  }

  [TestCase(8)]
  [TestCase(16)]
  [Category("Unit")]
  public void PixarLogReadsBackItsOwnTokens(int bits) {
    // PixarLog is lossy; what it keeps is the token, so a second pass changes nothing.
    var file = _Synthetic(19, 7, 3, bits, i => (i * 53) % (bits == 8 ? 256 : 65536));
    var once = TiffReader.FromBytes(TiffWriter.ToBytes(file, TiffCompression.PixarLog, stripRowCount: 4));
    var twice = TiffReader.FromBytes(TiffWriter.ToBytes(once, TiffCompression.PixarLog, stripRowCount: 4));

    // Eight-bit samples map to tokens and back exactly; sixteen-bit ones go through libtiff's
    // fourteen-bit table and may move by a step, as they do in libtiff.
    if (bits == 8)
      Assert.That(twice.PixelData, Is.EqualTo(once.PixelData));
    for (var i = 0; i < file.PixelData.Length; i += bits / 8) {
      var a = bits == 8 ? file.PixelData[i] / 255.0 : BinaryPrimitives.ReadUInt16LittleEndian(file.PixelData.AsSpan(i)) / 65535.0;
      var b = bits == 8 ? once.PixelData[i] / 255.0 : BinaryPrimitives.ReadUInt16LittleEndian(once.PixelData.AsSpan(i)) / 65535.0;
      Assert.That(b, Is.EqualTo(a).Within(0.01), $"sample {i}");
    }
  }

  private static TiffFile _Floats(int width, int height, int samples) {
    var data = new byte[width * height * samples * 4];
    for (var i = 0; i < width * height * samples; ++i)
      BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(i * 4), (i * 37 % 101) / 25f);
    return new TiffFile {
      Width = width, Height = height, SamplesPerPixel = samples, BitsPerSample = 32, SampleFormat = 3, PixelData = data,
      ColorMode = samples == 1 ? TiffColorMode.Grayscale : TiffColorMode.Rgb,
    };
  }

  [Test]
  [Category("Unit")]
  public void PixarLogFloatsRoundTripWithinAToken() {
    var file = _Floats(13, 5, 3);
    var once = TiffReader.FromBytes(TiffWriter.ToBytes(file, TiffCompression.PixarLog, stripRowCount: 4));
    var twice = TiffReader.FromBytes(TiffWriter.ToBytes(once, TiffCompression.PixarLog, stripRowCount: 4));

    Assert.That(once.SampleFormat, Is.EqualTo(3));
    Assert.That(twice.PixelData, Is.EqualTo(once.PixelData));
    for (var i = 0; i < 13 * 5 * 3; ++i) {
      var expected = BinaryPrimitives.ReadSingleLittleEndian(file.PixelData.AsSpan(i * 4));
      var actual = BinaryPrimitives.ReadSingleLittleEndian(once.PixelData.AsSpan(i * 4));
      // The logarithmic part steps by 0.4%; the linear part below 0.018 by about 0.00007.
      Assert.That(actual, Is.EqualTo(expected).Within(0.0001 + expected * 0.003), $"sample {i}");
    }
  }

  [Test]
  [Category("Integration")]
  public void LibtiffReadsTheFloatPixarLogThisWrites() {
    var file = _Floats(21, 9, 3);
    var source = Path.Combine(Path.GetTempPath(), $"tiffcodec-{Guid.NewGuid():N}.tif");
    var target = Path.ChangeExtension(source, ".plain.tif");
    try {
      File.WriteAllBytes(source, TiffWriter.ToBytes(file, TiffCompression.PixarLog, stripRowCount: 4));
      using (var process = ExternalTool.StartOrIgnore("tiffcp", $"-c none \"{source}\" \"{target}\"")) {
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.EqualTo(0), process.StandardError.ReadToEnd());
      }

      Assert.That(TiffReader.FromFile(new FileInfo(target)).PixelData, Is.EqualTo(TiffReader.FromFile(new FileInfo(source)).PixelData));
    } finally {
      File.Delete(source);
      File.Delete(target);
    }
  }

  [TestCase(1)]
  [TestCase(3)]
  [Category("Unit")]
  public void SgiLogRoundTripsWithinItsPrecision(int samples) {
    var file = _Synthetic(23, 6, samples, 16, i => 300 + (i * 977) % 60000);
    var back = TiffReader.FromBytes(TiffWriter.ToBytes(file, TiffCompression.SgiLog, stripRowCount: 4));

    Assert.That(back.SampleFormat, Is.EqualTo(3));
    Assert.That(back.BitsPerSample, Is.EqualTo(32));
    for (var i = 0; i < 23 * 6 * samples; ++i) {
      var expected = BinaryPrimitives.ReadUInt16LittleEndian(file.PixelData.AsSpan(i * 2)) / 65535.0;
      var actual = BinaryPrimitives.ReadSingleLittleEndian(back.PixelData.AsSpan(i * 4));
      // LogL is exact to 0.3%; LogLuv's eight-bit chromaticity costs more per channel.
      Assert.That(actual, Is.EqualTo(expected).Within(samples == 1 ? expected * 0.005 : 0.02 + expected * 0.05), $"sample {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void SgiLogOfFourSamplesIsRefused() {
    var file = _Synthetic(4, 4, 4, 8, i => i);
    Assert.That(() => TiffWriter.ToBytes(file, TiffCompression.SgiLog), Throws.ArgumentException);
  }

  [TestCase("logluv32.tif")]
  [TestCase("pixar8.tif")]
  [TestCase("byte_LZMA.tif")]
  [TestCase("byte_ZSTD.tif")]
  [TestCase("rgbsmall_WEBP.tif")]
  [TestCase("byte_JXL.tif")]
  [TestCase("rgb_JPEG2000.tif")]
  [TestCase("bilevel_JBIG.tif")]
  [Category("Unit")]
  public void TruncatedStripsAreRefusedOrDecodeShort(string name) {
    var data = File.ReadAllBytes(_Path(name));
    // Cut through the first strip: whatever happens must be a refusal, never an unrelated exception.
    for (var cut = 16; cut < data.Length; cut += Math.Max(1, data.Length / 23)) {
      var copy = (byte[])data.Clone();
      for (var i = cut; i < Math.Min(copy.Length, cut + 24); ++i)
        copy[i] ^= 0x5A;
      try {
        TiffReader.FromBytes(copy);
      } catch (Exception e) when (e is InvalidDataException or NotSupportedException or ArgumentException) {
      }
    }
  }

  [TestCase(TiffCompression.Lzma, "LZMA")]
  [TestCase(TiffCompression.Zstd, "ZSTD")]
  [TestCase(TiffCompression.WebP, "WEBP")]
  [TestCase(TiffCompression.SgiLog, "SGILOG")]
  [TestCase(TiffCompression.PixarLog, "PIXARLOG")]
  [Category("Integration")]
  public void LibtiffReadsWhatThisWrites(TiffCompression compression, string _) {
    var file = _Synthetic(31, 17, 3, 8, i => (i * 29) % 256);
    var source = Path.Combine(Path.GetTempPath(), $"tiffcodec-{Guid.NewGuid():N}.tif");
    var target = Path.ChangeExtension(source, ".plain.tif");
    try {
      File.WriteAllBytes(source, TiffWriter.ToBytes(file, compression, stripRowCount: 8));
      using (var process = ExternalTool.StartOrIgnore("tiffcp", $"-c none \"{source}\" \"{target}\"")) {
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.EqualTo(0), process.StandardError.ReadToEnd());
      }

      var ours = TiffReader.FromFile(new FileInfo(source));
      var theirs = TiffReader.FromFile(new FileInfo(target));
      Assert.That(theirs.PixelData, Is.EqualTo(ours.PixelData));
    } finally {
      File.Delete(source);
      File.Delete(target);
    }
  }
}
