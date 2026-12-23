using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.CameraRaw.Tests;

[TestFixture]
public sealed class SamsungSensorTests {

  private static byte[] _Bits(string bits, bool words = false) {
    var unit = words ? 32 : 8;
    bits = bits.PadRight((bits.Length + unit - 1) / unit * unit, '0');
    var bytes = Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
    if (words)
      for (var i = 0; i < bytes.Length; i += 4)
        Array.Reverse(bytes, i, 4);
    return bytes;
  }

  private static byte[] _File(int compression, int width, int height, int depth, byte[] payload,
    byte[]? rowOffsets = null, string model = "Fixture", bool littleEndian = true) {
    var builder = new RawTiffBuilder(littleEndian);
    var root = builder.Add();
    root.Set(271, "SAMSUNG").Set(272, model);
    var raw = builder.Add();
    raw.Set(256, new uint[] { (uint)width }).Set(257, new uint[] { (uint)height })
      .Set(258, new ushort[] { (ushort)depth }).Set(259, new ushort[] { (ushort)compression })
      .Set(262, new ushort[] { 32803 }).Set(273, new RawTiffBuilder.Blob(payload))
      .Set(277, new ushort[] { 1 }).Set(278, new uint[] { (uint)height })
      .Set(279, new uint[] { (uint)payload.Length })
      .Set(33421, new ushort[] { 2, 2 }).Set(33422, new byte[] { 1, 0, 2, 1 });
    if (rowOffsets != null)
      raw.Set(40976, new RawTiffBuilder.Blob(rowOffsets));
    return builder.Build();
  }

  [TestCase(32769, 12, false, "Fixture")]
  [TestCase(32770, 12, true, "Fixture")]
  [TestCase(32770, 12, false, "NX200")]
  [TestCase(32770, 14, false, "Fixture")]
  [Category("Unit")]
  public void Uncompressed_PackedSamplesAreNotAPreview(int compression, int bits, bool msb, string model) {
    ushort[] expected = [1, 511, 4095, 123];
    var bytes = new byte[bits / 2];
    for (var i = 0; i < expected.Length; ++i)
      for (var b = 0; b < bits; ++b) {
        var pos = i * bits + b;
        var source = msb ? bits - 1 - b : b;
        if ((expected[i] & (1 << source)) != 0)
          bytes[pos / 8] |= (byte)(1 << (msb ? 7 - pos % 8 : pos % 8));
      }

    var file = _File(compression, 4, 1, bits, bytes, model: model);
    Assert.That(CameraRawReader.ReadSensor(file).Samples, Is.EqualTo(expected));
  }

  [TestCase(12)]
  [TestCase(14)]
  [Category("Unit")]
  public void Uncompressed_WordsKeepTheSensorValues(int bits) {
    var file = _File(32769, 2, 2, bits, [1, 0, 2, 0, 0xFE, 0x0F, 0xFF, 0x0F]);
    Assert.That(CameraRawReader.ReadSensor(file).Samples, Is.EqualTo(new ushort[] { 1, 2, 4094, 4095 }));
  }

  [Test]
  [Category("Unit")]
  public void V0_UsesRowOffsetsAndSwapsOffDiagonalSamples() {
    // All lengths explicitly two bits, even differences +1, odd differences -1.
    var first = _Bits("011111111" + "0010001000100010" + string.Concat(Enumerable.Repeat("01", 8)) + string.Concat(Enumerable.Repeat("11", 8)), true);
    var second = _Bits("011111111" + "0000000000000000", true);
    var offsets = new byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(offsets.AsSpan(4), (uint)first.Length);
    var file = _File(32770, 16, 2, 12, [.. first, .. second], offsets);
    var sensor = CameraRawReader.ReadSensor(file);
    Assert.Multiple(() => {
      Assert.That(sensor.Samples, Is.EqualTo(Enumerable.Range(0, 32).Select(i => (ushort)(i < 16 ? i % 2 == 0 ? 129 : 128 : i % 2 == 0 ? 127 : 128)).ToArray()));
      Assert.That(sensor.Codec, Does.Contain("V0"));
    });
  }

