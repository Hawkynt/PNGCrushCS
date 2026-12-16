using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class MvdvVideoCodecTests {
  private static MediaStreamInfo _Stream(int width = 4, int height = 4) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("mvdv"),
    Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
  };

  private static byte[] _Packet(byte[] payload, bool compressed = false) {
    var packet = new byte[12 + payload.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), compressed ? 0u : 1u);
    payload.CopyTo(packet, 12);
    return packet;
  }

  private static byte[] _RawPayload() => [1, 0, 1, 0, 10, 20, 30, 11, 21, 31, 12, 22, 32, 13, 23, 33, 0, 0, 0, 0];

  [Test]
  public void RawVectorOrderAndRepeat() {
    var decoder = MvdvVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Packet(_RawPayload())), out var first), Is.True);
    Assert.That(first.Format, Is.EqualTo(PixelFormat.Yuv444P8));
    Assert.That(first.PixelData.Take(16), Is.EqualTo(new byte[] {12,13,12,13,10,11,10,11,12,13,12,13,10,11,10,11}));
    Assert.That(decoder.TryDecode(new(0, _Packet([0,0,0,0,0,0,0,0,0])), out var repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(first.PixelData));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out var empty), Is.True);
    Assert.That(empty.PixelData, Is.EqualTo(first.PixelData));
    Assert.That(empty.PixelData, Is.Not.SameAs(first.PixelData));
  }

  [Test]
  public void LzssLiteralGroupsAndBackReference() {
    var raw = _RawPayload();
    byte[] compressed = [0,0, ..raw[..16], 2,0, 0, 0,1];
    // Second group: literal zero then an overlapping distance-one match of length three.
    var decoder = MvdvVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Packet(compressed, true)), out var frame), Is.True);
    var reference = MvdvVideoDecoder.Create(_Stream());
    reference.TryDecode(new(0, _Packet(raw)), out var expected);
    Assert.That(frame.PixelData, Is.EqualTo(expected.PixelData));
  }

  [Test]
  public void NineBitIndexAndInvalidIndex() {
    var payload = new byte[4 + 257 * 12 + 2 + 16];
    BinaryPrimitives.WriteUInt16LittleEndian(payload, 257);
    payload[2] = 1;
    payload.AsSpan(4 + 256 * 12, 12).Fill(42);
    payload.AsSpan(4 + 257 * 12, 2).Fill(255);
    var decoder = MvdvVideoDecoder.Create(_Stream(8, 8));
    decoder.TryDecode(new(0, _Packet(payload)), out var frame);
    Assert.That(frame.PixelData, Is.All.EqualTo(42));
    payload[4 + 257 * 12 + 2] = 1;
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(payload)), out _));
  }

  [Test]
  public void PartialInterMaskUsesBottomUpRowsAndPaddedMaskStride() {
    var decoder = MvdvVideoDecoder.Create(_Stream(8, 8));
    byte[] key = [1,0,1,0, ..Enumerable.Repeat((byte)40, 12), ..new byte[16]];
    decoder.TryDecode(new(0, _Packet(key)), out var before);
    byte[] delta = [1,0,0,0,4,0,0,0,2,0, ..Enumerable.Repeat((byte)90, 12), 0,0,0,0];
    Assert.That(decoder.TryDecode(new(0, _Packet(delta)), out var after), Is.True);
    for (var plane = 0; plane < 3; ++plane)
    for (var y = 0; y < 8; ++y)
    for (var x = 0; x < 8; ++x)
      Assert.That(after.PixelData[plane * 64 + y * 8 + x], Is.EqualTo(y >= 4 && x >= 4 ? 90 : 40));
    Assert.That(before.PixelData, Is.All.EqualTo(40));
    delta[^1] = 1;
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(delta)), out _));
    decoder.TryDecode(new(0, Array.Empty<byte>()), out var retained);
    Assert.That(retained.PixelData, Is.EqualTo(after.PixelData));
    decoder.TryDecode(new(0, _Packet(key)), out var sought);
    Assert.That(sought.PixelData, Is.EqualTo(before.PixelData));
  }

  [Test]
  public void InvalidLzssDistanceRefuses() {
    var decoder = MvdvVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet([1,0,0,1], true)), out _));
  }

  [Test]
  public void TruncatedPacketAndIllegalGeometryRefuse() {
    var decoder = MvdvVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(_RawPayload()[..^1])), out _));
    Assert.Throws<NotSupportedException>(() => MvdvVideoDecoder.Create(_Stream(5, 4)));
  }

  [Test]
  public void EncoderChoosesCompressionAndSkipFramesWithPeriodicKeys() {
    var encoder = MvdvVideoEncoder.Create(_Stream(64, 48));
    var image = new RawImage { Width = 64, Height = 48, Format = PixelFormat.Yuv444P8,
      PixelData = Enumerable.Repeat((byte)77, 64 * 48 * 3).ToArray() };
    var decoder = MvdvVideoDecoder.Create(encoder.DescribeStream());
    for (var i = 0; i <= 30; ++i) {
      Assert.That(encoder.TryEncode(image, i, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.EqualTo(i is 0 or 30));
      if (i == 0)
        Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(packet.Data.Span[8..]), Is.Zero);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.PixelData, Is.EqualTo(image.PixelData));
    }
  }

  [TestCase(4, 4)]
  [TestCase(1920, 1080)]
  public void NativeFlatPictureRoundTripsFromKeyFrame(int width, int height) {
    var encoder = MvdvVideoEncoder.Create(_Stream(width, height));
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv444P8,
      PixelData = Enumerable.Repeat((byte)77, width * height * 3).ToArray() };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    var decoder = MvdvVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(image.PixelData));
  }
}
