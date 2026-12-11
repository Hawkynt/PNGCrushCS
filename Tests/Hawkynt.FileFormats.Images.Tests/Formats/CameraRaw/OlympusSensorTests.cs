using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.CameraRaw.Tests;

/// <summary>Olympus/OM System ORF and ORI sensor data, held to LibRaw sample for sample.</summary>
[TestFixture]
public sealed class OlympusSensorTests {

  private static OlympusFixture.Options _Default => new();

  private static void _AssertDecodes(byte[] file, ushort[] expected, int width, int height) {
    var sensor = CameraRawReader.ReadSensor(file);
    Assert.Multiple(() => {
      Assert.That(sensor.Width, Is.EqualTo(width));
      Assert.That(sensor.Height, Is.EqualTo(height));
      Assert.That(sensor.Samples, Is.EqualTo(expected));
    });
  }

  private static void _AssertLibRawAgrees(byte[] file, ushort[] expected, string extension = ".orf") {
    var theirs = LibRawOracle.Unprocessed(file, extension);
    if (theirs == null)
      Assert.Inconclusive("LibRaw on this machine would not decode the fixture.");

    Assert.That(theirs!.Value.Samples, Is.EqualTo(expected), "LibRaw reads the fixture differently from what was encoded.");
    var ours = CameraRawReader.ReadSensor(file);
    Assert.That(LibRawOracle.FirstDifference(ours, theirs.Value), Is.Null);
  }

  [Test]
  [Category("Unit")]
  [TestCase(64, 48)]
  [TestCase(37, 30)]
  [TestCase(2, 2)]
  [TestCase(1, 1)]
  [TestCase(301, 7)]
  public void Compressed_RoundTripsTheEncodedSamples(int width, int height) {
    var samples = OlympusFixture.Samples(width, height);
    var file = OlympusFixture.Build(samples, width, height, _Default);
    _AssertDecodes(file, samples, width, height);
  }

  [Test]
  [Category("Unit")]
  public void Compressed_FourteenBit_RoundTrips() {
    var samples = OlympusFixture.Samples(96, 64, bits: 14, seed: 7);
    var file = OlympusFixture.Build(samples, 96, 64, _Default with { ValidBits = 14 });
    _AssertDecodes(file, samples, 96, 64);
    var sensor = CameraRawReader.ReadSensor(file);
    Assert.Multiple(() => {
      Assert.That(sensor.BitsPerSample, Is.EqualTo(14));
      Assert.That(sensor.WhiteLevel, Is.EqualTo(16383));
      Assert.That(sensor.BlackLevels, Is.EqualTo(new[] { 1024, 1028, 1032, 1036 }), "14-bit black levels are stated in 12-bit units");
    });
  }

  [Test]
  [Category("Conformance")]
  public void Compressed_LibRawReadsTheSameSamples() {
    var samples = OlympusFixture.Samples(64, 48);
    _AssertLibRawAgrees(OlympusFixture.Build(samples, 64, 48, _Default), samples);
  }

  [Test]
  [Category("Conformance")]
  public void Compressed_FourteenBit_LibRawReadsTheSameSamples() {
    var samples = OlympusFixture.Samples(64, 48, bits: 14, seed: 3);
    _AssertLibRawAgrees(OlympusFixture.Build(samples, 64, 48, _Default with { ValidBits = 14, Make = "OM Digital Solutions", Model = "OM-1MarkII" }), samples);
  }

  [Test]
  [Category("Unit")]
  public void Unpacked_ShiftsTheTopAlignedWordsDown() {
    var samples = OlympusFixture.Samples(40, 48, seed: 5);
    var file = OlympusFixture.Build(samples, 40, 48, _Default with { Layout = OlympusFixture.Layout.Unpacked, Model = "E-1", Make = "OLYMPUS CORPORATION" });
    _AssertDecodes(file, samples, 40, 48);
    Assert.That(CameraRawReader.ReadSensor(file).Codec, Does.Contain("unpacked"));
  }

  [Test]
  [Category("Conformance")]
  public void Unpacked_LibRawReadsTheSameSamples() {
    var samples = OlympusFixture.Samples(40, 48, seed: 5);
    _AssertLibRawAgrees(OlympusFixture.Build(samples, 40, 48, _Default with { Layout = OlympusFixture.Layout.Unpacked, Model = "E-1", Make = "OLYMPUS CORPORATION" }), samples);
  }

  [Test]
  [Category("Unit")]
  [TestCase(64, 48)]
  [TestCase(30, 9)]
  public void Packed_ReadsOlympusTwelveBitPacking(int width, int height) {
    var samples = OlympusFixture.Samples(width, height, seed: 9);
    var file = OlympusFixture.Build(samples, width, height, _Default with { Layout = OlympusFixture.Layout.Packed });
    _AssertDecodes(file, samples, width, height);
    Assert.That(CameraRawReader.ReadSensor(file).Codec, Does.Contain("packed"));
  }

