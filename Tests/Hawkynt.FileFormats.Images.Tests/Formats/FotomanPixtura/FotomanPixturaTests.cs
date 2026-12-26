using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.CameraRaw.Tests;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.FotomanPixtura.Tests;

[TestFixture]
public sealed class FotomanPixturaTests {

  /// <summary>
  /// A Pixtura file whose RADC stream codes every block with scale 16 and the absolute token
  /// (quantised value 16 in five bits), so green develops to 3162 and red/blue to 3441 after
  /// RADC's chroma correction and curve — the same stream the QuickTake tests build, at 768x512.
  /// </summary>
  private static byte[] _File(bool flipFirstBlock = false) {
    var bits = new List<byte>();
    void Write(int value, int count) {
      for (var i = count - 1; i >= 0; --i)
        bits.Add((byte)((value >> i) & 1));
    }

    const int width = FotomanPixturaFile.SensorWidth;
    for (var row = 0; row < FotomanPixturaFile.SensorHeight; row += 4) {
      for (var plane = 0; plane < 3; ++plane)
        Write(16, 6);
      for (var pass = 0; pass < 4; ++pass)
        for (var pair = 0; pair < width / 4; ++pair) {
          Write(pair == 0 ? 255 : 6, pair == 0 ? 8 : 3);
          for (var sample = 0; sample < 4; ++sample)
            Write(flipFirstBlock && row == 0 && pass == 0 && pair == 0 ? 24 : 16, 5);
        }
    }

    var file = new byte[FotomanPixturaFile.DataOffset + (bits.Count + 7) / 8];
    "PXN\0"u8.CopyTo(file);
    for (var i = 0; i < bits.Count; ++i)
      file[FotomanPixturaFile.DataOffset + i / 8] |= (byte)(bits[i] << (7 - i % 8));
    return file;
  }

  [Test]
  [Category("Unit")]
  public void AbsoluteBlocks_DecodeThroughRadc() {
    var data = _File();
    var file = FotomanPixturaFile.FromSpan(data);
    var samples = file.Sensor.Samples;
    Assert.Multiple(() => {
      Assert.That((file.Sensor.Width, file.Sensor.Height, file.Sensor.WhiteLevel), Is.EqualTo((768, 512, 16383)));
      Assert.That(file.Sensor.CfaPattern, Is.EqualTo(new byte[] { 1, 0, 2, 1 }));
      Assert.That(Enumerable.Range(0, samples.Length).All(i => samples[i] == (((i % 768 + i / 768) & 1) == 0 ? 3162 : 3441)), Is.True);
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.FotomanPixtura));
      Assert.That(FotomanPixturaFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(768, 512, 24, "RGB (Bayer)", "Kodak RADC")));
      Assert.That(FotomanPixturaFile.ToRawImage(file).PixelData, Has.Length.EqualTo(768 * 512 * 3));
      Assert.That(FormatRegistry.GetEntry(ImageFormat.FotomanPixtura)!.SupportsWrite, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void ForeignOrTruncatedData_IsRefused() {
    Assert.Throws<InvalidDataException>(() => FotomanPixturaFile.FromSpan("PXN1"u8.ToArray().Concat(new byte[4000]).ToArray()));
    Assert.Throws<InvalidDataException>(() => FotomanPixturaFile.FromSpan(_File().AsSpan(0, FotomanPixturaFile.DataOffset)));
    Assert.Throws<InvalidDataException>(() => FotomanPixturaFile.FromSpan(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }));
    Assert.That(FotomanPixturaFile.ReadImageInfo("PXM\0"u8), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void ZeroScale_IsRefused() {
    var data = _File();
    data[FotomanPixturaFile.DataOffset] = 0; // the first six-bit multiplier
    Assert.Throws<InvalidDataException>(() => FotomanPixturaFile.FromSpan(data));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Conformance")]
  public void ConstructedFile_MatchesLibRaw(bool flipFirstBlock) {
    var data = _File(flipFirstBlock);
    var theirs = LibRawOracle.Unprocessed(data, ".pxn");
    if (theirs == null)
      Assert.Inconclusive("LibRaw did not decode the constructed Pixtura file.");
    Assert.That(LibRawOracle.FirstDifference(FotomanPixturaFile.FromSpan(data).Sensor, theirs!.Value), Is.Null);
  }
}
