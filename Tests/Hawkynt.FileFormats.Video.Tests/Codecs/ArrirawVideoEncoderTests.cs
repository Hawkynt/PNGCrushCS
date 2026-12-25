using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class ArrirawVideoEncoderTests {
  [TestCase(true)]
  [TestCase(false)]
  [Category("Unit")]
  public void TwelveBitEncodingMatchesIndependentPackingVector(bool swapPairs) {
    ushort[] samples = swapPairs
      ? [0x456, 0x123, 0xABC, 0x789, 0, 0xDEF, 1, 0xFFF]
      : [0x123, 0x456, 0x789, 0xABC, 0xDEF, 0, 0xFFF, 1];
    var frame = _Frame(4, 2, 12, samples);
    var packed = ArrirawVideoEncoder.EncodePacked(frame, 12, RawCfaPattern.Grbg, swapPairs);
    // Ordinary packing reads each little-endian word MSB first and swaps pairs; reverse packing fills it from the LSB.
    Assert.That(packed, Is.EqualTo(swapPairs
      ? new byte[] { 0x78, 0x56, 0x34, 0x12, 0xF0, 0xDE, 0xBC, 0x9A, 0x01, 0xF0, 0xFF, 0x00 }
      : new byte[] { 0x23, 0x61, 0x45, 0x89, 0xC7, 0xAB, 0xEF, 0x0D, 0x00, 0xFF, 0x1F, 0x00 }));
    Assert.That(ArrirawVideoDecoder.DecodePacked(packed, 4, 2, 12, RawCfaPattern.Grbg, swapPairs).PixelData, Is.EqualTo(frame.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void ThirteenBitEncodingMatchesIndependentPackingVector() {
    var frame = _Frame(8, 4, 13, [
      0x1FFF, 0x1000, 1, 0x1234, 0, 0xABC, 0x1ABC, 0x1FFE,
      0, 0x101, 0x202, 0x303, 0x404, 0x505, 0x606, 0x707,
      0x808, 0x909, 0xA0A, 0xB0B, 0xC0C, 0xD0D, 0xE0E, 0xF0F,
      0x1010, 0x1111, 0x1212, 0x1313, 0x1414, 0x1515, 0x1616, 0x1717,
    ]);
    // Least significant bit first in little-endian words, as ALEXA 35 recordings require.
    byte[] expected = [
      0xFF, 0x1F, 0x00, 0x06, 0x00, 0x1A, 0x09, 0x00, 0x78, 0x15, 0xAF, 0xF6, 0xFF, 0x00, 0x20, 0x20,
      0x08, 0x88, 0x81, 0x41, 0x40, 0x0A, 0x8A, 0x81, 0x39, 0x38, 0x08, 0x28, 0x21, 0x29, 0xA8, 0x85,
      0xC5, 0xC0, 0x1A, 0x9A, 0x83, 0x7B, 0x78, 0x10, 0x30, 0x22, 0x4A, 0xC8, 0x89, 0x49, 0x41, 0x2B,
      0xAA, 0x85, 0xBD, 0xB8,
    ];
    var packed = ArrirawVideoEncoder.EncodePacked(frame, 13, RawCfaPattern.Grbg, false);
    Assert.That(packed, Is.EqualTo(expected));
    Assert.That(ArrirawVideoDecoder.DecodePacked(packed, 8, 4, 13, RawCfaPattern.Grbg, false).PixelData, Is.EqualTo(frame.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void InvalidSampleOrMismatchedMetadataIsRefused() {
    var frame = _Frame(4, 2, 12, [0, 1, 2, 3, 4, 5, 6, 4096]);
    Assert.Throws<InvalidDataException>(() => ArrirawVideoEncoder.EncodePacked(frame, 12, RawCfaPattern.Grbg, true));
    Assert.Throws<InvalidDataException>(() => ArrirawVideoEncoder.EncodePacked(frame, 12, RawCfaPattern.Rggb, true));
    Assert.Throws<InvalidDataException>(() => ArrirawVideoEncoder.EncodePacked(frame, 13, RawCfaPattern.Grbg, false));
    Assert.Throws<NotSupportedException>(() => ArrirawVideoEncoder.EncodePacked(frame, 13, RawCfaPattern.Grbg, true));
  }

  [TestCase("ARRI")]
  [TestCase("AR12")]
  [Category("Unit")]
  public void LegacyPacketRoundTripPreservesCodesAndTimestamp(string tag) {
    var stream = new MediaStreamInfo {
      Index = 3, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag), CodecId = "ARRIRAW",
      Width = 4, Height = 2, BitsPerPixel = 12,
    };
    var encoder = ArrirawVideoEncoder.Create(stream);
    var frame = _Frame(4, 2, 12, [0, 4095, 42, 9, 512, 2048, 4094, 1]);
    Assert.That(encoder.TryEncode(frame, 42, out var packet), Is.True);
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(42));
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(encoder.DescribeStream().Codec, Is.EqualTo(stream.Codec));
    var decoder = ArrirawVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(frame.PixelData));
  }

  private static RawImage _Frame(int width, int height, int precision, ushort[] samples) {
    var data = new byte[samples.Length * 2];
    for (var i = 0; i < samples.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), samples[i]);
    return new() { Width = width, Height = height, Format = PixelFormat.Cfa16, CfaInfo = new(RawCfaPattern.Grbg, precision), PixelData = data };
  }
}
