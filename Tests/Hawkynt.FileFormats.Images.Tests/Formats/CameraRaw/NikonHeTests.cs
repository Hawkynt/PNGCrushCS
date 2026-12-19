using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.CameraRaw.Tests;

/// <summary>Nikon NEF High Efficiency (HE / HE★, TicoRAW) sensor decoding.</summary>
[TestFixture]
public sealed class NikonHeTests {

  /// <summary>
  /// Synthetic HE NEFs and the SHA-256 of their decoded mosaic (16-bit little-endian samples, row by
  /// row). The hashes are those of LibRaw's own decoding: <c>unprocessed_raw -T</c> of LibRaw master
  /// (commit b29395f, 2026-12-18, the first line with the High Efficiency decoder) agreed with this
  /// decoder sample for sample on every one of these files.
  /// </summary>
  private static readonly object[] _LibRawDecodes = [
    new object[] { 128, 150, 2, true, true, 8, "AB75209E7CA0D8A7A47165C45F126CD2F47FA0D4E134B511E71626EF548BE4A9" },
    new object[] { 128, 150, 3, false, false, 8, "889E0721517080E0FEB30352347A137F40D5FCB445C28C057D07E0717079DE20" },
    new object[] { 200, 77, 4, true, false, 4, "1CAA9FC3022DEF41E2B21C347B5D14BC6F29C6FCDD76E8582B1E10F0BBF1B092" },
    new object[] { 96, 64, 5, false, true, 32, "5E0A46A950399FCFEFAA99BCEC67D87BE7FFC0F69E4EAE8DF662F6A145117682" },
    new object[] { 256, 130, 6, true, true, 16, "586181C429FFA90086FA8E7E11D2F4D88714AF3EFE8695EB55D58AB339790D43" },
  ];

  private static string _Hash(ushort[] samples) {
    var bytes = new byte[samples.Length * 2];
    for (var i = 0; i < samples.Length; ++i) {
      bytes[2 * i] = (byte)samples[i];
      bytes[2 * i + 1] = (byte)(samples[i] >> 8);
    }

    return Convert.ToHexString(SHA256.HashData(bytes));
  }

  private static byte[] _Nef(int width = 128, int height = 150, int seed = 2, string model = "NIKON Z 9")
    => NikonHeFixture.Nef(NikonHeFixture.Codestream(width, height, seed), width, height, model);

  [TestCaseSource(nameof(_LibRawDecodes))]
  [Category("Unit")]
  public void SyntheticStream_MatchesLibRawDecode(int width, int height, int seed, bool separateSigns, bool uniform, int sliceHeight, string expected) {
    var file = NikonHeFixture.Nef(NikonHeFixture.Codestream(width, height, seed, separateSigns, uniform, sliceHeight), width, height);
    var sensor = CameraRawReader.ReadSensor(file);
    Assert.Multiple(() => {
      Assert.That(sensor.Width, Is.EqualTo(width));
      Assert.That(sensor.Height, Is.EqualTo(height));
      Assert.That(_Hash(sensor.Samples), Is.EqualTo(expected));
    });
  }

  [Test]
  public void SyntheticStreams_MatchInstalledLibRaw() {
    var compared = 0;
    foreach (object[] row in _LibRawDecodes) {
      var (width, height, seed) = ((int)row[0], (int)row[1], (int)row[2]);
      var file = NikonHeFixture.Nef(NikonHeFixture.Codestream(width, height, seed, (bool)row[3], (bool)row[4], (int)row[5]), width, height);
      if (LibRawOracle.Unprocessed(file, ".nef") is not { } theirs)
        continue;
      Assert.That(LibRawOracle.FirstDifference(CameraRawReader.ReadSensor(file), theirs), Is.Null, $"{width}x{height} seed {seed}");
      ++compared;
    }

    if (compared == 0)
      Assert.Inconclusive("The LibRaw on this machine does not decode Nikon High Efficiency NEFs (it needs master after 2026-11).");
  }

