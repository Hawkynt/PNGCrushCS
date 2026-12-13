using System;
using System.IO;
using FileFormat.Core;
using NUnit.Framework;

namespace FileFormat.Codecs.Redcode.Tests;

[TestFixture]
public sealed class RedcodeBayerReconstructionTests {

  [Test]
  [Category("Unit")]
  public void OneCellPreservesTheTwoGreensAndInvertsTheBiasedResiduals() {
    var mosaic = RedcodeBayerReconstruction.Reconstruct(2, 2, [32818], [1000], [32868], [32918]);
    Assert.That(mosaic, Is.EqualTo(new ushort[] { 1200, 1000, 1200, 1400 }));
  }

  [Test]
  [Category("Unit")]
  public void SpatialPredictorsUseAdjacentSitesAndMirrorAtAllEdges() {
    ushort[] residual = [32768, 32768, 32768, 32768];
    ushort[] green1 = [100, 200, 300, 400];

    var mosaic = RedcodeBayerReconstruction.Reconstruct(4, 4, residual, green1, residual, residual);

    Assert.That(mosaic, Is.EqualTo(new ushort[] {
      150, 100, 200, 200,
      200, 212, 250, 275,
      275, 300, 325, 400,
      300, 312, 350, 375,
    }));
    Assert.That(green1, Is.EqualTo(new ushort[] { 100, 200, 300, 400 }));
    Assert.That(residual, Is.All.EqualTo(32768));
  }

  [Test]
  [Category("Unit")]
  public void ExtremeResidualsSaturateBeforeTheyAreUsedAsPredictors() {
    var mosaic = RedcodeBayerReconstruction.Reconstruct(2, 2, [ushort.MaxValue], [100], [0], [0]);
    Assert.That(mosaic, Is.EqualTo(new ushort[] { ushort.MaxValue, 100, 0, 0 }));

    mosaic = RedcodeBayerReconstruction.Reconstruct(2, 2, [32768], [100], [ushort.MaxValue], [32768]);
    Assert.That(mosaic, Is.EqualTo(new ushort[] { 32817, 100, ushort.MaxValue, 32817 }));
  }

  [TestCase(0, 2)]
  [TestCase(2, -2)]
  [TestCase(3, 2)]
  [TestCase(2, 3)]
  [TestCase(65536, 65536)]
  [Category("Unit")]
  public void InvalidGeometryIsRefused(int width, int height) {
    Assert.Throws<InvalidDataException>(() => RedcodeBayerReconstruction.Reconstruct(width, height, [], [], [], []));
  }

  [Test]
  [Category("Unit")]
  public void IncompleteOrOversizedPlanesAreRefused() {
    Assert.Throws<InvalidDataException>(() => RedcodeBayerReconstruction.Reconstruct(2, 2, [], [0], [0], [0]));
    Assert.Throws<InvalidDataException>(() => RedcodeBayerReconstruction.Reconstruct(2, 2, [0], [0, 0], [0], [0]));
    Assert.Throws<InvalidDataException>(() => RedcodeBayerReconstruction.Reconstruct(2, 2, [0], [0], [], [0]));
    Assert.Throws<InvalidDataException>(() => RedcodeBayerReconstruction.Reconstruct(2, 2, [0], [0], [0], []));
  }

  [Test]
  [Category("Unit")]
  public void LargeConstantFrameRetainsEverySite() {
    const int WIDTH = 1920;
    const int HEIGHT = 1080;
    var residual = new ushort[WIDTH * HEIGHT / 4];
    var green1 = new ushort[residual.Length];
    Array.Fill(residual, (ushort)32768);
    Array.Fill(green1, (ushort)2048);

    var mosaic = RedcodeBayerReconstruction.Reconstruct(WIDTH, HEIGHT, residual, green1, residual, residual);

    Assert.That(mosaic, Has.Length.EqualTo(WIDTH * HEIGHT));
    foreach (var sample in mosaic)
      if (sample != 2048)
        Assert.Fail("A constant green predictor must reconstruct a constant mosaic.");
  }

  [TestCase(12, 4095)]
  [TestCase(16, 65535)]
  [Category("Unit")]
  public void ExplicitInverseCurveProducesRightJustifiedLittleEndianCfa(int precision, int maximum) {
    var inverseCurve = new ushort[65536];
    inverseCurve[100] = 0x123;
    inverseCurve[200] = (ushort)maximum;
    inverseCurve[300] = 0x456;
    inverseCurve[400] = 0;

    var frame = RedcodeBayerReconstruction.ToLinearCfa(2, 2, [100, 200, 300, 400], inverseCurve, precision);

    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(2));
      Assert.That(frame.Height, Is.EqualTo(2));
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Cfa16));
      Assert.That(frame.CfaInfo, Is.EqualTo(new RawCfaInfo(RawCfaPattern.Rggb, precision)));
      Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 0x23, 0x01, 0xFF, (byte)(maximum >> 8), 0x56, 0x04, 0, 0 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void LinearConversionRequiresACompleteCurveAndValidPrecision() {
    var curve = new ushort[65536];
    Assert.Throws<InvalidDataException>(() => RedcodeBayerReconstruction.ToLinearCfa(2, 2, [0, 0, 0, 0], [], 12));
    Assert.Throws<InvalidDataException>(() => RedcodeBayerReconstruction.ToLinearCfa(2, 2, [0, 0, 0], curve, 12));
    Assert.Throws<NotSupportedException>(() => RedcodeBayerReconstruction.ToLinearCfa(2, 2, [0, 0, 0, 0], curve, 10));
    Assert.Throws<InvalidDataException>(() => RedcodeBayerReconstruction.ToLinearCfa(65536, 65536, [], curve, 16));
    curve[65535] = 4096;
    Assert.Throws<InvalidDataException>(() => RedcodeBayerReconstruction.ToLinearCfa(2, 2, [0, 0, 0, 0], curve, 12));
  }
}
