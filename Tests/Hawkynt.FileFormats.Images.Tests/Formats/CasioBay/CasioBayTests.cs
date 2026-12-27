using System;
using System.IO;
using System.Linq;
using FileFormat.CameraRaw.Tests;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.CasioBay.Tests;

[TestFixture]
public sealed class CasioBayTests {

  // Independent byte vectors: 8-bit; MSB-first 10-bit (123, 2A5, 3FF, 0);
  // MSB-first 12-bit (123, ABC); reversed 24-bit word; big-endian aligned 10-bit.
  private static (byte[] Bytes, ushort[] Samples) _Vector(int bits, bool reversed = false) => (bits, reversed) switch {
    (8, _) => ([0x12, 0x34], [0x12, 0x34]),
    (10, _) => ([0x48, 0xEA, 0x5F, 0xFC, 0x00], [0x123, 0x2A5, 0x3FF, 0]),
    (12, false) => ([0x12, 0x3A, 0xBC], [0x123, 0xABC]),
    (12, true) => ([0xBC, 0x3A, 0x12], [0xABC, 0x123]),
    (16, _) => ([0x48, 0xC0, 0xA9, 0x40], [0x123, 0x2A5]),
    _ => throw new ArgumentOutOfRangeException(nameof(bits)),
  };

  private static byte[] _Fixture(int length, int height, int bits, bool reversed = false) {
    var data = new byte[length];
    var vector = _Vector(bits, reversed).Bytes;
    var stride = length / height;
    vector.CopyTo(data, 0);
    vector.CopyTo(data, stride);
    vector.CopyTo(data, length - stride);
    return data;
  }