  [Test]
  [Category("Unit")]
  public void Header_ComesFromNefAndMakerNote() {
    var file = _Nef();
    var sensor = CameraRawReader.ReadSensor(file);
    Assert.Multiple(() => {
      Assert.That(sensor.BitsPerSample, Is.EqualTo(14));
      Assert.That(sensor.WhiteLevel, Is.EqualTo(16383));
      Assert.That(sensor.CfaPattern, Is.EqualTo(new byte[] { 0, 1, 1, 2 }));
      Assert.That(sensor.BlackLevels, Is.EqualTo(new[] { 1008, 1008, 1008, 1008 }));
      Assert.That(sensor.WhiteBalance![0], Is.EqualTo(1015f / 512).Within(1e-6));
      Assert.That(sensor.WhiteBalance[2], Is.EqualTo(734f / 512).Within(1e-6));
      Assert.That(sensor.Codec, Is.EqualTo("Nikon High Efficiency 14-bit"));
      Assert.That(FormatRegistry.DetectFromBytes(file), Is.EqualTo(ImageFormat.CameraRaw));
    });

    var info = CameraRawFile.ReadImageInfo(file);
    var image = CameraRawReader.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(info?.Width, Is.EqualTo(image.Width));
      Assert.That(info?.Height, Is.EqualTo(image.Height));
      Assert.That(info?.Compression, Is.EqualTo(sensor.Codec));
      Assert.That(image.Manufacturer, Is.EqualTo(CameraRawManufacturer.Nikon));
      Assert.That(image.Sensor, Is.Not.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void CodestreamHeader_StatesGeometry() {
    var stream = NikonHeFixture.Codestream(200, 77, 4);
    Assert.Multiple(() => {
      Assert.That(NikonHeCodestream.StartsCodestream(stream), Is.True);
      Assert.That(NikonHeDecoder.ReadGeometry(stream), Is.EqualTo((200, 77, 14)));
    });
  }

  [Test]
  [Category("Unit")]
  public void OtherModels_AreNotClaimed() {
    Assert.Multiple(() => {
      Assert.That(NefHeSensorDecoder.Claims(_Nef(model: "NIKON Z 9")), Is.True);
      Assert.That(NefHeSensorDecoder.Claims(_Nef(model: "NIKON Z f")), Is.True);
      Assert.That(NefHeSensorDecoder.Claims(_Nef(model: "NIKON D850")), Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedOrCorruptStreams_AreRefused() {
    var stream = NikonHeFixture.Codestream(128, 150, 2);
    var file = _Nef();
    Assert.Multiple(() => {
      // File cut short inside the strip.
      Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(file[..^200]));
      // Strip cut short, stated length consistent with it.
      Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(NikonHeFixture.Nef(stream[..^40], 128, 150)));
      Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(NikonHeFixture.Nef(stream[..300], 128, 150)));
      // The NEF and the codestream disagree on the size.
      Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(NikonHeFixture.Nef(stream, 128, 148)));
      // Not intoPIX's capabilities.
      var plain = (byte[])stream.Clone();
      plain[6] = (byte)'X';
      Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(NikonHeFixture.Nef(plain, 128, 150)));
      // A slice header overwritten.
      var slice = (byte[])stream.Clone();
      var at = stream.AsSpan().IndexOf(new byte[] { 0xFF, 0x20, 0x00, 0x04, 0x00, 0x01 });
      slice[at + 5] = 7;
      Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(NikonHeFixture.Nef(slice, 128, 150)));
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdGeometry_IsRefusedBeforeAllocating() {
    // A 65534 × 65534 header over a few kilobytes: the slices cannot be there, and that is found out
    // from the precinct lengths before the planes (eight bytes per pixel) are asked for.
    var stream = NikonHeFixture.Codestream(128, 150, 2);
    stream[50] = 0xFF;
    stream[51] = 0xFE;
    stream[52] = 0xFF;
    stream[53] = 0xFE;
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => NikonHeDecoder.Decode(stream, 65534, 65534));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(16L << 20));
  }

  [Test]
  [Category("Unit")]
  public void FlippedBits_AreDecodedOrRefusedByName() {
    var clean = NikonHeFixture.Codestream(128, 150, 2);
    var random = new Random(600);
    for (var round = 0; round < 300; ++round) {
      var stream = (byte[])clean.Clone();
      for (var flips = random.Next(1, 4); flips > 0; --flips)
        stream[random.Next(stream.Length)] ^= (byte)(1 << random.Next(8));
      var before = GC.GetAllocatedBytesForCurrentThread();
      try {
        NikonHeDecoder.Decode(stream, 128, 150);
      } catch (InvalidDataException) {
        // A refusal by name is the other acceptable outcome.
      }

      Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(64L << 20), $"round {round}");
    }
  }

  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Bmp)]
  [Category("Unit")]
  public void ForeignPictures_AreNotHighEfficiencyNefs(ImageFormat format) {
    var image = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[8 * 8 * 3] };
    var bytes = FormatRegistry.Write(image, format)!;
    Assert.That(NefHeSensorDecoder.Claims(bytes), Is.False);
  }

  [Test]
  [Explicit("Reads real Nikon HE / HE* NEF files from CAMERA_RAW_CORPUS; needs a LibRaw with the High Efficiency decoder (master after 2026-11).")]
  public void Corpus_EveryHighEfficiencyNefMatchesLibRaw() {
    var files = LibRawOracle.CorpusFiles(".nef").Where(path => NefHeSensorDecoder.Claims(File.ReadAllBytes(path))).ToList();
    if (files.Count == 0)
      Assert.Inconclusive("Set CAMERA_RAW_CORPUS to a folder with Nikon Z 8 / Z 9 High Efficiency NEFs.");
    var compared = 0;
    foreach (var path in files) {
      var theirs = LibRawOracle.UnprocessedFile(path);
      if (theirs == null)
        continue;
      var ours = CameraRawReader.ReadSensor(File.ReadAllBytes(path));
      Assert.That(LibRawOracle.FirstDifference(ours, theirs.Value), Is.Null, path);
      ++compared;
    }

    if (compared == 0)
      Assert.Inconclusive("The LibRaw on this machine does not decode Nikon High Efficiency NEFs.");
  }
}
