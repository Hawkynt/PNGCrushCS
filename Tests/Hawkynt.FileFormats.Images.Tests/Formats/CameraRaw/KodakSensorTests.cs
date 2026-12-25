using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.CameraRaw.Tests;

[TestFixture]
public sealed class KodakSensorTests {

  [Test]
  [Category("Unit")]
  [TestCase(true)]
  [TestCase(false)]
  public void Cfa65000_ReconstructsAlternatingPredictorsAndCurve(bool little) {
    var file = _Tiff(4, 1, 65000, 32803, [0x33, 0x22, 0x01, 0xB5], little: little, curve: true);
    var sensor = CameraRawReader.ReadSensor(file);
    Assert.Multiple(() => {
      Assert.That(sensor.Samples, Is.EqualTo(new ushort[] { 10, 12, 14, 8 }));
      Assert.That(sensor.Channels, Is.EqualTo(1));
      Assert.That(sensor.Width, Is.EqualTo(4));
      Assert.That(sensor.Height, Is.EqualTo(1));
      Assert.That(sensor.Codec, Does.Contain("65000"));
    });
  }

  [Test]
  [Category("Unit")]
  public void Cfa65000_AbsoluteBlockBypassesPredictors() {
    var file = _Tiff(8, 1, 65000, 32803, [0xDD, 0x1A, 0x02, 0x20, 0x03, 0x30, 0x04, 0x40, 0x05, 0x50, 0x06, 0x60]);
    Assert.That(CameraRawReader.ReadSensor(file).Samples, Is.EqualTo(new ushort[] { 0x135, 0x246, 0xADD, 2, 3, 4, 5, 6 }));
  }

