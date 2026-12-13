using System;
using System.IO;
using System.Linq;
using FileFormat.Arriraw;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Arriraw;

[TestFixture]
[Category("Unit")]
public sealed class ArrirawMetadataTests {
  private static byte[] Klv(string key, byte[] value)
    => [.. Convert.FromHexString(key), 0x83, 0, (byte)(value.Length >> 8), (byte)value.Length, .. value];

  private static byte[] Field(byte field, byte[] value)
    => Klv($"060E2B340101010E0E1701020E{field:X2}0000", value);

  // RDD 55 table 32 lists a Groups Register UL (byte 6 = 7F); ST 336 Universal Set coding uses 01.
  private static byte[] Capture(params byte[][] fields)
    => Klv("060E2B34020101010E1701020E000000", fields.SelectMany(static x => x).ToArray());

  [Test]
  public void GivenCaptureSets_WhenRead_ThenValuesAndOriginalBytesSurviveInOrder() {
    var first = Capture(
      Klv("060E2B340101010E0103040B00000000", Convert.FromHexString("00112233445566778899AABBCCDDEEFF")),
      Field(1, [0, 0, 0, 1, 0, 0, 0, 48]),
      Field(2, [0, 0, 0, 1]),
      Field(3, [0, 0, 3, 32]),
      Field(4, [0, 2]),
      Field(5, [0x15, 0xE0]),
      Field(6, [0xBF, 0xC0, 0, 0]),
      Field(7, [0, 0, 0x5D, 0xC0, 0, 0, 3, 0xE9]),
      Field(8, [0x3F, 0x80, 0, 0]),
      Field(9, [0xDE, 0xAD, 0xBE, 0xEF]),
      Field(99, [42]));
    var second = Capture(Field(3, [0, 0, 6, 64]), Field(7, new byte[8]));
    var unknown = Klv("060E2B34020101010E1701020F000000", [1, 2, 3]);
    byte[] packet = [.. first, .. unknown, .. second];
    var frames = ArrirawCameraMetadata.ReadFrameCaptures(packet).ToArray();

    Assert.That(frames, Has.Length.EqualTo(2));
    Assert.Multiple(() => {
      Assert.That(frames[0].DataStreamId, Is.EqualTo(Guid.Parse("00112233-4455-6677-8899-aabbccddeeff")));
      Assert.That(frames[0].ExposureTime, Is.EqualTo(new Rational(1, 48)));
      Assert.That(frames[0].AveragedFrames, Is.EqualTo(1));
      Assert.That(frames[0].ExposureIndex, Is.EqualTo(800));
      Assert.That(frames[0].NdFilterIndex, Is.EqualTo(2));
      Assert.That(frames[0].ColorTemperature, Is.EqualTo(5600));
      Assert.That(frames[0].Tint, Is.EqualTo(-1.5f));
      Assert.That(frames[0].SensorSampleRate, Is.EqualTo(new Rational(24000, 1001)));
      Assert.That(frames[0].NdFilterDensity, Is.EqualTo(1f));
      Assert.That(frames[0].ImageChecksum, Is.EqualTo(0xDEADBEEFu));
      Assert.That(frames[0].EncodedSet.ToArray(), Is.EqualTo(first));
      Assert.That(frames[1].ExposureIndex, Is.EqualTo(1600));
      Assert.That(frames[1].ColorTemperature, Is.Null);
      Assert.That(frames[1].SensorSampleRate, Is.EqualTo(Rational.Unknown));
    });
  }

  [Test]
  public void GivenMalformedKlvOrDuplicateField_WhenRead_ThenRefuse() {
    var good = Capture(Field(3, [0, 0, 3, 32]));
    byte[] indefinite = [.. good];
    indefinite[16] = 0x80;
    foreach (var invalid in new[] {
      good[..15], good[..^1], indefinite,
      Capture(Field(3, [1, 2])),
      Capture(Field(3, [0, 0, 0, 1]), Field(3, [0, 0, 0, 2])),
      Capture(Field(7, [0, 0, 0, 1, 0, 0, 0, 0])),
    })
      Assert.Throws<InvalidDataException>(() => ArrirawCameraMetadata.ReadFrameCaptures(invalid).ToArray());
  }
}
