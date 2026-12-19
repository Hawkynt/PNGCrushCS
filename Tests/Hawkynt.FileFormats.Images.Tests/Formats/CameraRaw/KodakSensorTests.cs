using System;
using System.IO;
using System.Linq;

namespace FileFormat.CameraRaw.Tests;

[TestFixture]
public sealed class KodakSensorTests {

  private static ushort[] _Identity() => Enumerable.Range(0, 0x10000).Select(i => (ushort)i).ToArray();

  // Four differences 5, 3, 2, -1 (two interleaved predictors give 5, 3, 7, 2): lengths 3, 2, 2, 1
  // in two nibble bytes, then the 16-bit word 0x005D whose bits, least significant first, are
  // 101 | 11 | 10 | 0. A count of four takes that word before any of the 32-bit refills.
  private static readonly byte[] _Block65000 = [0x23, 0x12, 0x00, 0x5d];

  [Test]
  [Category("Unit")]
  public void Kodak65000_DifferenceBlock_DecodesBothPredictors() {
    var data = new byte[8].Concat(_Block65000).ToArray();
    var samples = KodakDecompressors.Decode65000(data, 8, 4, 1, false, _Identity());
    Assert.That(samples, Is.EqualTo(new ushort[] { 5, 3, 7, 2 }));
  }

  [Test]
  [Category("Unit")]
  public void Kodak65000_NibbleAboveTwelve_ReadsAbsoluteTwelveBitWords() {
    // The first nibble pair 0x1/0xF is out of range, so the block is six big-endian words whose top
    // nibbles form the first two samples and whose low twelve bits are the other six.
    ushort[] words = [0xF123, 0x0456, 0x1789, 0x2ABC, 0x3DEF, 0x4001];
    var data = new byte[8].Concat(words.SelectMany(w => new[] { (byte)(w >> 8), (byte)w })).ToArray();
    var samples = KodakDecompressors.Decode65000(data, 8, 8, 1, false, _Identity());
    Assert.That(samples, Is.EqualTo(new ushort[] { 0xF13, 0x024, 0x123, 0x456, 0x789, 0xABC, 0xDEF, 0x001 }));
  }

  [Test]
  [Category("Unit")]
  public void Kodak65000_AppliesTheCurve() {
    var curve = _Identity().Select(v => (ushort)(v * 3)).ToArray();
    var data = new byte[8].Concat(_Block65000).ToArray();
    Assert.That(KodakDecompressors.Decode65000(data, 8, 4, 1, false, curve), Is.EqualTo(new ushort[] { 15, 9, 21, 6 }));
  }

  [Test]
  [Category("Unit")]
  public void Kodak65000_Truncated_IsRefused() {
    var data = new byte[8].Concat(_Block65000.Take(3)).ToArray();
    Assert.Throws<InvalidDataException>(() => KodakDecompressors.Decode65000(data, 8, 4, 1, false, _Identity()));
    Assert.Throws<InvalidDataException>(() => KodakDecompressors.Decode65000(new byte[64], 8, 30000, 30000, false, _Identity()));
  }

