using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class ArrirawColorProcessingTests {
  private static readonly double[] _Identity = [1, 0, 0, 0, 1, 0, 0, 0, 1];

  [TestCase(RawCfaPattern.Grbg, "GRBG")]
  [TestCase(RawCfaPattern.Gbrg, "GBRG")]
  [TestCase(RawCfaPattern.Rggb, "RGGB")]
  [TestCase(RawCfaPattern.Bggr, "BGGR")]
  [Category("Unit")]
  public void ConstantColourDemosaicsAtEverySite(RawCfaPattern phase, string ids) {
    var frame = _Frame(12, phase, ids);
    var rgb = ArrirawColorProcessing.DemosaicLinear(frame, 256, 2, 1.5);
    for (var i = 0; i < rgb.Length; i += 3) {
      Assert.That(rgb[i], Is.EqualTo(200));
      Assert.That(rgb[i + 1], Is.EqualTo(200));
      Assert.That(rgb[i + 2], Is.EqualTo(450));
    }
  }

  [TestCase(160, 0.092778)]
  [TestCase(200, 0.092782)]
  [TestCase(250, 0.092786)]
  [TestCase(320, 0.092791)]
  [TestCase(400, 0.092795)]
  [TestCase(500, 0.092800)]
  [TestCase(640, 0.092805)]
  [TestCase(800, 0.092809)]
  [TestCase(1000, 0.092814)]
  [TestCase(1280, 0.092819)]
  [TestCase(1600, 0.092824)]
  [Category("Unit")]
  public void LogC3BlackMatchesRdd31(int ei, double expected) {
    Assert.That(ArrirawColorProcessing.EncodeLogC3(0, ei), Is.EqualTo(expected).Within(1e-10));
    Assert.That(ArrirawColorProcessing.EncodeLogC3(0.18, ei), Is.EqualTo(0.391).Within(0.00002));
  }

  [TestCase(0, 0.09286412512218964)]
  [TestCase(0.18, 0.2783958365482653)]
  [TestCase(-0.02, -0.017104327684224208)]
  [Category("Unit")]
  public void LogC4KnownValuesAndInverse(double scene, double encoded) {
    Assert.That(ArrirawColorProcessing.EncodeLogC4(scene), Is.EqualTo(encoded).Within(1e-10));
    Assert.That(ArrirawColorProcessing.DecodeLogC4(encoded), Is.EqualTo(scene).Within(1e-10));
  }

  [Test]
  [Category("Unit")]
  public void CalibratedLogC3RenderUsesExposureIndexAndMatrix() {
    var frame = _Frame(12, RawCfaPattern.Grbg, "GRBG");
    var rgb = ArrirawColorProcessing.RenderLogC3(frame, 2, 1.5, _Identity, 800);
    var scale = 0.18 * 800 / (65535 * 4);
    Assert.That(rgb[0], Is.EqualTo(ArrirawColorProcessing.EncodeLogC3(200 * scale, 800)).Within(1e-6));
    Assert.That(rgb[2], Is.EqualTo(ArrirawColorProcessing.EncodeLogC3(450 * scale, 800)).Within(1e-6));
  }

  [Test]
  [Category("Unit")]
  public void CalibratedLogC4RenderDoesNotClip() {
    var frame = _Frame(13, RawCfaPattern.Grbg, "GRBG");
    // LogC4 reaches code 1 at relative exposure 469.8. The calibrated blue
    // exposure is 900, so this fixture actually exercises the super-white range.
    double[] calibration = [-0.001, 0, 0, 0, 0.001, 0, 0, 0, 2];
    var rgb = ArrirawColorProcessing.RenderLogC4(frame, 256, 2, 1.5, calibration);
    for (var i = 0; i < rgb.Length; i += 3) {
      Assert.That(rgb[i], Is.EqualTo(-1.60165030554394).Within(1e-10));
      Assert.That(rgb[i + 1], Is.EqualTo(0.2869514389966075).Within(1e-10));
      Assert.That(rgb[i + 2], Is.EqualTo(1.0607674899412542).Within(1e-10));
    }
  }

  [Test]
  [Category("Unit")]
  public void MissingCalibrationAndUnsupportedEiAreRefused() {
    var frame = _Frame(12, RawCfaPattern.Grbg, "GRBG");
    Assert.Throws<ArgumentException>(() => ArrirawColorProcessing.RenderLogC3(frame, 1, 1, Array.Empty<double>(), 800));
    Assert.Throws<NotSupportedException>(() => ArrirawColorProcessing.EncodeLogC3(0.18, 900));
    Assert.Throws<InvalidDataException>(() => ArrirawColorProcessing.RenderLogC4(frame, 256, 1, 1, _Identity));
  }

  private static RawImage _Frame(int precision, RawCfaPattern phase, string ids) {
    var data = new byte[8];
    for (var i = 0; i < 4; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), ids[i] switch {
        'R' => (ushort)356, 'G' => (ushort)456, _ => (ushort)556,
      });
    return new() { Width = 2, Height = 2, Format = PixelFormat.Cfa16, CfaInfo = new(phase, precision), PixelData = data };
  }
}
