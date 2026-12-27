using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileFormat.CameraRaw;
using FileFormat.CameraRaw.Tests;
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
  public void GivenOutOfBoundsCodeblock_WhenDecoded_ThenRefused() {
    var tile = _FlatTile();
    // The first large chunk follows eleven four-byte header pairs. Make its
    // declared 32-bit segment count exceed the entire packet.
    var marker = new byte[] { 0x60, 0x00, 0x00, 0x05 };
    var offset = tile.AsSpan().IndexOf(marker);
    Assert.That(offset, Is.GreaterThanOrEqualTo(0));
    tile[offset] = 0x60;
    tile[offset + 1] = 0xff;
    tile[offset + 2] = 0xff;
    tile[offset + 3] = 0xff;
    Assert.Throws<InvalidDataException>(() => GprVc5.Decode(tile, 48, 48, 4095, [0, 1, 1, 2]));
  }

  [Test]
  [Category("Unit")]
  public void GivenInvalidChannelCount_WhenDecoded_ThenRefused() {
    var tile = _FlatTile();
    // The channel count (tag 12) is one of the four-byte header pairs after the "VC-5" marker.
    var at = 4;
    while (BinaryPrimitives.ReadInt16BigEndian(tile.AsSpan(at)) != 12)
      at += 4;
    BinaryPrimitives.WriteUInt16BigEndian(tile.AsSpan(at + 2), 3);
    Assert.Throws<InvalidDataException>(() => GprVc5.Decode(tile, 48, 48, 4095, [0, 1, 1, 2]));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedTile_WhenDecoded_ThenRefused() {
    var tile = _FlatTile();
    Assert.Throws<InvalidDataException>(() => GprVc5.Decode(tile[..^4], 48, 48, 4095, [0, 1, 1, 2]));
  }

  [Test]
  [Category("Unit")]
  public void GivenBayerMosaic_WhenTileIsWritten_ThenImageHeaderUsesGoProSyntax() {
    var tile = GprVc5.Encode(Enumerable.Repeat((ushort)1024, 64 * 48).ToArray(), 64, 48, 4095, [0, 1, 1, 2]);
    // The pinned GoPro SDK emits this header order, with an implicit ten-band count.
    Assert.That(tile.AsSpan(0, 36).ToArray(), Is.EqualTo(new byte[] {
      0x56, 0x43, 0x2d, 0x35, 0, 12, 0, 4, 0, 20, 0, 64, 0, 21, 0, 48,
      0, 84, 0, 4, 0, 106, 0, 2, 0, 107, 0, 2, 0, 108, 0, 1, 0, 102, 0, 12,
    }));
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
    Assert.That((decoded.Sensor.Width, decoded.Sensor.Height), Is.EqualTo((Math.Max(48, (width + 15) & ~15), Math.Max(48, (height + 15) & ~15))));
    Assert.That(decoded.Sensor.Crop, Is.EqualTo((0, 0, width, height)));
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
  [Explicit("Set GPR_TOOLS to the path of the original GoPro gpr_tools.")]
  [Category("Conformance")]
  public async Task GivenManagedGpr_WhenGoProExportsRaw_ThenSensorSamplesAgree() {
    var executable = Environment.GetEnvironmentVariable("GPR_TOOLS");
    if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
      Assert.Ignore("Set GPR_TOOLS to the path of the original GoPro gpr_tools.");

    var scratch = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "tmp");
    var directory = Directory.CreateDirectory(Path.Combine(scratch, $"gpr-oracle-{Guid.NewGuid():N}"));
    try {
      foreach (var (width, height, gbrg) in new[] { (64, 48, false), (49, 51, false), (128, 96, true), (49, 51, true) }) {
        var sensor = _OracleSensor(width, height, gbrg);
        var label = $"{width}x{height}-{(gbrg ? "gbrg" : "rggb")}";
        var input = Path.Combine(directory.FullName, label + ".GPR");
        var output = Path.Combine(directory.FullName, label + ".RAW");
        var bytes = GprFile.ToBytes(GprFile.FromSensor(sensor, "Synthetic"));
        File.WriteAllBytes(input, bytes);

        var start = new ProcessStartInfo(executable!) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-i", input, "-o", output })
          start.ArgumentList.Add(argument);
        using var oracle = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var stdout = oracle.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = oracle.StandardError.ReadToEndAsync(timeout.Token);
        try {
          await oracle.WaitForExitAsync(timeout.Token);
        } catch (OperationCanceledException) {
          oracle.Kill(entireProcessTree: true);
          await oracle.WaitForExitAsync();
          Assert.Fail($"GoPro decoder timed out for {label}.");
        }

        var log = (await stdout) + (await stderr);
        Assert.That(oracle.ExitCode, Is.Zero, $"{label}: {log}");
        Assert.That(log, Does.Not.Contain("Could not decode"), $"{label}: {log}");
        var native = File.ReadAllBytes(output);
        var stored = GprFile.FromSpan(bytes).Sensor;
        var managed = stored.Samples;
        Assert.That(stored.Crop, Is.EqualTo((0, 0, width, height)), label);
        Assert.That(native.Length, Is.EqualTo(managed.Length * 2), label);
        var shift = gbrg ? 2 : 0;
        var maximumDifference = 0;
        for (var i = 0; i < managed.Length; ++i)
          maximumDifference = Math.Max(maximumDifference,
            Math.Abs((managed[i] >> shift) - BinaryPrimitives.ReadUInt16LittleEndian(native.AsSpan(2 * i))));
        Assert.That(maximumDifference, Is.Zero, label);
      }
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [TestCase(64, 48, false)]
  [TestCase(49, 51, false)]
  [TestCase(128, 96, true)]
  [TestCase(49, 51, true)]
  [Explicit("Requires RawSpeed's rstest on PATH.")]
  [Category("Conformance")]
  public void GivenManagedGpr_WhenRawSpeedDecodes_ThenEveryStoredSampleMatches(int width, int height, bool gbrg) {
    var scratch = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "tmp");
    var directory = Directory.CreateDirectory(Path.Combine(scratch, $"gpr-rawspeed-{Guid.NewGuid():N}"));
    try {
      var data = GprFile.ToBytes(GprFile.FromSensor(_OracleSensor(width, height, gbrg), "Synthetic"));
      var input = Path.Combine(directory.FullName, "input.GPR");
      File.WriteAllBytes(input, data);

      var reference = RawSpeedOracle.Unprocessed(input);
      Assert.That(reference, Is.Not.Null, RawSpeedOracle.LastReport);
      var stored = GprFile.FromSpan(data).Sensor;
      Assert.That((reference!.Value.Width, reference.Value.Height), Is.EqualTo((stored.Width, stored.Height)));
      Assert.That(reference.Value.Samples, Is.EqualTo(stored.Samples));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static CameraRawSensor _OracleSensor(int width, int height, bool gbrg) => new() {
    Width = width, Height = height,
    Samples = Enumerable.Range(0, width * height)
      .Select(i => (ushort)(2400 + 8 * (i % width) + 4 * (i / width) + 384 * ((i % width & 1) + 2 * (i / width & 1)))).ToArray(),
    BitsPerSample = 14, WhiteLevel = 16383, CfaWidth = 2, CfaHeight = 2,
    CfaPattern = gbrg ? [1, 2, 0, 1] : [0, 1, 1, 2],
    BlackLevels = [64], WhiteBalance = [1f, 1f, 1f],
  };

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
}
