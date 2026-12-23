using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Qoir.Tests;

/// <summary>QOIR, held to what nigeltao/qoir's own converter makes of the same files.</summary>
/// <remarks>
/// Set <c>QOIRCONV</c> to a built <c>qoirconv</c> (see SPEC.md) and the writer tests ask it to read
/// what this package writes; set <c>QOIR_CORPUS</c> to the repository's <c>test/data</c> folder and
/// the thirteen sample files there are compared with the hashes captured from <c>qoirconv</c>.
/// </remarks>
[TestFixture]
public sealed class QoirTests {

  // The specification's worked example: crude-flag.qoir, 3x2 BGRX in one ops tile.
  private static readonly byte[] _CrudeFlag = [
    0x51, 0x4f, 0x49, 0x52, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x03, 0x00, 0x00, 0x01,
    0x02, 0x00, 0x00, 0x00, 0x51, 0x50, 0x49, 0x58, 0x0a, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x06, 0x00, 0x00, 0x01, 0xa5, 0x59, 0xbd, 0x00, 0x04, 0x08, 0x51, 0x45, 0x4e, 0x44, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
  ];

  // test/data/1x1-white.qoir from nigeltao/qoir (Apache-2.0).
  private const string _ONE_WHITE = "UU9JUggAAAAAAAAAAQAAAgEAAABRUElYBQAAAAAAAAABAAABVVFFTkQAAAAAAAAAAA==";

  private static string _Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

