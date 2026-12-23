using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.CameraRaw.Tests;
using Hawkynt.FileFormats.Images;

namespace FileFormat.QuickTake.Tests;

[TestFixture]
public sealed class QuickTakeTests {

  private static byte[] _Header(bool radc, int width, int height, byte[] payload) {
    var offset = radc ? 738 : 736;
    var file = new byte[offset + payload.Length];
    (radc ? "qktn"u8 : "qktk"u8).CopyTo(file);
    BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(544), (ushort)height);
    BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(546), (ushort)width);
    if (radc)
      file[553] = 30;
    payload.CopyTo(file, offset);
    return file;
  }

  private static byte[] _Predictive(int width, int height) {
    var payload = new byte[width * height * 3 / 8];
    Array.Fill(payload, (byte)0xff);
    return _Header(false, width, height, payload);
  }

  // Every block uses scale 16 and the absolute token, with quantised value 132.
  // The uncorrected sample is 2112; chroma is corrected to 2240.
  private static byte[] _Radc(int width, int height) {
    var bits = new System.Collections.Generic.List<byte>();
    void Write(int value, int count) {
      for (var i = count - 1; i >= 0; --i)
        bits.Add((byte)((value >> i) & 1));
    }

    for (var row = 0; row < height; row += 4) {
      for (var plane = 0; plane < 3; ++plane)
        Write(16, 6);
      for (var pass = 0; pass < 4; ++pass)
        for (var pair = 0; pair < width / 4; ++pair) {
          Write(pair == 0 ? 255 : 6, pair == 0 ? 8 : 3);
          for (var sample = 0; sample < 4; ++sample)
            Write(16, 5);
        }
    }

    var payload = new byte[(bits.Count + 7) / 8];
    for (var i = 0; i < bits.Count; ++i)
      payload[i / 8] |= (byte)(bits[i] << (7 - i % 8));
    return _Header(true, width, height, payload);
  }

  [TestCase(320, 240)]
  [TestCase(640, 480)]
  [Category("Unit")]
  public void Predictive_ReadsBothModes(int width, int height) {
    var bytes = _Predictive(width, height);
    var file = QuickTakeReader.FromSpan(bytes);
    Assert.Multiple(() => {
      Assert.That(file.Sensor.Samples[0], Is.EqualTo(598));
      Assert.That(file.Sensor.Samples, Has.Length.EqualTo(width * height));
      Assert.That(file.Sensor.WhiteLevel, Is.EqualTo(1023));
      Assert.That(file.Sensor.CfaPattern, Is.EqualTo(new byte[] { 1, 0, 2, 1 }));
      Assert.That(QuickTakeFile.ReadImageInfo(bytes), Is.EqualTo(new ImageInfo(width, height, 24, "RGB", file.Sensor.Codec)));
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.QuickTake));
      Assert.That(QuickTakeFile.ToRawImage(file).PixelData, Has.Length.EqualTo(width * height * 3));
    });
  }

  [TestCase(320, 240)]
  [TestCase(640, 480)]
  [Category("Unit")]
  public void Radc_AbsoluteSamplesAndLinearisation(int width, int height) {
    var file = QuickTakeReader.FromSpan(_Radc(width, height));
    var samples = file.Sensor.Samples;
    Assert.That(file.Sensor.WhiteLevel, Is.EqualTo(16383));
    Assert.That(samples, Has.Length.EqualTo(width * height));
    Assert.That(Enumerable.Range(0, samples.Length).All(i => samples[i] == (((i % width + i / width) & 1) == 0 ? 3162 : 3441)), Is.True);
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void CorruptOrTruncatedFiles_AreRefused(bool radc) {
    var bytes = radc ? _Radc(320, 240) : _Predictive(320, 240);
    Assert.Throws<InvalidDataException>(() => QuickTakeReader.FromSpan(bytes.AsSpan(0, 730)));
    Assert.Throws<InvalidDataException>(() => QuickTakeReader.FromSpan(bytes.AsSpan(0, 740)));
    bytes[546] = 255;
    Assert.That(QuickTakeFile.ReadImageInfo(bytes), Is.Null);
    Assert.Throws<InvalidDataException>(() => QuickTakeReader.FromSpan(bytes));
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedVersionAndOtherFormats_AreNotClaimed() {
    var bytes = _Radc(320, 240);
    bytes[5] = 1;
    Assert.That(QuickTakeFile.MatchesSignature(bytes), Is.False);
    Assert.Throws<InvalidDataException>(() => QuickTakeReader.FromSpan(bytes));
    foreach (var signature in new byte[][] { [0xff, 0xd8, 0xff], [0x89, 0x50, 0x4e, 0x47], [0x42, 0x4d] }) {
      Assert.That(QuickTakeFile.MatchesSignature(signature), Is.False);
      Assert.Throws<InvalidDataException>(() => QuickTakeReader.FromSpan(signature));
    }
    Assert.That(FormatRegistry.GetEntry(ImageFormat.QuickTake)!.SupportsWrite, Is.False);
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Conformance")]
  public void ConstructedFile_MatchesLibRaw(bool radc) {
    var bytes = radc ? _Radc(320, 240) : _Predictive(320, 240);
    var theirs = LibRawOracle.Unprocessed(bytes, ".qtk");
    if (theirs == null)
      Assert.Inconclusive("LibRaw did not decode the constructed QTK file.");
    Assert.That(LibRawOracle.FirstDifference(QuickTakeReader.FromSpan(bytes).Sensor, theirs!.Value), Is.Null);
  }

  [Test]
  [Category("Conformance")]
  public void RealCorpus_MatchesLibRaw() {
    var paths = LibRawOracle.CorpusFiles(".qtk").ToArray();
    if (paths.Length == 0)
      Assert.Ignore("Set CAMERA_RAW_CORPUS to the external QTK sample folder.");
    var compared = 0;
    foreach (var path in paths) {
      var bytes = File.ReadAllBytes(path);
      if (QuickTakeFile.MatchesSignature(bytes) != true)
        continue;
      var theirs = LibRawOracle.UnprocessedFile(path);
      Assert.That(theirs, Is.Not.Null, path);
      Assert.That(LibRawOracle.FirstDifference(QuickTakeReader.FromSpan(bytes).Sensor, theirs!.Value), Is.Null, path);
      ++compared;
    }
    Assert.That(compared, Is.GreaterThan(0));
  }
}
