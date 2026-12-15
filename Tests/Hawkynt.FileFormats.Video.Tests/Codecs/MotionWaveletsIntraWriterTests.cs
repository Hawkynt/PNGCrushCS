using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Codecs.MotionWavelets;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class MotionWaveletsIntraWriterTests {

  private static readonly byte[] _Header = [255, 255, 255, 255, 0xAA, 0, 0, 0, 11, 0, 1, 0, 2, 0, 3, 0];

  [Test]
  [Category("Unit")]
  public void GivenANeutralPictureEveryBandIsUncodedAndTheHeaderIsPreserved() {
    var stream = _Stream(8, 8, 1);
    var writer = MotionWaveletsIntraWriter.Create(stream, _Header);
    var picture = _Image(8, 8, Enumerable.Repeat((byte)128, 96).ToArray());
    var packet = writer.Encode(picture);

    Assert.That(packet.AsSpan(0, _Header.Length).ToArray(), Is.EqualTo(_Header));
    Assert.That(packet.Length, Is.EqualTo(_Header.Length + 12 * 6));
    for (var i = _Header.Length; i < packet.Length; i += 6)
      Assert.That(packet.AsSpan(i, 6).ToArray(), Is.EqualTo(new byte[] { 255, 255, 255, 255, 0xD1, 0 }));

    var decoder = MotionWaveletsVideoDecoder.Create(stream);
    Assert.That(decoder.TryDecode(new(0, packet), out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(picture.PixelData));
  }

  [TestCase(8, 8, 1)]
  [TestCase(10, 6, 1)]
  [TestCase(16, 16, 2)]
  [TestCase(20, 20, 2)]
  [Category("Unit")]
  public void GivenVariedPlanesTheReconstructedSamplesDifferByAtMostOne(int width, int height, int levels) {
    var stream = _Stream(width, height, levels);
    var writer = MotionWaveletsIntraWriter.Create(stream, _Header);
    var decoder = MotionWaveletsVideoDecoder.Create(stream);
    var pixels = new byte[width * height * 3 / 2];
    new Random(1427).NextBytes(pixels);
    var source = _Image(width, height, pixels);

    var packet = writer.Encode(source);
    Assert.That(packet.AsSpan(0, _Header.Length).ToArray(), Is.EqualTo(_Header));
    Assert.That(decoder.TryDecode(new(0, packet), out var decoded), Is.True);
    var maximumError = pixels.Zip(decoded.PixelData, static (a, b) => Math.Abs(a - b)).Max();
    Assert.That(maximumError, Is.LessThanOrEqualTo(1));
  }

  [Test]
  [Category("Unit")]
  public void GivenInvalidOrMissingFrameHeaderItIsRefused() {
    var stream = _Stream(8, 8, 1);
    Assert.Throws<InvalidDataException>(() => MotionWaveletsIntraWriter.Create(stream, []));
    var truncated = _Header[..^1];
    Assert.Throws<InvalidDataException>(() => MotionWaveletsIntraWriter.Create(stream, truncated));
    var wrong = (byte[])_Header.Clone();
    wrong[4] = 0xAB;
    Assert.Throws<InvalidDataException>(() => MotionWaveletsIntraWriter.Create(stream, wrong));
  }

  [Test]
  [Category("Unit")]
  public void GivenVersionFiveTheWriterRefusesTheUnknownPackedSizeField()
    => Assert.Throws<NotSupportedException>(() => MotionWaveletsIntraWriter.Create(_Stream(8, 8, 1, 5), _Header));

  [Test]
  [Category("Unit")]
  public void GivenWrongGeometryTheWriterRefusesRatherThanReadingOutsideTheFrame() {
    var writer = MotionWaveletsIntraWriter.Create(_Stream(8, 8, 1), _Header);
    Assert.Throws<InvalidDataException>(() => writer.Encode(_Image(10, 6, new byte[90])));
  }

  private static RawImage _Image(int width, int height, byte[] pixels) => new() {
    Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels,
  };

  private static MediaStreamInfo _Stream(int width, int height, int levels, int version = 3) {
    var extra = new byte[64];
    BinaryPrimitives.WriteUInt32BigEndian(extra, 64);
    BinaryPrimitives.WriteUInt32BigEndian(extra.AsSpan(4), 7);
    BinaryPrimitives.WriteInt32BigEndian(extra.AsSpan(8), version);
    BinaryPrimitives.WriteInt32BigEndian(extra.AsSpan(12), width);
    BinaryPrimitives.WriteInt32BigEndian(extra.AsSpan(16), height);
    BinaryPrimitives.WriteUInt16BigEndian(extra.AsSpan(22), 12);
    "024I"u8.CopyTo(extra.AsSpan(24));
    BinaryPrimitives.WriteInt32BigEndian(extra.AsSpan(28), width * height * 3 / 2);
    for (var i = 52; i < 64; i += 2)
      BinaryPrimitives.WriteUInt16BigEndian(extra.AsSpan(i), (ushort)levels);
    return new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MWV1"),
      Width = width, Height = height, CodecPrivateData = extra,
    };
  }
}
