using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.HasselbladFff;
using Hawkynt.FileFormats.Images;

namespace FileFormat.CameraRaw.Tests;

[TestFixture]
public sealed class HasselbladFffTests {

  private static RawTiffBuilder.Ifd _Raw(int width, int height, byte[] payload, ushort compression = 1, ushort shots = 1)
    => new RawTiffBuilder.Ifd()
      .Set(256, new uint[] { (uint)width }).Set(257, new uint[] { (uint)height })
      .Set(258, new ushort[] { 16 }).Set(259, new ushort[] { compression })
      .Set(262, new ushort[] { 32803 }).Set(273, new RawTiffBuilder.Blob(payload))
      .Set(277, new ushort[] { shots }).Set(278, new uint[] { (uint)height })
      .Set(279, new uint[] { (uint)payload.Length })
      .Set(33421, new ushort[] { 2, 2 }).Set(33422, new byte[] { 0, 1, 1, 2 });

  private static byte[] _Wrap(RawTiffBuilder.Ifd raw, bool little = true, string make = "Hasselblad") {
    var tiff = new RawTiffBuilder(little);
    tiff.Add().Set(271, make).Set(272, "Test back").Set(330, new RawTiffBuilder.SubDirectory(raw));
    return tiff.Build();
  }

  private static byte[] _Words(ushort[] samples, bool little) {
    var bytes = new byte[samples.Length * 2];
    for (var i = 0; i < samples.Length; ++i)
      if (little)
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), samples[i]);
      else
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2), samples[i]);
    return bytes;
  }

  private static byte[] _Scan(int width, int height, string bits, byte predictor = 8) {
    // SOF3: one component, sixteen-bit, 1x1 sampling.
    byte[] frame = [0xff, 0xd8, 0xff, 0xc3, 0, 11, 16, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 1, 1, 0x11, 0];
    // Canonical categories: 0 -> 0; 1 -> 10; 2 -> 110; 16 -> 1110.
    byte[] table = [0xff, 0xc4, 0, 23, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 16];
    byte[] scan = [0xff, 0xda, 0, 8, 1, 1, 0, predictor, 0, 0];
    bits = bits.PadRight((bits.Length + 31) / 32 * 32, '0');
    var entropy = new byte[bits.Length / 8];
    for (var i = 0; i < bits.Length; i += 32)
      BinaryPrimitives.WriteUInt32LittleEndian(entropy.AsSpan(i / 8), Convert.ToUInt32(bits.Substring(i, 32), 2));
    return [.. frame, .. table, .. scan, .. entropy, 0xff, 0xd9];
  }

  [TestCase(true)]
  [TestCase(false)]
  [Category("Unit")]
  public void UncompressedSubIfd_PreservesSamplesAndHeader(bool little) {
    ushort[] expected = [0, 1, 256, 65535, 32768, 42000];
    var data = _Wrap(_Raw(3, 2, _Words(expected, little)), little);
    var file = HasselbladFffFile.FromSpan(data);
    var sensor = file.ReadSensor(0);
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.HasselbladFff));
      Assert.That(sensor.Samples, Is.EqualTo(expected));
      Assert.That(sensor.CfaPattern, Is.EqualTo(new byte[] { 0, 1, 1, 2 }));
      Assert.That(sensor.BitsPerSample, Is.EqualTo(16));
      Assert.That(HasselbladFffFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(3, 2, 24, "RGB", sensor.Codec)));
      Assert.That(HasselbladFffFile.ToRawImage(file).Width, Is.EqualTo(3));
      Assert.That(FormatRegistry.GetEntry(ImageFormat.HasselbladFff)!.SupportsWrite, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void PairPackedJpeg_CategoriesBeforeDifferencesAndResetAtEachRow() {
    var strip = _Scan(4, 2, "10110101" + "11100" + new string('1', 16) + "00" + "11010011");
    var sensor = HasselbladFffFile.FromSpan(_Wrap(_Raw(4, 2, strip, 7))).ReadSensor(0);
    Assert.That(sensor.Samples, Is.EqualTo(new ushort[] { 32769, 32766, 1, 32766, 32768, 32768, 32766, 32769 }));
  }

  [Test]
  [Category("Unit")]
  public void InterleavedFourShot_ExposesEachStoredCapture() {
    var strip = _Scan(2, 1, new string('0', 8));
    var data = _Wrap(_Raw(2, 1, strip, 7, 4));
    var file = HasselbladFffFile.FromSpan(data);
    Assert.That(HasselbladFffFile.ImageCount(file), Is.EqualTo(4));
    Assert.That(HasselbladFffFile.ReadImageInfo(data)!.Value.FrameCount, Is.EqualTo(4));
    for (var i = 0; i < 4; ++i)
      Assert.That(file.ReadSensor(i).Samples, Is.EqualTo(new ushort[] { 16384, 16384 }));
    Assert.Throws<ArgumentOutOfRangeException>(() => file.ReadSensor(4));
  }

  [Test]
  [Category("Unit")]
  public void MultipleRawDirectories_ExposeEveryPage() {
    var tiff = new RawTiffBuilder();
    tiff.Add().Set(271, "Hasselblad");
    tiff.Chain.Add(_Raw(1, 1, _Words([5], true)));
    tiff.Chain.Add(_Raw(1, 1, _Words([42], true)));
    var file = HasselbladFffFile.FromSpan(tiff.Build());
    Assert.That(HasselbladFffFile.ImageCount(file), Is.EqualTo(2));
    Assert.That(file.ReadSensor(1).Samples, Is.EqualTo(new ushort[] { 42 }));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void Ixpress_PrivateGeometryAndPayload(bool rgb) {
    var geometry = new byte[246];
    BinaryPrimitives.WriteUInt32LittleEndian(geometry.AsSpan(40), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(geometry.AsSpan(44), 2);
    ushort[] samples = rgb ? [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12] : [1, 2, 3, 4];
    var tiff = new RawTiffBuilder();
    tiff.Add().Set(271, "Imacon").Set(46274, geometry).Set(46275, _Words(samples, true));
    var sensor = HasselbladFffFile.FromSpan(tiff.Build()).ReadSensor(0);
    Assert.That(sensor.Channels, Is.EqualTo(rgb ? 3 : 1));
    Assert.That(sensor.Samples, Is.EqualTo(samples));
  }

  [Test]
  [Category("Unit")]
  public void UnrelatedFormatsAreNotClaimed() {
    var maggi = new byte[FileFormat.Fff.FffFile.SignatureOffset + FileFormat.Fff.FffFile.SignatureSize];
    FileFormat.Fff.FffFile.Magic.CopyTo(maggi.AsSpan(FileFormat.Fff.FffFile.SignatureOffset));
    Assert.That(FormatRegistry.DetectFromBytes(maggi), Is.EqualTo(ImageFormat.Fff));
    Assert.Throws<InvalidDataException>(() => HasselbladFffFile.FromSpan(maggi));
    var picture = new RawImage { Width = 2, Height = 2, Format = PixelFormat.Rgb24, PixelData = new byte[12] };
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp, ImageFormat.Tiff }) {
      var data = FormatRegistry.Write(picture, format)!;
      Assert.That(HasselbladFffFile.MatchesSignature(data), Is.Not.True, format.ToString());
      Assert.Throws<InvalidDataException>(() => HasselbladFffFile.FromSpan(data), format.ToString());
    }
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndOversizedDataAreRefused() {
    var data = _Wrap(_Raw(2, 2, _Words([1, 2, 3, 4], true)));
    Assert.Throws<InvalidDataException>(() => HasselbladFffFile.FromSpan(data[..^1]));
    Assert.Throws<InvalidDataException>(() => HasselbladFffFile.FromSpan(_Wrap(_Raw(int.MaxValue, 2, [0, 0]))));
    var strip = _Scan(4, 2, new string('1', 32));
    Assert.Throws<InvalidDataException>(() => HasselbladFffFile.FromSpan(_Wrap(_Raw(4, 2, strip, 7))));
  }

  [Test]
  [Category("Conformance")]
  public void RealFffCfaCorpus_MatchesLibRaw() {
    // 3FR shares the TIFF layout and both sensor codings, so the corpus checks it with the same reader.
    var paths = LibRawOracle.CorpusFiles(".fff", ".3fr").Where(path => HasselbladFffFile.MatchesSignature(File.ReadAllBytes(path)) == true).ToArray();
    if (paths.Length == 0)
      Assert.Ignore("No Hasselblad/Imacon FFF files in CAMERA_RAW_CORPUS.");
    var compared = 0;
    var failures = new List<string>();
    foreach (var path in paths) {
      CameraRawSensor sensor;
      try {
        sensor = HasselbladFffFile.FromSpan(File.ReadAllBytes(path)).ReadSensor(0);
      } catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) {
        failures.Add($"{Path.GetFileName(path)}: {ex.Message}");
        continue;
      }
      if (sensor.Channels != 1)
        continue;
      var oracle = LibRawOracle.UnprocessedFile(path);
      if (oracle == null)
        continue;
      if (LibRawOracle.FirstDifference(sensor, oracle.Value) is { } difference) {
        // LibRaw starts the H4D-60's predictors at 0x8000 plus the Leaf "Rows_data" value it finds in
        // the file's PKTS block, a quirk of its own; RawSpeed and this reader start at 0x8000. Such a
        // file must then agree with RawSpeed sample for sample.
        string? second;
        try {
          second = RawSpeedOracle.Unprocessed(path) is { } rawSpeed ? LibRawOracle.FirstDifference(sensor, rawSpeed) : "RawSpeed did not decode it";
        } catch (IgnoreException) {
          second = "no RawSpeed to ask";
        }
        if (second != null)
          failures.Add($"{Path.GetFileName(path)}: LibRaw {difference}; RawSpeed {second}");
      }
      TestContext.Out.WriteLine($"compared {Path.GetFileName(path)}");
      ++compared;
    }
    Assert.That(failures, Is.Empty);
    if (compared == 0)
      Assert.Inconclusive("LibRaw did not return a CFA sample.");
  }

}
