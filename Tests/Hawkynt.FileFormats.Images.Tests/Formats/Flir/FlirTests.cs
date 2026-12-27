using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Flir.Tests;

[TestFixture]
[Category("Unit")]
public sealed class FlirTests {

  // ------------------------------------------------------------------------------------------------
  // Builders: an FFF frame with chosen records, a JPEG carrying FFF parts, an FPF file.
  // ------------------------------------------------------------------------------------------------

  private static byte[] _RawRecord(int width, int height, ushort[] counts, bool littleSamples = true) {
    var record = new byte[32 + counts.Length * 2];
    if (littleSamples) {
      BinaryPrimitives.WriteUInt16LittleEndian(record, 2);
      BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(2), (ushort)width);
      BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), (ushort)height);
    } else {
      BinaryPrimitives.WriteUInt16BigEndian(record, 2);
      BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(2), (ushort)width);
      BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(4), (ushort)height);
    }
    for (var i = 0; i < counts.Length; ++i)
      if (littleSamples) BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(32 + 2 * i), counts[i]);
      else BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(32 + 2 * i), counts[i]);
    return record;
  }

  private static byte[] _CameraInfo(float r1 = 21106.77f, float b = 1501f, float f = 1f, int o = -7340, float r2 = 0.012545258f) {
    var record = new byte[0x320];
    BinaryPrimitives.WriteUInt16LittleEndian(record, 2);
    void F(int at, float value) => BinaryPrimitives.WriteSingleLittleEndian(record.AsSpan(at), value);
    F(0x20, 0.95f); F(0x24, 1f); F(0x28, 293.15f); F(0x2C, 293.15f); F(0x30, 293.15f); F(0x34, 1f); F(0x3C, 0.5f);
    F(0x58, r1); F(0x5C, b); F(0x60, f);
    F(0x70, 0.006569f); F(0x74, 0.01262f); F(0x78, -0.002276f); F(0x7C, -0.00667f); F(0x80, 1.9f);
    "TEST CAMERA\0"u8.CopyTo(record.AsSpan(0xD4));
    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(0x308), o);
    F(0x30C, r2);
    return record;
  }

  private static byte[] _Fff(bool big, params (int Type, int Subtype, byte[] Data)[] records) {
    var directory = 0x40;
    var dataStart = directory + records.Length * 32 + 32; // plus one empty entry
    var size = dataStart + records.Sum(r => r.Data.Length);
    var file = new byte[size];
    "FFF\0"u8.CopyTo(file);
    "UnitTest\0"u8.CopyTo(file.AsSpan(4));
    void U32(int at, uint v) { if (big) BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(at), v); else BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), v); }
    void U16(int at, int v) { if (big) BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(at), (ushort)v); else BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), (ushort)v); }
    U32(0x14, 100);
    U32(0x18, (uint)directory);
    U32(0x1C, (uint)records.Length + 1);
    var at = dataStart;
    for (var i = 0; i < records.Length; ++i) {
      var entry = directory + 32 + 32 * i; // entry 0 is left empty
      U16(entry, records[i].Type);
      U16(entry + 2, records[i].Subtype);
      U32(entry + 4, 0x64);
      U32(entry + 8, 1);
      U32(entry + 12, (uint)at);
      U32(entry + 16, (uint)records[i].Data.Length);
      records[i].Data.CopyTo(file, at);
      at += records[i].Data.Length;
    }
    return file;
  }

  private static byte[] _Jpeg(byte[] fff, int parts, IEnumerable<int> order, Func<int, int>? lastOf = null) {
    var picture = FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, ImageFormat.Jpeg)!;
    var chunk = (fff.Length + parts - 1) / parts;
    var segments = new List<byte>();
    foreach (var part in order) {
      var payload = fff.Skip(part * chunk).Take(chunk).ToArray();
      var length = 2 + 8 + payload.Length;
      segments.AddRange([0xFF, 0xE1, (byte)(length >> 8), (byte)length]);
      segments.AddRange("FLIR\0"u8.ToArray());
      segments.AddRange([0x01, (byte)part, (byte)(lastOf?.Invoke(part) ?? parts - 1)]);
      segments.AddRange(payload);
    }
    return [.. picture[..2], .. segments, .. picture[2..]];
  }

  private static readonly ushort[] _Counts = [17000, 17100, 17200, 17300, 17400, 17500];

  // ------------------------------------------------------------------------------------------------

  [Test]
  [TestCase(false)]
  [TestCase(true)]
  public void Fff_EitherDirectoryByteOrder_GivesTheCountsAndKeepsUnknownRecords(bool big) {
    var unknown = new byte[] { 9, 8, 7, 6, 5 };
    var file = FlirReader.FromBytes(_Fff(big, (0x20, 1, _CameraInfo()), (1, 2, _RawRecord(3, 2, _Counts)), (0x7F, 1, unknown)));
    var frame = file.Frames.Single();
    Assert.Multiple(() => {
      Assert.That((frame.Width, frame.Height), Is.EqualTo((3, 2)));
      Assert.That(frame.Counts, Is.EqualTo(_Counts));
      Assert.That(frame.BigEndianDirectory, Is.EqualTo(big));
      Assert.That(frame.Creator, Is.EqualTo("UnitTest"));
      Assert.That(frame.Records.Select(r => r.Type), Is.EqualTo(new[] { 0x20, 1, 0x7F }));
      Assert.That(frame.Records.Single(r => r.Type == 0x7F).Data, Is.EqualTo(unknown));
      Assert.That(frame.CameraInfo!.CameraModel, Is.EqualTo("TEST CAMERA"));
    });
  }

  [Test]
  public void RawRecordInBigEndianOrder_IsReadInItsOwnOrder() {
    var frame = FlirReader.FromBytes(_Fff(false, (1, 1, _RawRecord(3, 2, _Counts, littleSamples: false)))).Frames[0];
    Assert.That(frame.Counts, Is.EqualTo(_Counts));
  }

  [Test]
  public void PngStoredCounts_AreByteSwappedAsFlirWritesThem() {
    var swapped = new byte[_Counts.Length * 2];
    for (var i = 0; i < _Counts.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(swapped.AsSpan(2 * i), _Counts[i]);
    var png = FormatRegistry.Write(new RawImage { Width = 3, Height = 2, Format = PixelFormat.Gray16, PixelData = swapped }, ImageFormat.Png)!;
    var record = _RawRecord(3, 2, [])[..32].Concat(png).ToArray();
    var frame = FlirReader.FromBytes(_Fff(true, (1, 3, record))).Frames[0];
    Assert.Multiple(() => {
      Assert.That(frame.Encoding, Is.EqualTo(FlirRawEncoding.Png));
      Assert.That(frame.Counts, Is.EqualTo(_Counts));
    });
  }

  [Test]
  public void JpegLsStoredCounts_AreDecoded() {
    var pixels = new byte[_Counts.Length * 2];
    for (var i = 0; i < _Counts.Length; ++i)
      BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(2 * i), _Counts[i]);
    var jls = JpegLs.JpegLsWriter.ToBytes(new JpegLs.JpegLsFile { Width = 3, Height = 2, BitsPerSample = 16, ComponentCount = 1, PixelData = pixels });
    var record = _RawRecord(3, 2, [])[..32].Concat(jls).ToArray();
    var frame = FlirReader.FromBytes(_Fff(false, (1, 4, record))).Frames[0];
    Assert.Multiple(() => {
      Assert.That(frame.Encoding, Is.EqualTo(FlirRawEncoding.JpegLs));
      Assert.That(frame.Counts, Is.EqualTo(_Counts));
    });
  }

  [Test]
  public void Sequence_ExposesEveryFrameInOrderWithItsPreviewAfterIt() {
    var preview = FormatRegistry.Write(new RawImage { Width = 4, Height = 4, Format = PixelFormat.Rgb24, PixelData = new byte[48] }, ImageFormat.Jpeg)!;
    var embedded = new byte[32].Concat(preview).ToArray();
    BinaryPrimitives.WriteUInt16LittleEndian(embedded, 3);
    var first = _Fff(false, (1, 2, _RawRecord(3, 2, _Counts)), (0x0E, 5, embedded));
    var second = _Fff(true, (1, 2, _RawRecord(3, 2, _Counts.Reverse().ToArray())));
    var file = FlirReader.FromBytes([.. first, .. second]);
    Assert.Multiple(() => {
      Assert.That(file.Frames.Select(f => f.Counts[0]), Is.EqualTo(new ushort[] { 17000, 17500 }));
      Assert.That(FlirFile.ImageCount(file), Is.EqualTo(3));
      Assert.That(FlirFile.ToRawImage(file, 0).Format, Is.EqualTo(PixelFormat.Gray16));
      Assert.That(FlirFile.ToRawImage(file, 1).Width, Is.EqualTo(4));
      Assert.That(FlirFile.ToRawImage(file, 2).Format, Is.EqualTo(PixelFormat.Gray16));
      Assert.That(FlirFile.ReadImageInfo([.. first, .. second])?.FrameCount, Is.EqualTo(2));
    });
  }

  [Test]
  public void Counts_AreSixteenBitGreyUnscaled() {
    var image = FlirFile.ToRawImage(FlirReader.FromBytes(_Fff(false, (1, 2, _RawRecord(3, 2, _Counts)))));
    Assert.That(image.PixelData[..2], Is.EqualTo(new byte[] { 17000 >> 8, 17000 & 0xFF }));
  }

  [Test]
  public void RadiometricJpeg_JoinsItsPartsInPartOrder() {
    var fff = _Fff(true, (0x20, 1, _CameraInfo()), (1, 2, _RawRecord(3, 2, _Counts)));
    var jpeg = _Jpeg(fff, 3, [2, 0, 1]);
    var file = FlirReader.FromBytes(jpeg);
    Assert.Multiple(() => {
      Assert.That(file.Container, Is.EqualTo(FlirContainer.RadiometricJpeg));
      Assert.That(file.Frames[0].Counts, Is.EqualTo(_Counts));
      Assert.That(FlirReader.IsRadiometricJpeg(jpeg), Is.True);
      Assert.That(FormatRegistry.DetectFromBytes(jpeg), Is.EqualTo(ImageFormat.Jpeg), "the photo stays a JPEG for the registry");
      Assert.That(FlirFile.ImageCount(file), Is.EqualTo(2));
      Assert.That(FlirFile.ToRawImage(file, 1).Width, Is.EqualTo(8));
    });
  }

  [Test]
  public void RadiometricJpeg_WithMissingDuplicateOrInconsistentParts_IsRefused() {
    var fff = _Fff(true, (1, 2, _RawRecord(3, 2, _Counts)));
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => FlirReader.FromBytes(_Jpeg(fff, 3, [0, 2])));
      Assert.Throws<InvalidDataException>(() => FlirReader.FromBytes(_Jpeg(fff, 3, [0, 1, 1, 2])));
      Assert.Throws<InvalidDataException>(() => FlirReader.FromBytes(_Jpeg(fff, 3, [0, 1, 2], part => part == 1 ? 5 : 2)));
    });
  }

  [Test]
  public void BrokenFrames_AreRefusedNotGuessed() {
    var good = _Fff(false, (1, 2, _RawRecord(3, 2, _Counts)));
    var badGeometry = _Fff(false, (1, 2, _RawRecord(0, 2, [])));
    var noRaw = _Fff(false, (0x20, 1, _CameraInfo()));
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => FlirReader.FromBytes(good[..^40]));
      Assert.Throws<InvalidDataException>(() => FlirReader.FromBytes(badGeometry));
      Assert.Throws<InvalidDataException>(() => FlirReader.FromBytes(noRaw));
      var badVersion = good.ToArray();
      BinaryPrimitives.WriteUInt32LittleEndian(badVersion.AsSpan(0x14), 7);
      Assert.Throws<InvalidDataException>(() => FlirReader.FromBytes(badVersion));
      Assert.That(FlirFile.ReadImageInfo(badGeometry), Is.Null);
    });
  }

  [Test]
  public void SharedExtensions_KeepTheirEarlierOwners() {
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromExtension(".seq"), Is.EqualTo(ImageFormat.SeqImage));
      Assert.That(FormatRegistry.DetectFromExtension(".fff"), Is.Not.EqualTo(ImageFormat.Flir));
      Assert.That(FormatRegistry.DetectFromExtension(".csq"), Is.EqualTo(ImageFormat.Flir));
    });
    var path = Path.Combine(Path.GetTempPath(), "flir-" + Guid.NewGuid().ToString("N") + ".seq");
    try {
      File.WriteAllBytes(path, _Fff(false, (1, 2, _RawRecord(3, 2, _Counts))));
      Assert.That(FormatRegistry.DetectFromFile(new FileInfo(path)), Is.EqualTo(ImageFormat.Flir), "a FLIR sequence is known by its header");
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  public void RecordStartingInsideTheTailSlack_IsRefusedAsBrokenData() {
    var good = _Fff(false, (1, 2, _RawRecord(3, 2, _Counts)));
    var entry = 0x40 + 32;
    var past = good.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(past.AsSpan(entry + 12), (uint)good.Length + 3);
    BinaryPrimitives.WriteUInt32LittleEndian(past.AsSpan(entry + 16), 0);
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => FlirReader.FromBytes(past));
      Assert.That(FlirFile.ReadImageInfo(past), Is.Null);
    });
  }

  [Test]
  public void TruncatedPngCounts_AreRefusedAsBrokenData() {
    var swapped = new byte[_Counts.Length * 2];
    var png = FormatRegistry.Write(new RawImage { Width = 3, Height = 2, Format = PixelFormat.Gray16, PixelData = swapped }, ImageFormat.Png)!;
    var record = _RawRecord(3, 2, [])[..32].Concat(png[..(png.Length / 2)]).ToArray();
    Assert.Throws<InvalidDataException>(() => FlirReader.FromBytes(_Fff(true, (1, 3, record))));
  }

  [Test]
  public void RawRecordClaimingAFullSensor_IsRefusedBeforeItIsAllocated() {
    var record = _RawRecord(3, 2, _Counts);
    BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(2), 8000);
    BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), 8000);
    Assert.Throws<InvalidDataException>(() => FlirReader.FromBytes(_Fff(false, (1, 2, record))));
  }

  [Test]
  public void ShortCameraInfo_LeavesTheCountsReadableWithoutCalibration() {
    var frame = FlirReader.FromBytes(_Fff(false, (0x20, 1, _CameraInfo()[..0x100]), (1, 2, _RawRecord(3, 2, _Counts)))).Frames[0];
    Assert.Multiple(() => {
      Assert.That(frame.Counts, Is.EqualTo(_Counts));
      Assert.That(frame.CameraInfo, Is.Null);
    });
  }

  [Test]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Bmp)]
  public void ForeignPictures_AreNotFlir(ImageFormat format) {
    var data = FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, format)!;
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.Not.EqualTo(ImageFormat.Flir));
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.Not.EqualTo(ImageFormat.FlirFpf));
      Assert.Throws<InvalidDataException>(() => FlirReader.FromBytes(data));
    });
  }

  [Test]
  public void MaggiFffFile_StaysMaggi() {
    var maggi = FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, ImageFormat.Fff)!;
    var flir = _Fff(false, (1, 2, _RawRecord(3, 2, _Counts)));
    var folder = Path.Combine(Path.GetTempPath(), "flir-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try {
      File.WriteAllBytes(Path.Combine(folder, "client.fff"), maggi);
      File.WriteAllBytes(Path.Combine(folder, "thermal.fff"), flir);
      Assert.Multiple(() => {
        Assert.That(FormatRegistry.DetectFromFile(new FileInfo(Path.Combine(folder, "client.fff"))), Is.EqualTo(ImageFormat.Fff));
        Assert.That(FormatRegistry.DetectFromFile(new FileInfo(Path.Combine(folder, "thermal.fff"))), Is.EqualTo(ImageFormat.Flir));
      });
    } finally {
      Directory.Delete(folder, recursive: true);
    }
  }

  [Test]
  public void Planck_InvertsTheCalibrationCurve() {
    var info = FlirCameraInfo.FromRecord(_CameraInfo());
    // Forward: count = R1 / (R2 (exp(B / T) - F)) - O, at 300 K.
    var count = info.PlanckR1 / (info.PlanckR2 * (Math.Exp(info.PlanckB / 300.0) - info.PlanckF)) - info.PlanckO;
    Assert.Multiple(() => {
      Assert.That(info.ToKelvin(count), Is.EqualTo(300.0).Within(1e-6));
      // Emissivity 1, no distance, unit window: compensation changes nothing.
      Assert.That(FlirCameraInfo.FromRecord(_PerfectViewing()).ToKelvinCompensated(count), Is.EqualTo(300.0).Within(1e-6));
    });
  }

  private static byte[] _PerfectViewing() {
    var record = _CameraInfo();
    BinaryPrimitives.WriteSingleLittleEndian(record.AsSpan(0x20), 1f);
    BinaryPrimitives.WriteSingleLittleEndian(record.AsSpan(0x24), 0f);
    return record;
  }

  [Test]
  public void WithoutCalibration_NoTemperatureIsInvented() {
    var info = FlirCameraInfo.FromRecord(_CameraInfo(r1: 0, r2: 0));
    var frame = FlirReader.FromBytes(_Fff(false, (1, 2, _RawRecord(3, 2, _Counts)))).Frames[0];
    Assert.Multiple(() => {
      Assert.That(info.HasCalibration, Is.False);
      Assert.That(info.ToKelvin(17000), Is.Null);
      Assert.That(info.ToKelvinCompensated(17000), Is.Null);
      Assert.That(frame.KelvinAt(0, 0), Is.Null);
    });
  }

  // ------------------------------------------------------------------------------------------------
  // FPF
  // ------------------------------------------------------------------------------------------------

  private static byte[] _Fpf(FlirFpfPixelFormat format, double[] values, int width, int height, int offset = FlirFpfFile.HeaderSize) {
    var size = format switch { FlirFpfPixelFormat.UInt16 => 2, FlirFpfPixelFormat.Float64 => 8, _ => 4 };
    var file = new byte[offset + values.Length * size];
    "FPF Public Image Format\0"u8.CopyTo(file);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x20), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x24), (uint)offset);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x28), 0);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x2A), (ushort)format);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x2C), (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x2E), (ushort)height);
    "FPF CAM\0"u8.CopyTo(file.AsSpan(0x78));
    BinaryPrimitives.WriteSingleLittleEndian(file.AsSpan(0x1E0), 0.97f);
    for (var i = 0; i < values.Length; ++i) {
      var at = file.AsSpan(offset + i * size);
      switch (format) {
        case FlirFpfPixelFormat.UInt16: BinaryPrimitives.WriteUInt16LittleEndian(at, (ushort)values[i]); break;
        case FlirFpfPixelFormat.UInt32: BinaryPrimitives.WriteUInt32LittleEndian(at, (uint)values[i]); break;
        case FlirFpfPixelFormat.Float32: BinaryPrimitives.WriteSingleLittleEndian(at, (float)values[i]); break;
        default: BinaryPrimitives.WriteDoubleLittleEndian(at, values[i]); break;
      }
    }
    return file;
  }

  [Test]
  [TestCase(FlirFpfPixelFormat.UInt16, new[] { 1.0, 2, 65535 }, PixelFormat.Gray16)]
  [TestCase(FlirFpfPixelFormat.UInt32, new[] { 1.0, 70000, 4000000000 }, PixelFormat.GrayF32)]
  [TestCase(FlirFpfPixelFormat.Float32, new[] { 21.5, -3.25, 100.125 }, PixelFormat.GrayF32)]
  [TestCase(FlirFpfPixelFormat.Float64, new[] { 21.123456789012, -3.25, 1e-9 }, PixelFormat.GrayF32)]
  public void Fpf_KeepsEveryStoredValueAndProjectsTheImage(FlirFpfPixelFormat format, double[] values, PixelFormat projected) {
    var bytes = _Fpf(format, values, 3, 1);
    var file = FlirFpfFile.FromSpan(bytes);
    var image = FlirFpfFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.FlirFpf));
      Assert.That(file.Values, Is.EqualTo(values));
      Assert.That((file.Width, file.Height, file.PixelFormat, file.CameraModel), Is.EqualTo((3, 1, format, "FPF CAM")));
      Assert.That(file.Emissivity, Is.EqualTo(0.97f));
      Assert.That((image.Width, image.Height, image.Format), Is.EqualTo((3, 1, projected)));
      Assert.That((FlirFpfFile.ReadImageInfo(bytes)?.Width, FlirFpfFile.ReadImageInfo(bytes)?.Height), Is.EqualTo(((int?)3, (int?)1)));
    });
  }

  [Test]
  public void Fpf_HeaderLengthComesFromTheImageDataOffset() {
    var file = FlirFpfFile.FromSpan(_Fpf(FlirFpfPixelFormat.UInt16, [7, 8], 2, 1, offset: 1024));
    Assert.That((file.Values, file.Header.Length), Is.EqualTo((new double[] { 7, 8 }, 1024)));
  }

  [Test]
  public void Fpf_BrokenHeadersAreRefused() {
    var good = _Fpf(FlirFpfPixelFormat.Float32, [1, 2, 3], 3, 1);
    var badFormat = good.ToArray();
    BinaryPrimitives.WriteUInt16LittleEndian(badFormat.AsSpan(0x2A), 9);
    var badSize = good.ToArray();
    BinaryPrimitives.WriteUInt16LittleEndian(badSize.AsSpan(0x2C), 0);
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => FlirFpfFile.FromSpan(good[..^1]));
      Assert.Throws<InvalidDataException>(() => FlirFpfFile.FromSpan(good[..100]));
      Assert.Throws<InvalidDataException>(() => FlirFpfFile.FromSpan(badFormat));
      Assert.Throws<InvalidDataException>(() => FlirFpfFile.FromSpan(badSize));
      Assert.That(FlirFpfFile.ReadImageInfo(badSize), Is.Null);
    });
  }
}