  [Test]
  [Category("Conformance")]
  public void SpecificationExample_IsTheFrenchFlag() {
    var file = QoirReader.FromSpan(_CrudeFlag);
    var rgba = QoirFile.ToRawImage(file).PixelData;
    byte[] blue = [0, 0, 0xFF, 0xFF], white = [0xFF, 0xFF, 0xFF, 0xFF], red = [0xFF, 0, 0, 0xFF];
    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height, file.PixelFormat, file.Lossiness), Is.EqualTo((3, 2, QoirPixelFormat.Bgrx, 0)));
      Assert.That(rgba, Is.EqualTo(blue.Concat(white).Concat(red).Concat(blue).Concat(white).Concat(red).ToArray()));
    });
  }

  [Test]
  [Category("Conformance")]
  public void OneWhitePixel_FromTheReferenceCorpus() {
    var file = QoirReader.FromSpan(Convert.FromBase64String(_ONE_WHITE));
    Assert.That(QoirFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }));
  }

  [TestCase(nameof(QoirReferenceData.Gradient), QoirReferenceData.Gradient, QoirReferenceData.GradientRgba)]
  [TestCase(nameof(QoirReferenceData.Opaque), QoirReferenceData.Opaque, QoirReferenceData.OpaqueRgba)]
  [TestCase(nameof(QoirReferenceData.Noise), QoirReferenceData.Noise, QoirReferenceData.NoiseRgba)]
  [TestCase(nameof(QoirReferenceData.SmallLossy3), QoirReferenceData.SmallLossy3, QoirReferenceData.SmallLossy3Rgba)]
  [TestCase(nameof(QoirReferenceData.SmallLossy6Dither), QoirReferenceData.SmallLossy6Dither, QoirReferenceData.SmallLossy6DitherRgba)]
  [TestCase(nameof(QoirReferenceData.SmallLossy1), QoirReferenceData.SmallLossy1, QoirReferenceData.SmallLossy1Rgba)]
  [Category("Conformance")]
  public void QoirconvFile_DecodesAsQoirconvDoes(string name, string file, string rgbaSha256) {
    var data = Convert.FromBase64String(file);
    var qoir = QoirReader.FromSpan(data);
    Assert.That(_Sha256(QoirFile.ToRawImage(qoir).PixelData), Is.EqualTo(rgbaSha256), name);
    var info = QoirReader.ReadImageInfo(data)!.Value;
    Assert.That((info.Width, info.Height), Is.EqualTo((qoir.Width, qoir.Height)));
  }

  [TestCase(QoirReferenceData.Gradient)]
  [TestCase(QoirReferenceData.Opaque)]
  [TestCase(QoirReferenceData.Noise)]
  [TestCase(QoirReferenceData.SmallLossy3)]
  [TestCase(QoirReferenceData.SmallLossy6Dither)]
  [TestCase(QoirReferenceData.SmallLossy1)]
  [Category("Unit")]
  public void EveryFile_RewritesToTheSamePixels(string file) {
    var qoir = QoirReader.FromSpan(Convert.FromBase64String(file));
    var back = QoirReader.FromSpan(QoirWriter.ToBytes(qoir));
    Assert.Multiple(() => {
      Assert.That((back.Width, back.Height, back.PixelFormat, back.Lossiness), Is.EqualTo((qoir.Width, qoir.Height, qoir.PixelFormat, qoir.Lossiness)));
      Assert.That(back.PixelData, Is.EqualTo(qoir.PixelData));
    });
  }

  private static RawImage _Picture(int width, int height, bool alpha, int seed) {
    var rgba = new byte[width * height * 4];
    var random = new Random(seed);
    for (var i = 0; i < rgba.Length; i += 4) {
      var pixel = i / 4;
      // Runs, small deltas and noise, so that every op is exercised.
      var x = pixel % width;
      var kind = (x / 7) % 4;
      rgba[i] = (byte)(kind switch { 0 => 10, 1 => x, 2 => x * 5, _ => random.Next(256) });
      rgba[i + 1] = (byte)(kind switch { 0 => 20, 1 => x + 1, 2 => pixel / width * 3, _ => random.Next(256) });
      rgba[i + 2] = (byte)(kind switch { 0 => 30, 1 => x - 1, 2 => x * 9, _ => random.Next(256) });
      rgba[i + 3] = alpha ? (byte)(kind switch { 0 => 255, 1 => 254, 2 => x * 13, _ => random.Next(256) }) : (byte)255;
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  [TestCase(1, 1, false)]
  [TestCase(70, 67, true)]
  [TestCase(130, 65, false)]
  [TestCase(64, 64, true)]
  [Category("Unit")]
  public void RawImage_RoundTripsLosslessly(int width, int height, bool alpha) {
    var picture = _Picture(width, height, alpha, width * height);
    var file = QoirFile.FromRawImage(picture);
    Assert.That(file.PixelFormat, Is.EqualTo(alpha ? QoirPixelFormat.BgraNonPremultiplied : QoirPixelFormat.Bgrx));
    var back = QoirFile.ToRawImage(QoirReader.FromSpan(QoirWriter.ToBytes(file)));
    Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void Premultiplied_IsUnpremultipliedAsQoirDoes() {
    // B, G, R, A premultiplied: 0x40 of 0x80 alpha is 0x7F after qoir.h's rounding; alpha 0 clears.
    var file = new QoirFile { Width = 3, Height = 1, PixelFormat = QoirPixelFormat.BgraPremultiplied, PixelData = [0x40, 0x20, 0x80, 0x80, 9, 9, 9, 0, 1, 2, 3, 0xFF] };
    var rgba = QoirFile.ToRawImage(QoirReader.FromSpan(QoirWriter.ToBytes(file))).PixelData;
    Assert.That(rgba, Is.EqualTo(new byte[] { 0xFF, 0x3F, 0x7F, 0x80, 0, 0, 0, 0, 3, 2, 1, 0xFF }));
  }

  [Test]
  [Category("Unit")]
  public void Metadata_SurvivesTheRoundTrip() {
    var file = QoirFile.FromRawImage(_Picture(5, 4, true, 1)) with { Cicp = [1, 13, 0, 1], IccProfile = [1, 2, 3, 4, 5], Xmp = "<x:xmpmeta/>"u8.ToArray() };
    var data = QoirWriter.ToBytes(file);
    var back = QoirReader.FromSpan(data);
    Assert.Multiple(() => {
      Assert.That(back.Cicp, Is.EqualTo(file.Cicp));
      Assert.That(back.IccProfile, Is.EqualTo(file.IccProfile));
      Assert.That(back.Xmp, Is.EqualTo(file.Xmp));
      Assert.That(QoirFile.ToRawImage(back).Metadata!.IccProfile, Is.EqualTo(file.IccProfile));
    });
  }

  [Test]
  [Category("Unit")]
  public void EmptyImage_IsValid() {
    var data = QoirWriter.ToBytes(new QoirFile { Width = 0, Height = 999, PixelFormat = QoirPixelFormat.Bgrx, PixelData = [] });
    var back = QoirReader.FromSpan(data);
    Assert.That((back.Width, back.Height, back.PixelData.Length), Is.EqualTo((0, 999, 0)));
  }

  [Test]
  [Category("Unit")]
  public void Registry_DetectsAndWrites() {
    var data = Convert.FromBase64String(QoirReferenceData.Gradient);
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Qoir));
    Assert.That(FormatRegistry.DetectFromExtension(".qoir"), Is.EqualTo(ImageFormat.Qoir));
    Assert.That(FormatRegistry.SupportedWriteFormats.Select(e => e.Format), Does.Contain(ImageFormat.Qoir));
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Bmp)]
  [TestCase(ImageFormat.Qoi)]
  [Category("Unit")]
  public void ForeignPicture_IsRefused(ImageFormat format) {
    var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[8 * 8 * 3] };
    var data = FormatRegistry.Write(picture, format)!;
    Assert.That(QoirReader.MatchesHeader(data), Is.False);
    Assert.Throws<InvalidDataException>(() => QoirReader.FromSpan(data));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedOrCorrupt_IsRefused() {
    var full = Convert.FromBase64String(QoirReferenceData.Gradient);
    for (var length = 0; length < full.Length; length += 7)
      Assert.Throws<InvalidDataException>(() => QoirReader.FromSpan(full.AsSpan(0, length)), $"length {length}");

    var format = _CrudeFlag.ToArray();
    format[15] = 4;
    var tileFormat = _CrudeFlag.ToArray();
    tileFormat[35] = 4;
    var tooLong = _CrudeFlag.ToArray();
    tooLong[32] = 7;
    var noQend = _CrudeFlag.AsSpan(0, _CrudeFlag.Length - 12).ToArray();
    var secondQpix = _CrudeFlag[..42].Concat(_CrudeFlag[20..42]).Concat(_CrudeFlag[42..]).ToArray();
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => QoirReader.FromSpan(format));
      Assert.Throws<InvalidDataException>(() => QoirReader.FromSpan(tileFormat));
      Assert.Throws<InvalidDataException>(() => QoirReader.FromSpan(tooLong));
      Assert.Throws<InvalidDataException>(() => QoirReader.FromSpan(noQend));
      Assert.Throws<InvalidDataException>(() => QoirReader.FromSpan(secondQpix));
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var data = _CrudeFlag.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 0x01FFFFFF);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 0x00FFFFFF);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => QoirReader.FromSpan(data));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Conformance")]
  public void WrittenFiles_ReadBackByQoirconv() {
    var tool = Environment.GetEnvironmentVariable("QOIRCONV");
    if (string.IsNullOrWhiteSpace(tool) || !File.Exists(tool))
      Assert.Inconclusive("Set QOIRCONV to a built qoirconv (see SPEC.md).");

    // No opaque pixel here: qoirconv's premultiplied-BGRA to RGBA path copies alpha-255 pixels
    // without swapping blue and red (qoir.h, qoir_private_swizzle__bgrn__rgbp), see SPEC.md.
    var premultiplied = new QoirFile { Width = 3, Height = 1, PixelFormat = QoirPixelFormat.BgraPremultiplied, PixelData = [0x40, 0x20, 0x80, 0x80, 9, 9, 9, 0, 1, 2, 3, 0xFE] };
    var files = new[] {
      QoirFile.FromRawImage(_Picture(70, 67, true, 3)),
      QoirFile.FromRawImage(_Picture(130, 65, false, 4)),
      QoirFile.FromRawImage(_Picture(9, 5, true, 5)) with { Lossiness = 2, IccProfile = [1, 2, 3] },
      premultiplied,
    };

    var directory = Directory.CreateTempSubdirectory("qoiroracle");
    try {
      foreach (var file in files) {
        var input = Path.Combine(directory.FullName, "in.qoir");
        var output = Path.Combine(directory.FullName, "out.png");
        var written = QoirWriter.ToBytes(file);
        File.WriteAllBytes(input, written);
        using var process = Process.Start(new ProcessStartInfo(tool, [input, output]) { RedirectStandardError = true })!;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.Zero, $"qoirconv refused what this writer produced: {error}");
        var theirs = FormatRegistry.Read(new FileInfo(output))!.ToRgba32();
        Assert.That(theirs, Is.EqualTo(QoirFile.ToRawImage(QoirReader.FromSpan(written)).PixelData), $"{file.Width}x{file.Height} {file.PixelFormat}");
      }
    } finally {
      directory.Delete(true);
    }
  }

  private static readonly (string File, string Sha256)[] _Corpus = [
    ("1x1-white.qoir", "AD95131BC0B799C0B1AF477FB14FCF26A6A9F76079E48BF090ACB7E8367BFD0E"),
    ("at-mouquins.lossy-flat-2.qoir", "70C4723EFF872FD89CBD19F81B3C2DA798578EB2D314CBE4DD8AE4C47EE75858"),
    ("at-mouquins.lossy-flat-4.qoir", "43FF83B93E4E8063D1CCB38D074917D423A5884EA31E19FFC71D1BCCAAADA5CC"),
    ("at-mouquins.lossy-flat-6.qoir", "B0D0D19E507E97FA99841D178AD0EF3FC77A1F41789DDAADA663E91156B8BCA4"),
    ("at-mouquins.lossy-gamma-aware-dither-6.qoir", "C5DA30E2DC6B4DB9A8ACC56CDDF73644C61909FAC1BD3A3C6E8946B6CE1B0DA2"),
    ("at-mouquins.lossy-naive-dither-2.qoir", "F52A752FFDCC275BD5C151B0D3312FA784453901F32FEAA194A69844D487B630"),
    ("at-mouquins.lossy-naive-dither-4.qoir", "AD5EAB1B79ABA049F63E45DA89EC383377A46953242306CB040CE19EF0D7B02D"),
    ("at-mouquins.lossy-naive-dither-6.qoir", "C78B8D7C91462BFD70F21410FBF14C6075266D40EF4C3DB8D838D38010281C62"),
    ("at-mouquins.qoir", "15B9203B41103A11A629CD95F4EDBDC9F21BFFAE75890C381381F4A399E97724"),
    ("bricks-color.qoir", "CA511B8C872DD0E6CB843F913B4F8DF9291F7B388EAAAB9B1737F95933AB1245"),
    ("harvesters.qoir", "8C5EAD3E53C2FBA9CF1004D2CD8847CC0F1755F1825C12D0D5ACA1703030A31D"),
    ("hibiscus.primitive.qoir", "61796BB246C81FE605AC23D123876E211CA4BEF32DA29D6AC6D5EF38DB328EEA"),
    ("hibiscus.regular.qoir", "901F3F06B41909B29AB1F7DCC7F2B1683EAF070C9232078868479969CA73E903"),
  ];

  /// <summary>The 13 files of nigeltao/qoir's test/data (commit ce7b583), against qoirconv's decode of each.</summary>
  [Test]
  [Category("Conformance")]
  public void ReferenceCorpus_MatchesQoirconv() {
    var folder = Environment.GetEnvironmentVariable("QOIR_CORPUS");
    if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
      Assert.Inconclusive("Set QOIR_CORPUS to nigeltao/qoir's test/data folder.");

    foreach (var (name, sha256) in _Corpus) {
      var path = Path.Combine(folder, name);
      Assert.That(File.Exists(path), path);
      var file = QoirReader.FromSpan(File.ReadAllBytes(path));
      Assert.That(_Sha256(QoirFile.ToRawImage(file).PixelData), Is.EqualTo(sha256), name);
    }
  }
}