  [TestCase(1976352, 1632, 1211, 0, 2, 0, 1, 8, "QV-2000UX", false, false)]
  [TestCase(3217760, 2080, 1547, 0, 0, 10, 1, 8, "QV-3*00EX", false, false)]
  [TestCase(6218368, 2585, 1924, 0, 0, 9, 0, 10, "QV-5700", false, false)]
  [TestCase(7816704, 2867, 2181, 0, 0, 34, 36, 10, "EX-Z60", false, true)]
  [TestCase(2937856, 1621, 1208, 0, 0, 1, 0, 12, "EX-S20", false, false)]
  [TestCase(4948608, 2090, 1578, 0, 0, 32, 34, 12, "EX-S100", false, false)]
  [TestCase(6054400, 2346, 1720, 2, 0, 32, 0, 12, "QV-R41", false, false)]
  [TestCase(7426656, 2568, 1928, 0, 0, 0, 0, 12, "EX-P505", false, false)]
  [TestCase(7530816, 2602, 1929, 0, 0, 22, 0, 12, "QV-R51", false, false)]
  [TestCase(7542528, 2602, 1932, 0, 0, 32, 0, 12, "EX-Z50", false, false)]
  [TestCase(7562048, 2602, 1937, 0, 0, 25, 0, 12, "EX-Z500", false, true)]
  [TestCase(7753344, 2602, 1986, 0, 0, 32, 26, 12, "EX-Z55", false, false)]
  [TestCase(9313536, 2858, 2172, 0, 0, 14, 30, 12, "EX-P600", false, false)]
  [TestCase(10834368, 3114, 2319, 0, 0, 27, 0, 12, "EX-Z750", false, false)]
  [TestCase(10843712, 3114, 2321, 0, 0, 25, 0, 12, "EX-Z75", false, false)]
  [TestCase(10979200, 3114, 2350, 0, 0, 32, 32, 12, "EX-P700", false, false)]
  [TestCase(12310144, 3285, 2498, 0, 0, 6, 30, 12, "EX-Z850", false, false)]
  [TestCase(12489984, 3328, 2502, 0, 0, 47, 35, 12, "EX-Z8", false, false)]
  [TestCase(15499264, 3754, 2752, 0, 0, 82, 0, 12, "EX-Z1050", false, false)]
  [TestCase(18702336, 4096, 3044, 0, 0, 24, 0, 12, "EX-ZR100", true, false)]
  [TestCase(7684000, 2260, 1700, 0, 0, 0, 0, 16, "QV-4000", false, false)]
  [Category("Unit")]
  public void KnownLength_RecoversSamplesAndGeometry(int length, int width, int height, int left, int top,
    int right, int bottom, int bits, string model, bool reversed, bool bggr) {
    var data = _Fixture(length, height, bits, reversed);
    var stride = length / height;
    var bytesPerRow = width * bits / 8;
    if (bytesPerRow < stride)
      data[^1] = 0x0B;
    if (bits == 16)
      data[1] |= 0x3D;

    var file = CasioBayFile.FromSpan(data);
    Assert.That(file.ToBytes().AsSpan().SequenceEqual(data), Is.True, "Native repacking changed the original bytes.");
    var sensor = file.Sensor;
    var samples = _Vector(bits, reversed).Samples;
    Assert.Multiple(() => {
      Assert.That(file.Model, Is.EqualTo(model));
      Assert.That((sensor.Width, sensor.Height), Is.EqualTo((width, height)));
      Assert.That(sensor.Crop, Is.EqualTo((left, top, width - left - right, height - top - bottom)));
      Assert.That(sensor.BitsPerSample, Is.EqualTo(bits == 16 ? 10 : bits));
      Assert.That(sensor.CfaPattern, Is.EqualTo(bggr ? new byte[] { 2, 1, 1, 0 } : new byte[] { 0, 1, 1, 2 }));
      Assert.That(sensor.Samples[..samples.Length], Is.EqualTo(samples));
      Assert.That(sensor.Samples[width..(width + samples.Length)], Is.EqualTo(samples));
      Assert.That(sensor.Samples[((height - 1) * width)..((height - 1) * width + samples.Length)], Is.EqualTo(samples));
      var paddingBits = (8 - (width * bits & 7)) & 7;
      var last = bytesPerRow < stride && paddingBits > 0 ? 0x0B >> paddingBits : 0;
      Assert.That(sensor.Samples[^1], Is.EqualTo(last));
      var info = CasioBayFile.ReadImageInfo(data);
      Assert.That(info, Is.Not.Null);
      Assert.That((info!.Value.Width, info.Value.Height), Is.EqualTo((file.Width, file.Height)));
      Assert.That(info.Value.Compression, Is.EqualTo(sensor.Codec));
    });
  }

