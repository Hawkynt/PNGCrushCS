using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.CameraRaw.Tests;

[TestFixture]
public sealed class PhaseOneSensorTests {
  private const int _Base = 8;
  private const int _Width = 10;
  private const int _Height = 2;
  private static readonly ushort[] _Stored = [100, 200, 101, 199, 100, 200, 102, 202, 400, 500, 301, 401, 300, 400, 302, 402, 303, 403, 600, 700];

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(3)]
  [TestCase(5)]
  [TestCase(6)]
  [TestCase(8)]
  [Category("Unit")]
  public void SensorEncoding_DecodesKnownSamples(int format) {
    var file = Fixture(format);
    var sensor = CameraRawReader.ReadSensor(file);
    Assert.Multiple(() => {
      Assert.That(sensor.Samples, Is.EqualTo(Expected(format)));
      Assert.That(sensor.Crop, Is.EqualTo((1, 0, 9, 2)));
      Assert.That(sensor.BitsPerSample, Is.EqualTo(format is 3 or 5 or 6 ? 14 : 16));
      Assert.That(sensor.BlackLevels, Is.EqualTo(new[] { 64 }));
      Assert.That(sensor.WhiteBalance, Is.EqualTo(new[] { 2f, 1f, 1.5f }));
      Assert.That(FormatRegistry.DetectFromBytes(file), Is.EqualTo(ImageFormat.PhaseOne));
      Assert.That(PhaseOneFile.ReadImageInfo(file), Is.Not.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void Eip_DecodesItsUniqueInnerRaw() {
    var file = Fixture(8);
    var package = Package(file);
    Assert.That(FormatRegistry.DetectFromBytes(package), Is.EqualTo(ImageFormat.PhaseOne));
    Assert.That(CameraRawReader.ReadSensor(package).Samples, Is.EqualTo(CameraRawReader.ReadSensor(file).Samples));
    Assert.That(FormatRegistry.Read(package)!.Width, Is.EqualTo(9));
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(Package(file, true)));
  }

  [Test]
  [Category("Unit")]
  public void PhaseOne_RegistryDoesNotAdvertiseAWriter() {
    var entry = FormatRegistry.GetEntry(ImageFormat.PhaseOne)!;
    Assert.That(entry.SupportsWrite, Is.False);
    Assert.That(entry.AllExtensions, Is.EquivalentTo(new[] { ".iiq", ".cap", ".eip" }));
    Assert.That(PhaseOneFile.MatchesSignature([0xff, 0xd8, 0xff, 0xe0]), Is.False);
    Assert.That(PhaseOneFile.MatchesSignature([0x89, 0x50, 0x4e, 0x47]), Is.False);
    Assert.That(PhaseOneFile.MatchesSignature([0x42, 0x4d, 0, 0]), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void CorruptRaw_IsRefused() {
    var file = Fixture(3);
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(file[..^1]));
    var duplicate = Fixture(3, duplicateRows: true);
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(duplicate));
    Assert.Throws<NotSupportedException>(() => CameraRawReader.ReadSensor(Fixture(99)));
    var oversized = Fixture(3);
    BinaryPrimitives.WriteUInt32LittleEndian(oversized.AsSpan(_Base + 12 + 8 + 12), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(oversized));
  }

  [Test]
  [Category("Unit")]
  public void InvalidDirectoryCountAndMissingRequiredPayload_AreRefused() {
    var count = Fixture(0);
    BinaryPrimitives.WriteUInt32LittleEndian(count.AsSpan(_Base + 12), 8192);
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(count));

    var missing = Fixture(0);
    // Replace the single raw payload tag with an unknown private tag.
    // Locate the raw tag among the directory entries, not in the pixel payload.
    var at = -1;
    var entries = (int)BinaryPrimitives.ReadUInt32LittleEndian(missing.AsSpan(_Base + 12));
    for (var i = 0; i < entries; ++i) {
      var position = _Base + 20 + i * 16;
      if (BinaryPrimitives.ReadUInt32LittleEndian(missing.AsSpan(position)) == 0x10f) {
        at = position;
        break;
      }
    }
    Assert.That(at, Is.GreaterThanOrEqualTo(0));
    BinaryPrimitives.WriteUInt32LittleEndian(missing.AsSpan(at), 0x7fff);
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(missing));

    var empty = Fixture(0);
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(empty[..(_Base + 12 + 8)]));
  }

  /// <summary>
  /// An IQ140 writes Sv2 clusters whose indicator is smaller than the extra bits. The code is zero there,
  /// and LibRaw takes the bias off the predictor as usual.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void Sv2_NegativeShiftWithZeroCode_OnlyTakesTheBiasOff() {
    var samples = new ushort[16];
    PhaseOneDecompressor.Decode(_Sv2NegativeShiftRow(0), samples, 6, true);
    Assert.That(samples.Select(static x => x >> 2), Is.EqualTo(new[] { 1000, 1000, 1000, 1000, 1000, 1000, 1000, 1000, 997, 997, 994, 994, 991, 991, 988, 988 }));
    Assert.Throws<InvalidDataException>(() => PhaseOneDecompressor.Decode(_Sv2NegativeShiftRow(1), new ushort[16], 6, true));
  }

  private static byte[] _Sv2NegativeShiftRow(int code) {
    // Three base bits; a literal cluster; then a cluster with indicator 0 for both channels and one extra bit.
    var bits = "0000000000000011" + "0000000" + "0000000" + "1" + string.Concat(Enumerable.Repeat(Convert.ToString(1000, 2).PadLeft(14, '0'), 8))
      + "0000010" + "0000010" + "000" + string.Concat(Enumerable.Repeat(Convert.ToString(code, 2).PadLeft(4, '0'), 8));
    bits = bits.PadRight((bits.Length + 31) / 32 * 32, '0');
    return Words(Enumerable.Range(0, bits.Length / 32).Select(i => Convert.ToUInt32(bits.Substring(i * 32, 32), 2)).ToArray());
  }

  /// <summary>
  /// Tag 0x402 of every real calibration directory holds a value, not an offset: its length is zero
  /// and the offset slot carries a time stamp, which points far outside the block.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void CalibrationEntryHoldingAValue_IsNotTakenForAnOffset() {
    var file = Fixture(0, calibration: Words([0x49494949, 1, 12, 1, 0, 0x402, 0, 0x4448_7E11]));
    Assert.That(CameraRawReader.ReadSensor(file).Samples, Is.EqualTo(Expected(0)));
  }

  [Test]
  [Category("Unit")]
  public void CalibrationEntryUsedForDevelopment_MustLieInsideItsBlock() {
    var file = Fixture(0, calibration: Words([0x49494949, 1, 12, 1, 0, 0x41a, 16, 0x4448_7E11]));
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(file));
  }

  /// <summary>The active area starts on a red filter, so the margins decide the phase at the sensor's origin.</summary>
  [TestCase(0, 0, new byte[] { 0, 1, 1, 2 })]
  [TestCase(1, 0, new byte[] { 1, 0, 2, 1 })]
  [TestCase(0, 1, new byte[] { 1, 2, 0, 1 })]
  [TestCase(1, 1, new byte[] { 2, 1, 1, 0 })]
  [Category("Unit")]
  public void CfaPhase_FollowsTheActiveArea(int left, int top, byte[] pattern) {
    var file = Fixture(0);
    void Entry(int index, int value) => BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(_Base + 20 + index * 16 + 12), value);
    Entry(2, left);
    Entry(3, top);
    Entry(4, _Width - left);
    Entry(5, _Height - top);
    var sensor = CameraRawReader.ReadSensor(file);
    Assert.That(sensor.CfaPattern, Is.EqualTo(pattern));
    Assert.That(sensor.ColorAt(left, top), Is.Zero);
  }

  /// <summary>Every stored sample of real Phase One captures, against LibRaw's <c>raw_image</c>.</summary>
  [Test]
  [Category("Regression")]
  public void RealFiles_MatchLibRawSampleForSample() {
    var files = LibRawOracle.CorpusFiles(".iiq", ".cap", ".tif").Where(path => PhaseOneFile.MatchesSignature(File.ReadAllBytes(path)) == true).ToArray();
    if (files.Length == 0)
      Assert.Ignore($"set {LibRawOracle.CorpusVariable} to a folder of Phase One files");

    Assert.Multiple(() => {
      foreach (var path in files) {
        var ours = CameraRawReader.ReadSensor(File.ReadAllBytes(path));
        TestContext.Out.WriteLine($"{Path.GetFileName(path)}: {ours.Codec}, {ours.Width}x{ours.Height}");
        if (LibRawOracle.UnprocessedFile(path) is not { } theirs) {
          Assert.Fail($"LibRaw does not decode {path}");
          continue;
        }

        Assert.That(LibRawOracle.FirstDifference(ours, theirs), Is.Null, path);
      }
    });
  }

  // IEEE fixture words are written independently of the reader, with the rows deliberately reversed.
  private static byte[] Fixture(int format, bool duplicateRows = false, byte[]? calibration = null) {
    var tags = new List<(uint Tag, uint Length, uint Value)>();
    var count = calibration == null ? 11 : 12;
    var payload = new List<byte>();
    uint Append(byte[] bytes) {
      var offset = (uint)(12 + 8 + count * 16 + payload.Count);
      payload.AddRange(bytes);
      return offset;
    }
    void Tag(uint tag, uint value) => tags.Add((tag, 4, value));
    void Block(uint tag, byte[] bytes) => tags.Add((tag, (uint)bytes.Length, Append(bytes)));

    Tag(0x108, _Width);
    Tag(0x109, _Height);
    Tag(0x10a, 1);
    Tag(0x10b, 0);
    Tag(0x10c, 9);
    Tag(0x10d, 2);
    Tag(0x10e, (uint)format);
    Tag(0x21d, 64);
    Block(0x107, Words([0x40000000, 0x3f800000, 0x3fc00000]));
    Tag(0x112, 0x56781234);
    if (calibration != null)
      Block(0x110, calibration);

    // Keep a fixed number of directory entries for every encoding.
    byte[] data;
    if (format is 0 or 1 or 2) {
      data = new byte[_Stored.Length * 2];
      for (var i = 0; i < _Stored.Length; i += 2) {
        uint a = _Stored[i], b = _Stored[i + 1];
        if (format != 0) {
          var mask = format == 1 ? 0x5555u : 0x1354u;
          (a, b) = (((a & mask) | (b & ~mask)) ^ 0x1234, ((b & mask) | (a & ~mask)) ^ 0x5678);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), (ushort)a);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2 + 2), (ushort)b);
      }
    } else {
      var row0 = Row(_Stored.AsSpan(0, _Width), format);
      var row1 = Row(_Stored.AsSpan(_Width), format);
      // The table is placed before the raw payload; its offset is written in an extra entry.
      data = [.. row1, .. row0];
      var table = Words([(uint)(duplicateRows ? 0 : row1.Length), 0]);
      // Offset below uses the reserved directory slot: the raw tag follows it.
      tags.Add((0x21c, 8, (uint)(12 + 8 + (count + 1) * 16 + payload.Count)));
      payload.AddRange(table);
      // All previous out-of-line tags move by the extra directory entry.
      for (var i = 0; i < tags.Count; ++i)
        if (tags[i].Tag is 0x107 or 0x110)
          tags[i] = (tags[i].Tag, tags[i].Length, tags[i].Value + 16);
    }

    var rawAt = (uint)(12 + 8 + (tags.Count + 1) * 16 + payload.Count);
    tags.Add((0x10f, (uint)data.Length, rawAt));
    var result = new byte[_Base + rawAt + data.Length];
    "II"u8.CopyTo(result);
    result[2] = 42;
    "IIIICwaR"u8.CopyTo(result.AsSpan(_Base));
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(_Base + 8), 12);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(_Base + 12), (uint)tags.Count);
    for (var i = 0; i < tags.Count; ++i) {
      var (tag, length, value) = tags[i];
      var at = _Base + 20 + i * 16;
      Words([tag, 4, length, value]).CopyTo(result, at);
    }
    payload.CopyTo(result, _Base + 20 + tags.Count * 16);
    data.CopyTo(result, (int)(_Base + rawAt));
    return result;
  }

  private static byte[] Row(ReadOnlySpan<ushort> samples, int format) {
    var bits = new List<int>();
    void Write(uint value, int n) {
      for (var i = n - 1; i >= 0; --i)
        bits.Add((int)(value >> i) & 1);
    }
    if (format == 6) {
      Write(0, 16);
      Write(0, 7); // absolute 14-bit, even predictor
      Write(0, 7); // absolute 14-bit, odd predictor
      Write(1, 1); // no extra bits
      foreach (var sample in samples)
        Write(sample, 14);
    } else {
      Write(0, 5); Write(0, 1); // five zeroes + selector 0 => literal
      Write(0, 5); Write(0, 1);
      foreach (var sample in samples)
        Write(sample, 16);
    }
    while ((bits.Count & 31) != 0)
      bits.Add(0);
    var words = new uint[bits.Count / 32];
    for (var i = 0; i < bits.Count; ++i)
      words[i / 32] = (words[i / 32] << 1) | (uint)bits[i];
    return Words(words);
  }

  private static byte[] Words(uint[] values) {
    var result = new byte[values.Length * 4];
    for (var i = 0; i < values.Length; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(i * 4), values[i]);
    return result;
  }

  private static ushort[] Expected(int format) => _Stored.Select(x => format switch {
    3 or 6 => (ushort)(x << 2),
    5 => (ushort)((x < 256 ? (int)(x * x / 3.969f + 0.5f) : x) << 2),
    _ => x,
  }).ToArray();

  private static byte[] Package(byte[] raw, bool duplicate = false) {
    using var stream = new MemoryStream();
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true)) {
      using (var entry = zip.CreateEntry("nested/capture.iiq").Open())
        entry.Write(raw);
      if (duplicate) {
        using var entry = zip.CreateEntry("other.iiq").Open();
        entry.Write(raw);
      }
    }
    return stream.ToArray();
  }
}
