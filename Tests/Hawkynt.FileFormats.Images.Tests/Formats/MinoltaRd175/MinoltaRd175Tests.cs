using System;
using System.IO;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using FileFormat.CameraRaw.Tests;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.MinoltaRd175.Tests;

[TestFixture]
public sealed class MinoltaRd175Tests {

  private static byte _Stored(int row, int index) => (byte)(row * 7 + index * 3);

  private static byte[] _Fixture() {
    var data = new byte[MinoltaRd175File.FileSize];
    data[0] = 0x00; // the real header starts 00 00 21 04
    for (var row = 0; row < 1481; ++row)
      for (var i = 0; i < 768; ++i)
        data[MinoltaRd175File.DataOffset + row * 768 + i] = _Stored(row, i);
    return data;
  }

  [Test]
  [Category("Unit")]
  public void Fixture_PlacesGreenAndRedBlueRowsAsLibRaw() {
    var data = _Fixture();
    var sensor = MinoltaRd175File.FromSpan(data).Sensor;
    int At(int x, int y) => sensor[x, y];
    Assert.Multiple(() => {
      Assert.That((sensor.Width, sensor.Height, sensor.WhiteLevel, sensor.BitsPerSample), Is.EqualTo((1534, 986, 510, 9)));
      Assert.That(sensor.CfaPattern, Is.EqualTo(new byte[] { 1, 0, 2, 1 }));
      // Stored row 0 (box 0, green) fills the odd columns of mosaic row 1.
      Assert.That(At(3, 1), Is.EqualTo(_Stored(0, 1) * 2));
      // Stored row 82 (box 1, red/blue): column 0 on row 1, column 2 interpolated on row 1, column 3 on row 0.
      Assert.That(At(0, 1), Is.EqualTo(_Stored(82, 0) * 2));
      Assert.That(At(2, 1), Is.EqualTo(_Stored(82, 0) + _Stored(82, 2)));
      Assert.That(At(3, 0), Is.EqualTo(_Stored(82, 1) * 2));
      Assert.That(At(1, 0), Is.EqualTo(_Stored(82, 1) * 2));
      // Stored row 984 (box 12, green) fills the even columns of mosaic row 0.
      Assert.That(At(0, 0), Is.EqualTo(_Stored(984, 0) * 2));
      // Stored row 1476 becomes mosaic row 984; 1480 overwrites row 985's green columns after 1478's red/blue.
      Assert.That(At(0, 984), Is.EqualTo(_Stored(1476, 0) * 2));
      Assert.That(At(1, 985), Is.EqualTo(_Stored(1480, 0) * 2));
      Assert.That(MinoltaRd175File.ReadImageInfo(data), Is.EqualTo(new ImageInfo(1534, 986, 24, "RGB (Bayer)", "Minolta RD-175 three-CCD")));
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.MinoltaRd175));
      Assert.That(FormatRegistry.GetEntry(ImageFormat.MinoltaRd175)!.SupportsWrite, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void Fixture_Develops() {
    var image = MinoltaRd175File.ToRawImage(MinoltaRd175File.FromSpan(_Fixture()));
    Assert.That((image.Width, image.Height, image.Format), Is.EqualTo((1534, 986, PixelFormat.Rgb24)));
  }

  [TestCase(MinoltaRd175File.FileSize - 1)]
  [TestCase(MinoltaRd175File.FileSize + 1)]
  [TestCase(1000)]
  [Category("Unit")]
  public void OtherLengths_AreRefused(int length) {
    Assert.Throws<InvalidDataException>(() => MinoltaRd175File.FromSpan(new byte[length]));
    Assert.That(MinoltaRd175File.ReadImageInfo(new byte[length]), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void JpegOfTheSameLength_IsNotClaimed() {
    var data = new byte[MinoltaRd175File.FileSize];
    data[0] = 0xFF; data[1] = 0xD8; data[2] = 0xFF;
    Assert.Throws<InvalidDataException>(() => MinoltaRd175File.FromSpan(data));
  }

  [Test]
  [Category("Conformance")]
  public void Fixture_MatchesLibRaw() {
    var data = _Fixture();
    var theirs = LibRawOracle.Unprocessed(data, ".mdc");
    if (theirs == null)
      Assert.Inconclusive("LibRaw did not decode the constructed RD-175 file.");
    Assert.That(LibRawOracle.FirstDifference(MinoltaRd175File.FromSpan(data).Sensor, theirs!.Value), Is.Null);
  }

  /// <summary>
  /// raw.pixls.us' <c>Minolta/RD 175/M001.MDC</c> in the folder MDC_SAMPLES names. The digest is of
  /// LibRaw 0.22.3 <c>unprocessed_raw -T</c>'s 1534x986 samples (little-endian), so the reader is held
  /// to LibRaw sample for sample.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void RealSample_MatchesLibRaw() {
    var folder = Environment.GetEnvironmentVariable("MDC_SAMPLES");
    var path = folder == null ? null : Path.Combine(folder, "M001.MDC");
    if (path == null || !File.Exists(path))
      Assert.Ignore("MDC_SAMPLES does not hold M001.MDC");

    var sensor = MinoltaRd175File.FromSpan(File.ReadAllBytes(path)).Sensor;
    var bytes = MemoryMarshal.AsBytes(sensor.Samples.AsSpan());
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(bytes)), Is.EqualTo("84c3c1b45c0ab4b52f40603fe60d674db38271b2438d6ae1b87ea081581047a4"));
  }
}