  [TestCase(1976352, 1211, 8, false)]
  [TestCase(6218368, 1924, 10, false)]
  [TestCase(2937856, 1208, 12, false)]
  [TestCase(18702336, 3044, 12, true)]
  [TestCase(7684000, 1700, 16, false)]
  [Category("Conformance")]
  public void SyntheticCapture_AgreesWithLibRaw(int length, int height, int bits, bool reversed) {
    var data = _Fixture(length, height, bits, reversed);
    var file = CasioBayFile.FromSpan(data);
    file.Sensor.Samples[^1] = 0xAB;
    var written = file.ToBytes();
    var theirs = LibRawOracle.Unprocessed(written, ".bay");
    if (theirs == null)
      Assert.Inconclusive("LibRaw did not read this synthetic capture.");

    Assert.That(LibRawOracle.FirstDifference(file.Sensor, theirs!.Value), Is.Null);
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(1976351)]
  [TestCase(1976353)]
  [TestCase(18702337)]
  [Category("Unit")]
  public void UnknownLength_IsRefused(int length) {
    var data = new byte[length];
    Assert.That(CasioBayFile.MatchesSignature(data), Is.False);
    Assert.That(CasioBayFile.ReadImageInfo(data), Is.Null);
    Assert.Throws<InvalidDataException>(() => CasioBayFile.FromSpan(data));
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Bmp)]
  [Category("Unit")]
  public void ForeignPicture_AtEvenAKnownLength_IsRefused(ImageFormat format) {
    var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[8 * 8 * 3] };
    var data = FormatRegistry.Write(picture, format)!;
    Array.Resize(ref data, 1976352);
    Assert.That(CasioBayFile.MatchesSignature(data), Is.False);
    Assert.That(CasioBayFile.ReadImageInfo(data), Is.Null);
    Assert.Throws<InvalidDataException>(() => CasioBayFile.FromSpan(data));
  }

  [Test]
  [Category("Unit")]
  public void Registry_DetectsDevelopsAndWritesTheNativeLayout() {
    var data = _Fixture(1976352, 1211, 8);
    var file = CasioBayFile.FromSpan(data);
    Assert.That(FormatRegistry.DetectFromExtension(".bay"), Is.EqualTo(ImageFormat.CasioBay));
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.CasioBay));
    Assert.That(FormatRegistry.SupportedWriteFormats.Select(e => e.Format), Does.Contain(ImageFormat.CasioBay));
    var image = CasioBayFile.ToRawImage(file);
    var encoded = FormatRegistry.Write(image, ImageFormat.CasioBay);
    Assert.That(encoded, Has.Length.EqualTo(data.Length));
    Assert.That(FormatRegistry.DetectFromBytes(encoded!), Is.EqualTo(ImageFormat.CasioBay));
    Assert.Multiple(() => {
      Assert.That((image.Width, image.Height), Is.EqualTo((1632, 1208)));
      Assert.That(image.Format, Is.EqualTo(PixelFormat.Rgb24));
      Assert.That(image.PixelData.Length, Is.EqualTo(1632 * 1208 * 3));
      Assert.That(CasioBayFile.ReadImageInfo(data)!.Value.BitsPerPixel, Is.EqualTo(24));
    });
  }

  [Test]
  [Category("Unit")]
  public void Writer_RefusesUnsupportedGeometryAndSamplePrecision() {
    var image = new RawImage { Width = 1, Height = 1, Format = PixelFormat.Rgb24, PixelData = new byte[3] };
    Assert.Throws<ArgumentOutOfRangeException>(() => CasioBayFile.FromRawImage(image));
    var capture = CasioBayFile.FromSpan(_Fixture(1976352, 1211, 8));
    capture.Sensor.Samples[20] = 256;
    Assert.Throws<InvalidDataException>(() => capture.ToBytes());
  }

  [Test]
  [Category("Unit")]
  public void ExplicitSensorRead_PreservesNativeSamplesThatSpellAnotherFormatsSignature() {
    var capture = CasioBayFile.FromSpan(_Fixture(1976352, 1211, 8));
    capture.Sensor.Samples[0] = 0xFF;
    capture.Sensor.Samples[1] = 0xD8;
    capture.Sensor.Samples[2] = 0xFF;
    var data = capture.ToBytes();
    Assert.That(CasioBayFile.MatchesSignature(data), Is.False);
    var decoded = CasioBayFile.FromSensorBytes(data);
    Assert.That(decoded.Sensor.Samples.AsSpan().SequenceEqual(capture.Sensor.Samples), Is.True);
    Assert.That(decoded.ToBytes().AsSpan().SequenceEqual(data), Is.True);
  }

  [Test]
  [Explicit("Reads real camera files from CAMERA_RAW_CORPUS.")]
  public void Corpus_EveryBayMatchesLibRaw() {
    var files = LibRawOracle.CorpusFiles(".bay").ToArray();
    if (files.Length == 0)
      Assert.Inconclusive("Set CAMERA_RAW_CORPUS to a folder containing real BAY captures.");

    foreach (var path in files) {
      var theirs = LibRawOracle.UnprocessedFile(path);
      Assert.That(theirs, Is.Not.Null, path);
      Assert.That(LibRawOracle.FirstDifference(CasioBayFile.FromSpan(File.ReadAllBytes(path)).Sensor, theirs!.Value), Is.Null, path);
    }
  }
}
