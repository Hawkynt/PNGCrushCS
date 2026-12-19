using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.CameraRaw;
using FileFormat.CameraRaw.Tests;
using Hawkynt.FileFormats.Images.Tests;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Gpr.Tests;

[TestFixture]
public sealed class GprTests {
  // A flat 48x48 tile: three wavelet levels yield 12x12, 6x6 and 3x3 bands.
  // Annex C's one-zero symbol is one zero bit, and its end marker is 0x3114ba3/26.
  // Construct independently of the encoder, including explicit tags without sections.
  private static byte[] _FlatTile() {
    var bytes = new List<byte> { 0x56, 0x43, 0x2d, 0x35 };
    void Tag(int tag, int value) {
      bytes.Add((byte)(tag >> 8)); bytes.Add((byte)tag);
      bytes.Add((byte)(value >> 8)); bytes.Add((byte)value);
    }
    void Block(byte[] data) {
      Tag(0x6000, data.Length / 4);
      bytes.AddRange(data);
    }
    Tag(20, 48); Tag(21, 48); Tag(12, 4); Tag(14, 10);
    Tag(84, 4); Tag(106, 2); Tag(107, 2); Tag(108, 1); Tag(102, 12);
    Tag(109, 0x2800); Tag(35, 16); Tag(53, 1);
    for (var c = 0; c < 4; ++c) {
      Tag(62, c);
      Tag(48, 0);
      var ll = new byte[20];
      for (var i = 0; i < 9; ++i)
        BinaryPrimitives.WriteUInt16BigEndian(ll.AsSpan(i * 2), 8192);
      Block(ll);
      for (var b = 1; b < 10; ++b) {
        var count = b <= 3 ? 9 : b <= 6 ? 36 : 144;
        var band = new byte[(count + 26 + 31) / 32 * 4];
        const uint marker = 0x3114ba3;
        for (var bit = 0; bit < 26; ++bit)
          if ((marker & (1u << (25 - bit))) != 0)
            band[(count + bit) / 8] |= (byte)(1 << (7 - (count + bit) % 8));
        Block(band);
      }
    }
    return bytes.ToArray();
  }

  [Test]
  [Category("Unit")]
  public void GivenFlatVc5Tile_WhenDecoded_ThenInverseLogSamplesMatch() {
    var tile = _FlatTile();
    var samples = GprVc5.Decode(tile, 48, 48, 4095, [0, 1, 1, 2]);
    var expected = (ushort)((int)(65535 * (Math.Pow(113, 2048 / 4095.0) - 1) / 112) >> 4);
    Assert.That(samples, Has.Length.EqualTo(48 * 48));
    Assert.That(samples, Is.All.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedTile_WhenDecoded_ThenRefused() {
    var tile = _FlatTile();
    Assert.Throws<InvalidDataException>(() => GprVc5.Decode(tile[..^4], 48, 48, 4095, [0, 1, 1, 2]));
  }

  [TestCase(1, 1)]
  [TestCase(49, 51)]
  [TestCase(64, 48)]
  [Category("Unit")]
  public void GivenFlatSensor_WhenWritten_ThenGprContainerAndSensorRoundTrip(int width, int height) {
    var sensor = new CameraRawSensor {
      Width = width, Height = height, Samples = Enumerable.Repeat((ushort)1024, width * height).ToArray(),
      BitsPerSample = 12, WhiteLevel = 4095, CfaWidth = 2, CfaHeight = 2, CfaPattern = [0, 1, 1, 2],
      BlackLevels = [64], WhiteBalance = [1f, 1f, 1f],
    };
    var bytes = GprFile.ToBytes(GprFile.FromSensor(sensor, "Synthetic"));
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Gpr));
    var decoded = GprFile.FromSpan(bytes);
    Assert.That((decoded.Sensor.Width, decoded.Sensor.Height), Is.EqualTo((width, height)));
    Assert.That(decoded.Sensor.CfaPattern, Is.EqualTo(sensor.CfaPattern));
    Assert.That(decoded.Sensor.BlackLevels, Is.EqualTo(sensor.BlackLevels));
    Assert.That(decoded.Sensor.WhiteLevel, Is.EqualTo(sensor.WhiteLevel));
    Assert.That(decoded.Sensor.Samples.All(s => Math.Abs(s - 1024) <= 8), Is.True);
    Assert.That(GprFile.ReadImageInfo(bytes), Is.Not.Null);
    var developed = GprFile.ToRawImage(decoded);
    Assert.That((developed.Width, developed.Height), Is.EqualTo((width, height)));
  }

  [Test]
  [Category("Unit")]
  public void GivenUnrelatedImage_WhenReadAsGpr_ThenRefused() {
    Assert.Throws<InvalidDataException>(() => GprFile.FromSpan([0xff, 0xd8, 0xff, 0xe0]));
    Assert.Throws<InvalidDataException>(() => GprFile.FromSpan([137, 80, 78, 71, 13, 10, 26, 10]));
    Assert.Throws<InvalidDataException>(() => GprFile.FromSpan([66, 77, 0, 0, 0, 0]));
  }

  [Test]
  [Category("Conformance")]
  public void RealGprCorpus_MatchesRawSpeed() {
    var paths = LibRawOracle.CorpusFiles(".gpr").ToArray();
    if (paths.Length == 0)
      Assert.Ignore("No GPR files in CAMERA_RAW_CORPUS.");

    var compared = 0;
    var failures = new List<string>();
    foreach (var path in paths) {
      var sensor = GprFile.FromSpan(File.ReadAllBytes(path)).Sensor;
      var oracle = RawSpeedOracle.Unprocessed(path);
      if (oracle == null)
        continue;
      if (LibRawOracle.FirstDifference(sensor, oracle.Value) is { } difference)
        failures.Add($"{Path.GetFileName(path)}: {difference}");
      TestContext.Out.WriteLine($"compared {Path.GetFileName(path)}");
      ++compared;
    }

    Assert.That(failures, Is.Empty);

    if (compared == 0)
      Assert.Inconclusive("RawSpeed decoded none of the GPR files.");
  }

  [Test]
  [Category("Conformance")]
  public void WrittenGpr_IsDecodedIdenticallyByRawSpeed() {
    // A smooth gradient with texture, written through our encoder, must read back the same through an
    // independent VC-5 decoder as through ours: that is what makes the writer's output a GPR.
    const int width = 96, height = 64;
    var samples = new ushort[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        samples[y * width + x] = (ushort)(64 + x * 30 + y * 17 + ((x * 7 + y * 13) % 23) * 5);
    var sensor = new CameraRawSensor {
      Width = width, Height = height, Samples = samples, BitsPerSample = 12, WhiteLevel = 4095,
      CfaWidth = 2, CfaHeight = 2, CfaPattern = [0, 1, 1, 2], BlackLevels = [64],
    };
    var directory = Path.Combine(Path.GetTempPath(), "gpr-writer-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try {
      var path = Path.Combine(directory, "written.gpr");
      File.WriteAllBytes(path, GprFile.ToBytes(GprFile.FromSensor(sensor, "HERO5 Black")));
      var ours = GprFile.FromSpan(File.ReadAllBytes(path)).Sensor;
      var theirs = RawSpeedOracle.Unprocessed(path);
      if (theirs == null)
        Assert.Inconclusive("RawSpeed did not decode the written GPR.");
      Assert.That(LibRawOracle.FirstDifference(ours, theirs!.Value), Is.Null, RawSpeedOracle.LastReport);
    } finally {
      try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
    }
  }
}
