using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.CameraRaw.Tests;

[TestFixture]
public sealed class HasselbladFffTests {
  private static byte[] _Fff(bool little, string make = "Hasselblad", bool compressed = false, int frames = 1) {
    var builder = new RawTiffBuilder(little);
    builder.Add().Set(271, make).Set(272, "CFV Test")
      .Set(256, new uint[] { 1 }).Set(257, new uint[] { 1 })
      .Set(258, new ushort[] { 8 }).Set(277, new ushort[] { 3 })
      .Set(273, new RawTiffBuilder.Blob([8, 16, 24]))
      .Set(279, new uint[] { 3 });
    for (var index = 0; index < frames; ++index) {
      var pixels = new byte[12];
      for (var i = 0; i < 6; ++i) {
        var value = (ushort)(index * 100 + 1000 + i);
        if (little) BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(i * 2), value);
        else BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(i * 2), value);
      }
      builder.Add()
        .Set(256, new uint[] { 3 }).Set(257, new uint[] { 2 })
        .Set(258, new ushort[] { 16 })
        .Set(259, new ushort[] { (ushort)(compressed ? 7 : 1) })
        .Set(262, new ushort[] { 32803 }).Set(277, new ushort[] { 1 })
        .Set(273, new RawTiffBuilder.Blob(pixels))
        .Set(279, new uint[] { (uint)pixels.Length })
        .Set(33421, new ushort[] { 2, 2 })
        .Set(33422, new byte[] { 0, 1, 1, 2 });
    }
    return builder.Build();
  }

  [TestCase(true)]
  [TestCase(false)]
  [Category("Unit")]
  public void UncompressedCfa_UsesFullResolutionAndPreservesSamples(bool little) {
    var data = _Fff(little);
    Assert.That(CameraRawFile.MatchesSignature(data), Is.True);
    var sensor = CameraRawReader.ReadSensor(data);
    Assert.That(sensor.Samples, Is.EqualTo(new ushort[] { 1000, 1001, 1002, 1003, 1004, 1005 }));
    Assert.That(sensor.BitsPerSample, Is.EqualTo(16));
    var image = CameraRawReader.FromBytes(data);
    Assert.That(image.Width, Is.EqualTo(3));
    Assert.That(image.Height, Is.EqualTo(2));
    Assert.That(image.Sensor, Is.Not.Null);
    Assert.That(CameraRawFile.ReadImageInfo(data)?.Width, Is.EqualTo(3));
  }

  [Test]
  [Category("Unit")]
  public void FourShot_ExposesEverySensor() {
    var data = _Fff(true, frames: 4);
    var file = CameraRawReader.FromBytes(data);
    Assert.That(CameraRawFile.ImageCount(file), Is.EqualTo(4));
    Assert.That(CameraRawFile.ReadImageInfo(data)?.FrameCount, Is.EqualTo(4));
    Assert.That(CameraRawReader.ReadSensor(data, 3).Samples[0], Is.EqualTo(1300));
    Assert.Throws<ArgumentOutOfRangeException>(() => CameraRawReader.ReadSensor(data, 4));
  }

  [Test]
  [Category("Unit")]
  public void OtherTiffAndTruncatedStrip_AreRefused() {
    Assert.That(CameraRawFile.MatchesSignature(_Fff(true, make: "OTHER")), Is.Not.True);
    var truncated = _Fff(true);
    Array.Resize(ref truncated, truncated.Length - 1);
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(truncated));
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(_Fff(true, compressed: true)));
  }

  [Test]
  [Category("Unit")]
  public void OtherImageHeaders_AreNotClaimed() {
    Assert.That(CameraRawFile.MatchesSignature(new byte[] { 0xff, 0xd8, 0xff, 0xd9 }), Is.Not.True);
    Assert.That(CameraRawFile.MatchesSignature(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }), Is.Not.True);
    Assert.That(CameraRawFile.MatchesSignature("BM"u8), Is.Not.True);
  }
}
