using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.CameraRaw.Tests;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.SonyArq.Tests;

[TestFixture]
public sealed class SonyArqTests {

  private const int _W = 6;
  private const int _H = 4;

  private static ushort _Sample(int i) => (ushort)(512 + i * 97 % 15000);

  /// <summary>An ARQ-shaped TIFF: IFD0 with Make/Model, the composite in a SubIFD.</summary>
  private static byte[] _Arq(bool littleEndian = true, int width = _W, int height = _H, uint? byteCount = null, string make = "SONY", ushort samplesPerPixel = 4) {
    // Declared sizes beyond the fixture's own only change the tags; the strip stays small.
    var strip = new byte[Math.Min(width * (long)height, _W * _H) * 8];
    for (var i = 0; i < strip.Length / 2; ++i)
      if (littleEndian)
        BinaryPrimitives.WriteUInt16LittleEndian(strip.AsSpan(i * 2), _Sample(i));
      else
        BinaryPrimitives.WriteUInt16BigEndian(strip.AsSpan(i * 2), _Sample(i));

    var raw = new RawTiffBuilder.Ifd()
      .Set(254, new uint[] { 0 })
      .Set(256, new uint[] { (uint)width })
      .Set(257, new uint[] { (uint)height })
      .Set(258, new ushort[] { 14, 14, 14, 14 })
      .Set(259, new ushort[] { 1 })
      .Set(262, new ushort[] { 32892 })
      .Set(273, new RawTiffBuilder.Blob(strip))
      .Set(277, new ushort[] { samplesPerPixel })
      .Set(278, new uint[] { (uint)height })
      .Set(279, new uint[] { byteCount ?? (uint)strip.Length })
      .Set(0x7310, new ushort[] { 512, 510, 511, 513 })
      .Set(0x7313, new ushort[] { 2400, 1024, 1024, 1600 })
      .Set(50717, new ushort[] { 16383 })
      .Set(50719, new ushort[] { 1, 1 })
      .Set(50720, new ushort[] { 4, 2 });

    var builder = new RawTiffBuilder(littleEndian);
    builder.Add()
      .Set(271, make)
      .Set(272, "ILCE-7RM3")
      .Set(330, new RawTiffBuilder.SubDirectory(raw));
    return builder.Build();
  }

  [TestCase(true)]
  [TestCase(false)]
  [Category("Unit")]
  public void Reads_SamplesAndMetadata(bool littleEndian) {
    var data = _Arq(littleEndian);
    Assert.That(SonyArqFile.MatchesSignature(data), Is.True);
    var file = SonyArqFile.FromSpan(data);
    var sensor = file.Sensor;
    Assert.Multiple(() => {
      Assert.That(file.Make, Is.EqualTo("SONY"));
      Assert.That(file.Model, Is.EqualTo("ILCE-7RM3"));
      Assert.That((sensor.Width, sensor.Height, sensor.Channels, sensor.BitsPerSample), Is.EqualTo((_W, _H, 4, 14)));
      Assert.That(sensor.Samples, Is.EqualTo(Enumerable.Range(0, _W * _H * 4).Select(_Sample).ToArray()));
      Assert.That(sensor.BlackLevels, Is.EqualTo(new[] { 512, 510, 511, 513 }));
      Assert.That(sensor.WhiteLevel, Is.EqualTo(16383));
      Assert.That(sensor.WhiteBalance, Is.EqualTo(new[] { 2400 / 1024f, 1f, 1600 / 1024f }));
      Assert.That(file.WhiteBalanceLevels, Is.EqualTo(new[] { 2400, 1024, 1024, 1600 }));
      Assert.That((file.Width, file.Height), Is.EqualTo((4, 2)));
    });
  }

  [Test]
  [Category("Unit")]
  public void ToRawImage_IsCroppedRgb() {
    var image = SonyArqFile.ToRawImage(SonyArqFile.FromSpan(_Arq()));
    Assert.That((image.Width, image.Height, image.Format), Is.EqualTo((4, 2, PixelFormat.Rgb24)));
    var info = SonyArqFile.ReadImageInfo(_Arq());
    Assert.That((info!.Value.Width, info.Value.Height), Is.EqualTo((4, 2)));
  }

  [Test]
  [Category("Unit")]
  public void Detection_PrefersArqOverTiff() {
    Assert.That(FormatRegistry.DetectFromBytes(_Arq()), Is.EqualTo(ImageFormat.SonyArq));
  }

  [Test]
  [Category("Unit")]
  public void NotClaimed_OtherMakeOrMosaic() {
    Assert.Multiple(() => {
      Assert.That(SonyArqFile.MatchesSignature(_Arq(make: "Canon")), Is.Null);
      Assert.That(SonyArqFile.MatchesSignature(_Arq(samplesPerPixel: 1)), Is.Null);
      Assert.Throws<InvalidDataException>(() => SonyArqFile.FromSpan(_Arq(make: "Canon")));
      Assert.Throws<InvalidDataException>(() => SonyArqFile.FromSpan(new byte[64]));
    });
  }

  [Test]
  [Category("Unit")]
  public void Refuses_TruncatedAndAbsurd() {
    var data = _Arq();
    var strip = (int)FileFormat.Dng.DngDirectory.ReadAll(data).Single(d => d.Has(273) && d.UInt(277) == 4).UInt(273);
    Assert.Throws<InvalidDataException>(() => SonyArqFile.FromSpan(data[..(strip + _W * _H * 8 - 2)]));

    // 30000 x 8000 x 8 bytes would be 1.8 GiB; refused before any allocation.
    var huge = _Arq(width: 30000, height: 8000, byteCount: 30000u * 8000 * 8);
    Assert.Throws<InvalidDataException>(() => SonyArqFile.FromSpan(huge));
  }

  /// <summary>
  /// A real ILCE-7RM3 4-shot composite (not redistributable; read from ARQ_SAMPLES): the samples in
  /// disk order hash to what LibRaw 0.22.3 reads with its R/G channel swap disabled, and the header
  /// matches LibRaw and ExifTool (8000x5320, black 512, crop 8,8 7952x5304).
  /// </summary>
  [Test]
  [Category("Conformance")]
  public void RealFile_MatchesLibRaw() {
    var folder = Environment.GetEnvironmentVariable("ARQ_SAMPLES");
    var path = folder == null ? null : Directory.EnumerateFiles(folder, "*.ARQ", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).FirstOrDefault();
    if (path == null)
      Assert.Ignore("Set ARQ_SAMPLES to a folder holding a Sony ARQ file.");

    var data = File.ReadAllBytes(path!);
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.SonyArq));
    var file = SonyArqFile.FromSpan(data);
    var sensor = file.Sensor;
    var bytes = new byte[sensor.Samples.Length * 2];
    for (var i = 0; i < sensor.Samples.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), sensor.Samples[i]);

    Assert.Multiple(() => {
      Assert.That((sensor.Width, sensor.Height), Is.EqualTo((8000, 5320)));
      Assert.That(sensor.BlackLevels.Max(), Is.EqualTo(512));
      Assert.That(sensor.Crop, Is.EqualTo((8, 8, 7952, 5304)));
      Assert.That(Convert.ToHexStringLower(SHA256.HashData(bytes)), Is.EqualTo("f8a2202b65add7264220d7d16a8c31f474230b117f928da97677e248ba8ad9e1"));
    });
  }
}