  [Test]
  [Category("Conformance")]
  public void Packed_LibRawReadsTheSameSamples() {
    var samples = OlympusFixture.Samples(64, 48, seed: 9);
    _AssertLibRawAgrees(OlympusFixture.Build(samples, 64, 48, _Default with { Layout = OlympusFixture.Layout.Packed }), samples);
  }

  [Test]
  [Category("Unit")]
  [TestCase(true, (ushort)0x4F52, "IIRO")]
  [TestCase(true, (ushort)0x5352, "IIRS")]
  [TestCase(false, (ushort)0x4F52, "MMOR")]
  public void EveryByteOrderVariantDecodes(bool little, ushort magic, string header) {
    var samples = OlympusFixture.Samples(48, 32, seed: 11);
    foreach (var layout in new[] { OlympusFixture.Layout.Compressed, OlympusFixture.Layout.Unpacked, OlympusFixture.Layout.Packed }) {
      var file = OlympusFixture.Build(samples, 48, 32, _Default with { LittleEndian = little, Magic = magic, Layout = layout });
      Assert.That(System.Text.Encoding.ASCII.GetString(file, 0, 4), Is.EqualTo(header));
      _AssertDecodes(file, samples, 48, 32);
    }
  }

  [Test]
  [Category("Conformance")]
  public void BigEndian_LibRawReadsTheSameSamples() {
    var samples = OlympusFixture.Samples(64, 48, seed: 13);
    _AssertLibRawAgrees(OlympusFixture.Build(samples, 64, 48, _Default with { LittleEndian = false }), samples);
  }

  [Test]
  [Category("Unit")]
  public void MakerNote_SuppliesLevelsBalanceCropAndPattern() {
    var samples = OlympusFixture.Samples(64, 48);
    var file = OlympusFixture.Build(samples, 64, 48, _Default with { Crop = [4, 2, 56, 44], CfaPattern = [1, 0, 2, 1] });
    var sensor = CameraRawReader.ReadSensor(file);
    Assert.Multiple(() => {
      Assert.That(sensor.CfaPattern, Is.EqualTo(new byte[] { 1, 0, 2, 1 }));
      // Olympus states red, green, green, blue; on a G R / B G cell that is G1 R / B G2.
      Assert.That(sensor.BlackLevels, Is.EqualTo(new[] { 257, 256, 259, 258 }));
      Assert.That(sensor.WhiteLevel, Is.EqualTo(4095));
      Assert.That(sensor.WhiteBalance, Is.EqualTo(new[] { 516 / 256f, 1f, 480 / 256f }));
      Assert.That(sensor.Crop, Is.EqualTo((4, 2, 56, 44)));
    });
  }

  [Test]
  [Category("Unit")]
  public void WithoutAMakerNote_TheDefaultCoderAndPatternApply() {
    var samples = OlympusFixture.Samples(32, 32);
    var file = OlympusFixture.Build(samples, 32, 32, _Default with { WithMakerNote = false });
    var sensor = CameraRawReader.ReadSensor(file);
    Assert.Multiple(() => {
      Assert.That(sensor.Samples, Is.EqualTo(samples));
      Assert.That(sensor.CfaPattern, Is.EqualTo(new byte[] { 0, 1, 1, 2 }));
      Assert.That(sensor.BlackLevels, Is.EqualTo(new[] { 0 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void ReadImageInfo_MatchesTheFullDecode() {
    var samples = OlympusFixture.Samples(64, 48);
    var file = OlympusFixture.Build(samples, 64, 48, _Default with { Crop = [4, 2, 56, 44] });
    var info = CameraRawFile.ReadImageInfo(file);
    var full = CameraRawReader.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(info, Is.Not.Null);
      Assert.That(info!.Value.Width, Is.EqualTo(full.Width).And.EqualTo(56));
      Assert.That(info.Value.Height, Is.EqualTo(full.Height).And.EqualTo(44));
      Assert.That(info.Value.Compression, Is.EqualTo(full.Sensor!.Codec));
      Assert.That(full.Manufacturer, Is.EqualTo(CameraRawManufacturer.Olympus));
      Assert.That(full.Model, Is.EqualTo("E-M5"));
      Assert.That(full.PixelData.Length, Is.EqualTo(56 * 44 * 3));
    });
  }

  [Test]
  [Category("Unit")]
  public void ReadImageInfo_NeedsOnlyTheHeaders() {
    var samples = OlympusFixture.Samples(64, 48);
    var file = OlympusFixture.Build(samples, 64, 48, _Default);
    // The sensor data is the last thing in the fixture; cut most of it away.
    var info = CameraRawFile.ReadImageInfo(file.AsSpan(0, file.Length - 1000));
    Assert.That(info?.Width, Is.EqualTo(64));
  }

  [Test]
  [Category("Unit")]
  public void Detection_ClaimsTheOrfForCameraRaw() {
    var file = OlympusFixture.Build(OlympusFixture.Samples(32, 32), 32, 32, _Default);
    Assert.That(FormatRegistry.DetectFromBytes(file), Is.EqualTo(ImageFormat.CameraRaw));
    Assert.That(FormatRegistry.DetectFromExtension(".ori"), Is.EqualTo(ImageFormat.CameraRaw));
  }

  [Test]
  [Category("Unit")]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Bmp)]
  public void ForeignPicturesNamedOrf_AreRefused(ImageFormat format) {
    var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[8 * 8 * 3] };
    var bytes = FormatRegistry.Write(picture, format)!;
    Assert.Multiple(() => {
      Assert.That(OrfClaims(bytes), Is.False);
      Assert.Throws<InvalidDataException>(() => CameraRawReader.FromBytes(bytes));
    });
  }

  private static bool OrfClaims(byte[] bytes) {
    try {
      CameraRawReader.ReadSensor(bytes);
      return true;
    } catch (NotSupportedException) {
      return false;
    }
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var samples = OlympusFixture.Samples(64, 48);
    foreach (var layout in new[] { OlympusFixture.Layout.Compressed, OlympusFixture.Layout.Unpacked, OlympusFixture.Layout.Packed }) {
      var file = OlympusFixture.Build(samples, 64, 48, _Default with { Layout = layout });
      var cut = file[..(file.Length - file.Length / 4)];
      Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(cut), layout.ToString());
    }
  }