  [Test]
  [Category("Unit")]
  public void V1_UsesJpegSignExtensionAndSameParityPredictors() {
    // Category 1 is 11011; category 0 is 110100.
    var row0 = "110111" + "110111" + "110111" + "110110" + string.Concat(Enumerable.Repeat("110100", 28));
    var flat = string.Concat(Enumerable.Repeat("110100", 32));
    var file = _File(32772, 32, 4, 12, _Bits(row0 + flat + flat + flat));
    var sensor = CameraRawReader.ReadSensor(file);
    var expected = new ushort[128];
    expected[0] = expected[1] = 1;
    for (var i = 2; i < 32; i += 2)
      expected[i] = 2;
    Array.Fill(expected, (ushort)1, 64, 32);
    Assert.That(sensor.Samples, Is.EqualTo(expected));
  }

  private static byte[] _V2(int depth) {
    var header = _Bits(new string('0', 20) + Convert.ToString(depth - 1, 2).PadLeft(4, '0')
      + "00000000" + "0000000000010000" + "0000000000000011" + new string('0', 50)
      + Convert.ToString(1000, 2).PadLeft(14, '0'), true);
    // Scale unchanged, horizontal prediction, skip differences. Third row motion 3.
    byte[] Row(string bits) => [.. _Bits(bits, true), .. new byte[12]];
    return [.. header, .. Row("0011"), .. Row("0011"), .. _Bits("0000111", true)];
  }

  [TestCase(12)]
  [TestCase(14)]
  [Category("Unit")]
  public void V2_UsesHeaderInitialValueAndPreviousRows(int depth) {
    var file = _File(32773, 16, 3, depth, _V2(depth));
    var sensor = CameraRawReader.ReadSensor(file);
    Assert.Multiple(() => {
      Assert.That(sensor.Samples, Is.EqualTo(Enumerable.Repeat((ushort)1000, 48).ToArray()));
      Assert.That(sensor.BitsPerSample, Is.EqualTo(depth));
      Assert.That(sensor.CfaPattern, Is.EqualTo(new byte[] { 1, 0, 2, 1 }));
      Assert.That(sensor.Codec, Does.Contain("V2"));
      Assert.That(FormatRegistry.DetectFromBytes(file), Is.EqualTo(ImageFormat.CameraRaw));
    });
    var info = CameraRawFile.ReadImageInfo(file);
    var image = CameraRawReader.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(info?.Width, Is.EqualTo(image.Width));
      Assert.That(info?.Height, Is.EqualTo(image.Height));
      Assert.That(info?.Compression, Is.EqualTo(sensor.Codec));
      Assert.That(image.Manufacturer, Is.EqualTo(CameraRawManufacturer.Samsung));
      Assert.That(image.PixelData.Length, Is.EqualTo(16 * 3 * 3));
    });
  }

  [Test]
  [Category("Unit")]
  public void MalformedSensorData_IsRefused() {
    var file = _File(32773, 16, 3, 12, _V2(12));
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(file[..^1]));
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(_File(32773, 16, 3, 14, _V2(12))));
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(_File(32769, 60000, 60000, 12, [0])));
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(_File(32770, 16, 2, 12, new byte[16], new byte[8])));
  }

  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Bmp)]
  [Category("Unit")]
  public void ForeignPictures_AreNotSrw(ImageFormat format) {
    var image = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[8 * 8 * 3] };
    var bytes = FormatRegistry.Write(image, format)!;
    Assert.That(CameraRawFile.MatchesSignature(bytes), Is.Not.True);
    Assert.Throws<NotSupportedException>(() => CameraRawReader.ReadSensor(bytes));
  }

  [Test]
  [Explicit("Reads real Samsung SRW files from CAMERA_RAW_CORPUS.")]
  public void Corpus_EverySrwMatchesLibRaw() {
    var files = LibRawOracle.CorpusFiles(".srw").ToList();
    if (files.Count == 0)
      Assert.Inconclusive("Set CAMERA_RAW_CORPUS to the Samsung raw.pixls.us corpus.");
    foreach (var path in files) {
      var theirs = LibRawOracle.UnprocessedFile(path);
      Assert.That(theirs, Is.Not.Null, path);
      var ours = CameraRawReader.ReadSensor(File.ReadAllBytes(path));
      Assert.That(LibRawOracle.FirstDifference(ours, theirs!.Value), Is.Null, path);
    }
  }
}
