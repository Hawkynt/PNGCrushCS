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
      Klv("060E2B340101010E0702011001050000", [0, 0, 0, 0, 0, 1, 0, 0, 0, 2]),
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
      Assert.That(frames[0].CreationTimestamp.ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 0, 0, 1, 0, 0, 0, 2 }));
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

  private static byte[] State(byte group, params byte[][] fields)
    => Klv($"060E2B34020101010E170102{group:X2}000000", fields.SelectMany(static x => x).ToArray());

  private static byte[] StateField(byte group, byte field, string hex)
    => Klv($"060E2B340101010E0E170102{group:X2}{field:X2}0000", Convert.FromHexString(hex));

  [Test]
  public void GivenLensAndPositionSets_WhenRead_ThenRetainSignedSentinelsAndOptionalValues() {
    var id = Klv("060E2B340101010E0103040B00000000", Convert.FromHexString("00112233445566778899AABBCCDDEEFF"));
    var lens = State(13, id,
      StateField(13, 1, "FFFFFFFF"), StateField(13, 2, "00001388"),
      StateField(13, 3, "FFFFFFFE"), StateField(13, 4, "00002710"),
      StateField(13, 5, "0000C350"), StateField(13, 6, "0000C800"),
      StateField(13, 7, "FFFFFFFF"), StateField(13, 8, "00000002"),
      StateField(13, 9, "00000003"), StateField(13, 10, "00000004"),
      StateField(13, 11, "00000005"), StateField(13, 12, "00000006"),
      StateField(13, 13, "01"));
    var position = State(12, id,
      StateField(12, 1, "3F800000"), StateField(12, 2, "C0000000"),
      StateField(12, 3, "40400000"), StateField(12, 4, "C0800000"),
      StateField(12, 5, "40A00000"), StateField(12, 6, "00450050005300470000"),
      StateField(12, 7, "42B40000"));
    byte[] packet = [.. lens, .. position, .. State(13, StateField(13, 3, "FFFFFFFD"))];
    var lenses = ArrirawCameraMetadata.ReadLensConfigurations(packet).ToArray();
    var pose = ArrirawCameraMetadata.ReadCameraPositions(packet).Single();
    Assert.That(lenses, Has.Length.EqualTo(2));
    Assert.Multiple(() => {
      Assert.That(lenses[0].DataStreamId, Is.EqualTo(pose.DataStreamId));
      Assert.That(lenses[0].FocusDistanceMetric, Is.EqualTo(-1));
      Assert.That(lenses[0].FocusDistanceImperial, Is.EqualTo(5000));
      Assert.That(lenses[0].LinearIris, Is.EqualTo(-2));
      Assert.That(lenses[0].EntrancePupilOffset, Is.EqualTo(10000));
      Assert.That(lenses[0].AxialNominalFocalLength, Is.EqualTo(50000));
      Assert.That(lenses[0].AxialEffectiveFocalLength, Is.EqualTo(51200));
      Assert.That(lenses[0].LensRawEncoderValueFocus, Is.EqualTo(uint.MaxValue));
      Assert.That(lenses[0].MotorRawEncoderValueFocus, Is.EqualTo(2u));
      Assert.That(lenses[0].LensRawEncoderValueIris, Is.EqualTo(3u));
      Assert.That(lenses[0].MotorRawEncoderValueIris, Is.EqualTo(4u));
      Assert.That(lenses[0].LensRawEncoderValueFocalLength, Is.EqualTo(5u));
      Assert.That(lenses[0].MotorRawEncoderValueFocalLength, Is.EqualTo(6u));
      Assert.That(lenses[0].OpticalImageStabilization, Is.True);
      Assert.That(lenses[0].EncodedSet.ToArray(), Is.EqualTo(lens));
      Assert.That(lenses[1].LinearIris, Is.EqualTo(-3));
      Assert.That(lenses[1].FocusDistanceMetric, Is.Null);
      Assert.That(lenses[1].OpticalImageStabilization, Is.Null);
      Assert.That(pose.XCoordinate, Is.EqualTo(1f));
      Assert.That(pose.YCoordinate, Is.EqualTo(-2f));
      Assert.That(pose.Tilt, Is.EqualTo(3f));
      Assert.That(pose.Roll, Is.EqualTo(-4f));
      Assert.That(pose.ZCoordinate, Is.EqualTo(5f));
      Assert.That(pose.CoordinateReferenceSystem, Is.EqualTo("EPSG"));
      Assert.That(pose.Pan, Is.EqualTo(90f));
      Assert.That(pose.EncodedSet.ToArray(), Is.EqualTo(position));
    });
  }

  [Test]
  public void GivenMalformedLensOrPositionField_WhenRead_ThenRefuse() {
    foreach (var lens in new[] {
      State(13, StateField(13, 1, "0000")),
      State(13, StateField(13, 13, "02")),
      State(13, StateField(13, 1, "00000001"), StateField(13, 1, "00000002")),
      State(13, Klv("060E2B340101010E0702011001050000", [1])),
    })
      Assert.Throws<InvalidDataException>(() => ArrirawCameraMetadata.ReadLensConfigurations(lens).ToArray());
    foreach (var pose in new[] {
      State(12, StateField(12, 6, "00")),
      State(12, StateField(12, 6, "D800")),
      State(12, StateField(12, 7, "0000")),
    })
      Assert.Throws<InvalidDataException>(() => ArrirawCameraMetadata.ReadCameraPositions(pose).ToArray());
  }
}