  [Test]
  [Category("Unit")]
  public void OversizedGeometry_IsRefusedBeforeAllocating() {
    var file = OlympusFixture.Build(OlympusFixture.Samples(16, 16), 16, 16, _Default);
    // Width is the first entry of the first directory (offset 8): count(2) + tag(2) + type(2) + count(4) → value at 18.
    BitConverter.GetBytes(60000u).CopyTo(file, 8 + 2 + 8);
    var ex = Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(file));
    Assert.That(ex!.Message, Does.Contain("60000"));
  }

  [Test]
  [Category("Unit")]
  public void CorruptStreamHeader_IsRefused() {
    var samples = OlympusFixture.Samples(32, 32);
    var file = OlympusFixture.Build(samples, 32, 32, _Default);
    var sensor = CameraRawReader.ReadSensor(file);
    Assert.That(sensor.Samples, Is.EqualTo(samples));

    // The stream opens with 00 00 00 00 01 00 00; find and spoil it.
    var at = file.AsSpan().IndexOf(new byte[] { 0, 0, 0, 0, 1, 0, 0 });
    file[at + 4] = 2;
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(file));
  }

  [Test]
  [Category("Unit")]
  public void Render_DevelopsTheCroppedPicture() {
    var samples = OlympusFixture.Samples(64, 48);
    var file = OlympusFixture.Build(samples, 64, 48, _Default with { Crop = [4, 2, 56, 44] });
    var picture = CameraRawFile.ToRawImage(CameraRawReader.FromBytes(file));
    Assert.Multiple(() => {
      Assert.That(picture.Width, Is.EqualTo(56));
      Assert.That(picture.Height, Is.EqualTo(44));
      Assert.That(picture.PixelData.Any(static b => b != 0), Is.True);
    });
  }

  /// <summary>Every real ORF/ORI in <c>CAMERA_RAW_CORPUS</c>, exactly against LibRaw.</summary>
  [Test]
  [Explicit("Reads real camera files from CAMERA_RAW_CORPUS.")]
  public void Corpus_EveryOrfMatchesLibRaw() {
    var files = LibRawOracle.CorpusFiles(".orf", ".ori").ToList();
    if (files.Count == 0)
      Assert.Inconclusive($"Set {LibRawOracle.CorpusVariable} to a folder of real ORF/ORI files.");

    var failures = new System.Collections.Generic.List<string>();
    foreach (var path in files) {
      var theirs = LibRawOracle.UnprocessedFile(path);
      if (theirs == null) {
        TestContext.Out.WriteLine($"{Path.GetFileName(path)}: LibRaw would not decode it");
        continue;
      }

      var ours = CameraRawReader.ReadSensor(File.ReadAllBytes(path));
      var difference = LibRawOracle.FirstDifference(ours, theirs.Value);
      TestContext.Out.WriteLine($"{Path.GetFileName(path)}: {ours.Codec} {ours.Width}x{ours.Height} — {difference ?? "identical"}");
      if (difference != null)
        failures.Add($"{Path.GetFileName(path)}: {difference}");
    }

    Assert.That(failures, Is.Empty);
  }
}
