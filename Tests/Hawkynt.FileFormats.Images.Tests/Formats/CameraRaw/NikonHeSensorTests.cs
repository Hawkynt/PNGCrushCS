using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.CameraRaw.Tests;

[TestFixture]
public sealed class NikonHeSensorTests {

  [Test]
  [Category("Unit")]
  [TestCase(1, false, false, false)]
  [TestCase(3, false, false, false)]
  [TestCase(1, true, true, true)]
  [TestCase(3, true, false, true)]
  public void GivenConstantLuma_WhenDecoded_ThenEveryCfaSampleIsRecovered(int progression, bool negative, bool separateSigns, bool uniform) {
    var bytes = _Nef(_Stream(progression, negative, separateSigns, uniform));
    var sensor = CameraRawReader.ReadSensor(bytes);
    Assert.Multiple(() => {
      Assert.That((sensor.Width, sensor.Height, sensor.BitsPerSample), Is.EqualTo((8, 8, 14)));
      Assert.That(sensor.Samples, Is.EqualTo(Enumerable.Repeat((ushort)(negative ? 8190 : 8194), 64).ToArray()));
      Assert.That(sensor.CfaPattern, Is.EqualTo(new byte[] { 0, 1, 1, 2 }));
      Assert.That(sensor.BlackLevels, Is.EqualTo(new[] { 64 }));
      Assert.That(sensor.Codec, Does.Contain("HE"));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenNikonHe_WhenOpened_ThenTheSensorAndInfoAgree() {
    var bytes = _Nef(_Stream(1, false, false, false));
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.CameraRaw));
    var file = CameraRawReader.FromBytes(bytes);
    var info = CameraRawFile.ReadImageInfo(bytes);
    Assert.Multiple(() => {
      Assert.That(file.Sensor, Is.Not.Null);
      Assert.That(file.Manufacturer, Is.EqualTo(CameraRawManufacturer.Nikon));
      Assert.That(file.Model, Is.EqualTo("NIKON Z 9"));
      Assert.That(info?.Width, Is.EqualTo(file.Width));
      Assert.That(info?.Height, Is.EqualTo(file.Height));
      Assert.That(info?.Compression, Is.EqualTo(file.Sensor!.Codec));
      Assert.That(file.PixelData, Has.Length.EqualTo(8 * 8 * 3));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedStrip_WhenDecoded_ThenItIsRefused() {
    var bytes = _Nef(_Stream(1, false, false, false));
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(bytes[..^8]));
    var info = CameraRawFile.ReadImageInfo(bytes[..^8]);
    Assert.That(info?.Width, Is.EqualTo(8), "the codec header is complete");
  }

  [Test]
  [Category("Unit")]
  public void GivenImpossibleGeometry_WhenDecoded_ThenItIsRefused() {
    var bytes = _Nef(_Stream(1, false, false, false));
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(18), 60000);
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(bytes));
  }

  [Test]
  [Category("Unit")]
  public void GivenUnknownProgression_WhenDecoded_ThenItIsRefusedByName() {
    var bytes = _Nef(_Stream(2, false, false, false));
    var ex = Assert.Throws<NotSupportedException>(() => CameraRawReader.ReadSensor(bytes));
    Assert.That(ex!.Message, Does.Contain("Nikon HE"));
  }

  [Test]
  [Category("Unit")]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Bmp)]
  public void ForeignPictureIsNotNikonHe(ImageFormat format) {
    var image = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] };
    var bytes = FormatRegistry.Write(image, format)!;
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(format));
    Assert.Throws<NotSupportedException>(() => CameraRawReader.ReadSensor(bytes));
  }

  [Test]
  [Explicit("Compare real HE / HE* NEFs in CAMERA_RAW_CORPUS with LibRaw snapshot 202611 or later.")]
  public void Corpus_HeSamplesMatchLibRaw() {
    var compared = 0;
    foreach (var path in LibRawOracle.CorpusFiles(".nef")) {
      var bytes = File.ReadAllBytes(path);
      var sensor = CameraRawReader.ReadSensor(bytes);
      var theirs = LibRawOracle.UnprocessedFile(path);
      Assert.That(theirs, Is.Not.Null, $"Use LibRaw snapshot 202611 or newer: {path}");
      Assert.That(LibRawOracle.FirstDifference(sensor, theirs!.Value), Is.Null, path);
      ++compared;
    }
    Assert.That(compared, Is.GreaterThan(0), $"Set {LibRawOracle.CorpusVariable} to a directory of HE and HE* NEFs.");
  }

  // A single, full-width precinct, with four components and a constant low-frequency luma.
  // All detail and chroma bands have GCLI zero. The low luma band holds two coefficients of
  // magnitude 2, yielding a constant signal of 2 after inverse lifting in both directions.
  private static byte[] _Stream(int progression, bool negative, bool separateSigns, bool uniform) {
    var bytes = new List<byte>();
    void Marker(int marker, byte[] payload) {
      bytes.AddRange([255, (byte)marker, (byte)((payload.Length + 2) >> 8), (byte)(payload.Length + 2)]);
      bytes.AddRange(payload);
    }
    bytes.AddRange([255, 16]);
    var caps = new byte[32];
    Encoding.ASCII.GetBytes("CONTACT_INTOPIX_").CopyTo(caps, 0);
    caps[16] = 0x85;
    caps[17] = 0xC0;
    Marker(0x50, caps);
    byte[] pih = new byte[25];
    pih[9] = 8;
    pih[11] = 8;
    pih[15] = 2;
    pih[16] = 4;
    pih[17] = 4;
    pih[18] = 8;
    pih[19] = 14;
    pih[20] = 4;
    pih[21] = (byte)(progression << 4);
    pih[22] = 0x11;
    pih[23] = (byte)((separateSigns ? 4 : 0) | (uniform ? 16 : 0));
    pih[24] = 0x78;
    Marker(0x12, pih);
    Marker(0x13, [14, 0x11, 0x11, 14, 0x11, 0x11, 14, 0x11, 0, 14, 0x11, 0x11]);
    var weights = new byte[26];
    for (var i = 0; i < 13; ++i)
      weights[2 * i + 1] = (byte)i;
    Marker(0x14, weights);
    Marker(0x20, [0, 0]);

    for (var precinct = 0; precinct < 2; ++precinct) {
      var packets = new List<byte>();
      int[] segments = progression == 3 ? [7, 7] : [2, 2, 1, 2, 2, 2, 1, 2];
      for (var packet = 0; packet < segments.Length; ++packet) {
        var gcli = new byte[(segments[packet] + 1) / 2];
        var coefficient = packet == 0;
        if (coefficient)
          gcli[0] = 0x20;
        byte[] magnitude = !coefficient ? [] : separateSigns ? [0xC0] : [(byte)(negative ? 0xCC : 0x0C), 0];
        byte[] signs = coefficient && separateSigns ? [(byte)(negative ? 0xC0 : 0)] : [];
        var header = (1UL << 55) | ((ulong)magnitude.Length << 35) | ((ulong)(uint)gcli.Length << 15) | (uint)signs.Length;
        for (var shift = 48; shift >= 0; shift -= 8)
          packets.Add((byte)(header >> shift));
        packets.AddRange(gcli);
        packets.AddRange(magnitude);
        packets.AddRange(signs);
      }
      bytes.AddRange([0, (byte)(packets.Count >> 8), (byte)packets.Count, 0, 0, 0, 0, 0, 0]);
      bytes.AddRange(packets);
    }
    bytes.AddRange([255, 17]);
    var result = bytes.ToArray();
    // PIH codestream-size field, including SOC and EOC.
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(42), (uint)result.Length);
    return result;
  }

  private static byte[] _Nef(byte[] strip) {
    const int count = 13;
    const int extra = 8 + 2 + count * 12 + 4;
    var make = Encoding.ASCII.GetBytes("NIKON CORPORATION\0");
    var model = Encoding.ASCII.GetBytes("NIKON Z 9\0");
    var stripOffset = extra + make.Length + model.Length;
    var bytes = new byte[stripOffset + strip.Length];
    void U16(int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), (ushort)value);
    void U32(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), value);
    bytes[0] = bytes[1] = (byte)'I';
    U16(2, 42);
    U32(4, 8);
    U16(8, count);
    var pos = 10;
    void Tag(int tag, int type, uint items, uint value) {
      U16(pos, tag);
      U16(pos + 2, type);
      U32(pos + 4, items);
      U32(pos + 8, value);
      pos += 12;
    }
    Tag(256, 4, 1, 8);
    Tag(257, 4, 1, 8);
    Tag(258, 3, 1, 14);
    Tag(259, 3, 1, 34713);
    Tag(262, 3, 1, 32803);
    Tag(271, 2, (uint)make.Length, extra);
    Tag(272, 2, (uint)model.Length, (uint)(extra + make.Length));
    Tag(273, 4, 1, (uint)stripOffset);
    Tag(277, 3, 1, 1);
    Tag(279, 4, 1, (uint)strip.Length);
    Tag(33421, 3, 2, 0x00020002);
    Tag(33422, 1, 4, 0x02010100);
    Tag(50714, 3, 1, 64);
    make.CopyTo(bytes, extra);
    model.CopyTo(bytes, extra + make.Length);
    strip.CopyTo(bytes, stripOffset);
    return bytes;
  }
}