  [Test]
  [Category("Unit")]
  public void Kodak262_ChessboardPredictor_DecodesBothTables() {
    // Two strip offsets (32 rows each, big-endian), both pointing at byte 16. The even square takes
    // table one: category 7 is 11110 then 1100100 (100). The odd square takes table two: category 2
    // is 10 then 11 (3). Neither has a neighbour yet, so both predictions are zero.
    byte[] data = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 16, 0, 0, 0, 16, 0xF6, 0x4B, 0, 0];
    Assert.That(KodakDecompressors.Decode262(data, 8, 2, 1, _Identity()), Is.EqualTo(new ushort[] { 100, 3 }));
  }

  [Test]
  [Category("Unit")]
  public void Dc120_RowsAreRotatedByTheRowShift() {
    var data = new byte[8 + 848 * 4];
    for (var row = 0; row < 4; ++row)
      for (var i = 0; i < 848; ++i)
        data[8 + row * 848 + i] = (byte)(i * 7 + row);
    var samples = KodakDecompressors.DecodeDc120(data, 8, 848, 4);
    int[] multiplier = [162, 192, 187, 92];
    int[] addend = [0, 636, 424, 212];
    for (var row = 0; row < 4; ++row) {
      var shift = row * multiplier[row] + addend[row];
      Assert.That(samples[row * 848 + 5], Is.EqualTo((byte)(((5 + shift) % 848) * 7 + row)), $"row {row}");
    }
  }

  [Test]
  [Category("Unit")]
  public void Packed12_IsMostSignificantBitFirst() {
    byte[] data = [0, 0, 0, 0, 0, 0, 0, 0, 0x12, 0x34, 0x56, 0xAB, 0xCD, 0xEF];
    Assert.That(KodakDecompressors.DecodePacked12(data, 8, 2, 2), Is.EqualTo(new ushort[] { 0x123, 0x456, 0xABC, 0xDEF }));
  }

  [Test]
  [Category("Unit")]
  public void KodakJpegCells_SpreadGreensAndSumRedBluePairs() {
    // One JPEG row of two RGB pixels becomes a 2x2 GRBG cell.
    byte[] rgb = [10, 20, 30, 11, 21, 31];
    Assert.That(KodakDecompressors.FromKodakJpeg(rgb, 2, 2), Is.EqualTo(new ushort[] { 40, 21, 61, 42 }));
  }

  /// <summary>A minimal DCR: a Kodak Make, a CFA directory coded 65000 and a Kodak IFD with a linear table.</summary>
  private static byte[] _SyntheticDcr(byte[] strip, int width, int height) {
    var builder = new RawTiffBuilder(littleEndian: false);
    var kodak = new RawTiffBuilder.Ifd().Set(0x090d, Enumerable.Range(0, 1024).Select(i => (ushort)(i * 2)).ToArray());
    builder.Add()
      .Set(271, "Kodak")
      .Set(272, "DCS Pro 14N")
      .Set(0x8290, new RawTiffBuilder.SubDirectory(kodak))
      .Set(330, new RawTiffBuilder.SubDirectory(new RawTiffBuilder.Ifd()
        .Set(254, new uint[] { 0 })
        .Set(256, new ushort[] { (ushort)width })
        .Set(257, new ushort[] { (ushort)height })
        .Set(258, new ushort[] { 12 })
        .Set(259, new ushort[] { 65000 })
        .Set(262, new ushort[] { 32803 })
        .Set(273, new RawTiffBuilder.Blob(strip))
        .Set(279, new uint[] { (uint)strip.Length })
        .Set(33421, new ushort[] { 2, 2 })
        .Set(33422, new byte[] { 1, 0, 2, 1 })));
    return builder.Build();
  }

  [Test]
  [Category("Unit")]
  public void SyntheticDcr_IsClaimedAndDecodedThroughTheCurve() {
    var file = _SyntheticDcr(_Block65000, 4, 1);
    Assert.That(KodakSensorDecoder.Claims(file), Is.True);
    var sensor = CameraRawReader.ReadSensor(file);
    Assert.That((sensor.Width, sensor.Height), Is.EqualTo((4, 1)));
    Assert.That(sensor.Samples, Is.EqualTo(new ushort[] { 10, 6, 14, 4 }));
    Assert.That(sensor.CfaPattern, Is.EqualTo(new byte[] { 1, 0, 2, 1 }));
    // A 1024-entry table extended by its last value: LibRaw's maximum is curve[0xfff].
    Assert.That(sensor.WhiteLevel, Is.EqualTo(2046));
    Assert.That(sensor.Codec, Is.EqualTo("Kodak 65000"));
  }

  [Test]
  [Category("Unit")]
  public void SyntheticDcr_WithAbsurdGeometry_IsRefusedBeforeDecoding() {
    var file = _SyntheticDcr(_Block65000, 60000, 60000);
    Assert.Throws<InvalidDataException>(() => KodakSensorDecoder.Decode(file));
  }

  [Test]
  [Category("Unit")]
  public void NonKodakTiff_IsNotClaimed() {
    var builder = new RawTiffBuilder();
    builder.Add().Set(271, "Canon").Set(256, new ushort[] { 4 }).Set(257, new ushort[] { 4 });
    Assert.That(KodakSensorDecoder.Claims(builder.Build()), Is.False);
    Assert.That(KodakSensorDecoder.Claims([0xff, 0xd8, 0xff, 0xe0, 0, 0, 0, 0, 0, 0]), Is.False);
  }

  [Test]
  [Category("Conformance")]
  public void RealKodakCorpus_MatchesLibRaw() {
    var paths = LibRawOracle.CorpusFiles(".dcr", ".kdc", ".tif", ".dcs")
      .Where(path => KodakSensorDecoder.Claims(File.ReadAllBytes(path))).ToArray();
    if (paths.Length == 0)
      Assert.Ignore("No Kodak raw files in CAMERA_RAW_CORPUS.");

    var compared = 0;
    var failures = new System.Collections.Generic.List<string>();
    foreach (var path in paths) {
      var sensor = CameraRawReader.ReadSensor(File.ReadAllBytes(path));
      if (sensor.Channels != 1)
        continue;
      var oracle = LibRawOracle.UnprocessedFile(path);
      if (oracle == null)
        continue;
      if (LibRawOracle.FirstDifference(sensor, oracle.Value) is { } difference)
        failures.Add($"{Path.GetFileName(path)} ({sensor.Codec}): {difference}");
      TestContext.Out.WriteLine($"compared {Path.GetFileName(path)}");
      ++compared;
    }

    Assert.That(failures, Is.Empty);
    if (compared == 0)
      Assert.Inconclusive("LibRaw decoded none of the Kodak files.");
  }
}