  [Test]
  [Category("Unit")]
  public void Rgb65000_UsesIndependentChannelPredictors() {
    var sensor = CameraRawReader.ReadSensor(_Tiff(1, 1, 65000, 2, [0x33, 0x03, 0x01, 0xF5]));
    Assert.Multiple(() => {
      Assert.That(sensor.Channels, Is.EqualTo(3));
      Assert.That(sensor.Samples, Is.EqualTo(new ushort[] { 5, 6, 7 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Ycbcr65000_ReconstructsTwoRows() {
    var sensor = CameraRawReader.ReadSensor(_Tiff(2, 2, 65000, 6, [0x33, 0x33, 0, 0, 0x09, 0x24, 0, 0]));
    Assert.Multiple(() => {
      Assert.That(sensor.Channels, Is.EqualTo(3));
      Assert.That(sensor.Samples, Is.EqualTo(new ushort[] { 4, 4, 4, 8, 8, 8, 4, 4, 4, 8, 8, 8 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Dc120_RotatesEachStoredRow() {
    var payload = Enumerable.Range(0, 848 * 976).Select(i => (byte)(i % 251)).ToArray();
    var sensor = CameraRawReader.ReadSensor(_Tiff(848, 976, 1, 32803, payload, model: "DC120"));
    Assert.Multiple(() => {
      Assert.That(sensor[0, 0], Is.EqualTo(payload[0]));
      Assert.That(sensor[0, 1], Is.EqualTo(payload[848 + (192 + 636) % 848]));
      Assert.That(sensor[847, 2], Is.EqualTo(payload[2 * 848 + (847 + 2 * 187 + 424) % 848]));
      Assert.That(sensor.WhiteLevel, Is.EqualTo(255));
    });
  }

  [Test]
  [Category("Unit")]
  public void Dc50_RadcConstantMosaic() {
    // All multipliers 16, all predictor runs, and zero repeated-run corrections.
    var bits = new List<int>();
    void Write(int value, int count) {
      for (var i = count - 1; i >= 0; --i)
        bits.Add((value >> i) & 1);
    }
    for (var row = 0; row < 512; row += 4) {
      for (var c = 0; c < 3; ++c)
        Write(16, 6);
      for (var pass = 0; pass < 4; ++pass) {
        Write(0, 1); // tree 1: repeated predictor
        for (var run = 0; run < 24; ++run) {
          Write(15, 4); // tree 9: eight repeats and continuation
          Write(0, 4); // four zero corrections (tree 10)
        }
      }
    }
    var payload = new byte[(bits.Count + 7) / 8];
    for (var i = 0; i < bits.Count; ++i)
      payload[i / 8] |= (byte)(bits[i] << (7 - i % 8));
    var sensor = CameraRawReader.ReadSensor(_Tiff(768, 512, 65000, 32803, payload, model: "DC50", payloadOffset: 19712));
    Assert.Multiple(() => {
      Assert.That(sensor.Samples.Length, Is.EqualTo(768 * 512));
      Assert.That(sensor.Samples.Distinct(), Is.EqualTo(new ushort[] { 3022 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void HeaderInfoAndDetection_UseSensorNotPreview() {
    var file = _Tiff(4, 1, 65000, 32803, [0x33, 0x22, 0x01, 0xB5]);
    var info = CameraRawFile.ReadImageInfo(file.AsSpan(0, file.Length - 4));
    var full = CameraRawReader.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(file), Is.EqualTo(ImageFormat.CameraRaw));
      Assert.That(info?.Width, Is.EqualTo(full.Width));
      Assert.That(info?.Height, Is.EqualTo(full.Height));
      Assert.That(full.Sensor, Is.Not.Null);
    });
  }

  [Test]
  [Category("Unit")]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Bmp)]
  public void ForeignPicture_IsNotKodakRaw(ImageFormat format) {
    var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[8 * 8 * 3] };
    var data = FormatRegistry.Write(picture, format)!;
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.Not.EqualTo(ImageFormat.CameraRaw));
    Assert.Throws<NotSupportedException>(() => CameraRawReader.ReadSensor(data));
  }

  [Test]
  [Category("Unit")]
  public void InvalidSensorPayloadAndDimensions_AreRefused() {
    var file = _Tiff(4, 1, 65000, 32803, [0x33, 0x22, 0x01, 0xB5]);
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(file[..^1]));
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(_Tiff(100000, 100000, 65000, 32803, [0, 0])));
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(_Tiff(4, 1, 65000, 32803, [0x11, 0x11, 0, 0])));
  }

  [Test]
  [Explicit("Reads real camera files from CAMERA_RAW_CORPUS using LibRaw.")]
  public void Corpus_KodakMosaicsMatchLibRaw() {
    var files = LibRawOracle.CorpusFiles(".dcr", ".dcs", ".kdc", ".tif").ToArray();
    if (files.Length == 0)
      Assert.Inconclusive("Set CAMERA_RAW_CORPUS to a folder containing Kodak raw files.");
    var compared = 0;
    Assert.Multiple(() => {
      foreach (var path in files) {
        var bytes = File.ReadAllBytes(path);
        if (!CameraRawReader.ClaimsSensor(bytes))
          continue;
        var ours = CameraRawReader.ReadSensor(bytes);
        var theirs = LibRawOracle.UnprocessedFile(path);
        if (theirs == null)
          continue;
        ++compared;
        TestContext.Out.WriteLine($"{Path.GetFileName(path)} {ours.Codec} {ours.Width}x{ours.Height}");
        Assert.That(LibRawOracle.FirstDifference(ours, theirs.Value), Is.Null, path);
      }
    });
    Assert.That(compared, Is.GreaterThan(0));
  }

  [Test]
  [Explicit("Reads real camera files from CAMERA_RAW_CORPUS.")]
  public void Corpus_KodakRawsAreDetectedAndDeveloped() {
    var files = LibRawOracle.CorpusFiles(".dcr", ".dcs", ".kdc", ".tif").ToArray();
    if (files.Length == 0)
      Assert.Inconclusive("Set CAMERA_RAW_CORPUS to a folder containing Kodak raw files.");
    Assert.Multiple(() => {
      foreach (var path in files) {
        var file = new FileInfo(path);
        var detected = FormatRegistry.DetectFromFile(file);
        var picture = FormatRegistry.Read(file);
        TestContext.Out.WriteLine($"{file.Name} {detected} {picture?.Width}x{picture?.Height}");
        Assert.That(detected, Is.EqualTo(ImageFormat.CameraRaw), path);
        Assert.That(picture, Is.Not.Null, path);
      }
    });
  }

  // A TIFF with one sensor IFD and optionally a Kodak private IFD containing the expansion curve.
  private static byte[] _Tiff(int width, int height, int compression, int photometric, byte[] payload,
    bool little = true, bool curve = false, string model = "DCS Pro 14n", int payloadOffset = 10000) {
    var data = new byte[payloadOffset + payload.Length];
    void U16(int at, int value) {
      if (little) BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at), (ushort)value);
      else BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at), (ushort)value);
    }
    void U32(int at, int value) {
      if (little) BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), (uint)value);
      else BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at), (uint)value);
    }
    data[0] = data[1] = (byte)(little ? 'I' : 'M');
    U16(2, 42);
    U32(4, 8);
    var at = 10;
    U16(8, curve ? 12 : 11);
    void Tag(int tag, int type, int count, int value) {
      U16(at, tag); U16(at + 2, type); U32(at + 4, count);
      if (type == 3 && count == 1) U16(at + 8, value);
      else U32(at + 8, value);
      at += 12;
    }
    Tag(256, 4, 1, width);
    Tag(257, 4, 1, height);
    Tag(258, 3, 1, 12);
    Tag(259, 3, 1, compression);
    Tag(262, 3, 1, photometric);
    Tag(271, 2, 6, 256);
    Tag(272, 2, model.Length + 1, 272);
    Tag(273, 4, 1, payloadOffset);
    Tag(277, 3, 1, photometric is 2 or 6 ? 3 : 1);
    Tag(278, 4, 1, height);
    Tag(279, 4, 1, payload.Length);
    if (curve) Tag(0x8290, 4, 1, 320);
    "Kodak\0"u8.CopyTo(data.AsSpan(256));
    System.Text.Encoding.ASCII.GetBytes(model).CopyTo(data, 272);
    if (curve) {
      U16(320, 1);
      at = 322;
      Tag(0x090D, 3, 1024, 512);
      for (var i = 0; i < 1024; ++i)
        U16(512 + 2 * i, 2 * i);
    }
    payload.CopyTo(data, payloadOffset);
    return data;
  }
}
