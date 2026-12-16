using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class MotionWaveletsVideoDecoderTests {

  [Test]
  [Category("Unit")]
  public void GivenMwV1OnlyTheMatchingVideoTagIsClaimed() {
    Assert.That(MotionWaveletsVideoDecoder.Accepts(_Stream()), Is.True);
    Assert.That(MotionWaveletsVideoDecoder.Accepts(_Stream(tag: "MWV2")), Is.False);
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream()), Is.InstanceOf<MotionWaveletsVideoDecoder>());
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void GivenEmptyBandsTheFrameIsNeutral(bool avi) {
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream(avi: avi));
    Assert.That(decoder.TryDecode(new(0, _Packet()), out var frame), Is.True);
    Assert.That(frame.Width, Is.EqualTo(8));
    Assert.That(frame.Height, Is.EqualTo(8));
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    Assert.That(frame.PixelData, Has.Length.EqualTo(96));
    Assert.That(frame.PixelData, Is.All.EqualTo(128));
  }

  [Test]
  [Category("Unit")]
  public void GivenConstantLowBandTheNextIntraFrameDoesNotInheritIt() {
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    // Mode 5, quantizer 1, difference +32 (13 bits), repeat 15 times (5 + 4 bits).
    byte[] lowBand = [5, 0, 0, 0x80, 0, 0xFF, 0x2D, 0x28];
    Assert.That(decoder.TryDecode(new(0, _Packet(lowBand)), out var frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(0, 64).ToArray(), Is.All.EqualTo(144));
    Assert.That(frame.PixelData.AsSpan(64).ToArray(), Is.All.EqualTo(128));
    Assert.That(decoder.TryDecode(new(0, _Packet()), out var next), Is.True);
    Assert.That(next.PixelData, Is.All.EqualTo(128));
    Assert.That(frame.PixelData[0], Is.EqualTo(144));
  }

  [TestCase(1, 130)]
  [TestCase(2, 130)]
  [TestCase(9, 131)]
  [TestCase(10, 131)]
  [Category("Unit")]
  public void GivenAbsoluteModesTheQuantizationBiasIsAppliedOnlyWhenSignaled(int mode, int expected) {
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    // Sixteen +1 symbols, quantizer 4. Ordinary book: 010; alternate book: 01.
    byte[] entropy = mode is 1 or 9 ? [0x49, 0x24, 0x92, 0x49, 0x24, 0x92] : [0x55, 0x55, 0x55, 0x55];
    byte[] band = [(byte)mode, 0, 2, 0, 0, .. entropy];
    Assert.That(decoder.TryDecode(new(0, _Packet(band)), out var frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(0, 64).ToArray(), Is.All.EqualTo(expected));
    Assert.That(frame.PixelData.AsSpan(64).ToArray(), Is.All.EqualTo(128));
  }

  [Test]
  [Category("Unit")]
  public void GivenAnAlternateBookRunTheBandStaysZero() {
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    // Alternate book symbol 80 (0xEF/8): 16 zero coefficients, exactly one LL band.
    Assert.That(decoder.TryDecode(new(0, _Packet([2, 0, 0, 0x80, 0, 0xEF])), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo(128));
  }

  [Test]
  [Category("Unit")]
  public void GivenAnEightBitEscapeItsPositiveMagnitudeIsRestored() {
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    // Ordinary book escape symbol 0 (FF6B/16), payload 80 gives +124, then 15 repeats.
    Assert.That(decoder.TryDecode(new(0, _Packet([5, 0, 0, 0x80, 0, 0xFF, 0x6B, 0x80, 0xA5, 0])), out var frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(0, 64).ToArray(), Is.All.EqualTo(190));
  }

  [TestCase(3, true, false)]
  [TestCase(6, false, true)]
  [TestCase(9, true, true)]
  [Category("Unit")]
  public void GivenAConstantDetailBandItsOrientationDeterminesTheAlternatingSamples(int bandIndex, bool horizontal, bool vertical) {
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    // Mode 1, unit quantizer, 16 absolute coefficients of +32 (ordinary codeword 0x1FE5/13).
    var payload = new List<byte> { 1, 0, 0, 0x80, 0 };
    var bits = new FileFormat.Codecs.Mpeg.MpegBitWriter();
    for (var i = 0; i < 16; ++i)
      bits.WriteBits(0x1FE5, 13);
    payload.AddRange(bits.ToArray());
    Assert.That(decoder.TryDecode(new(0, _Packet(payload.ToArray(), bandIndex)), out var frame), Is.True);
    for (var y = 0; y < 8; ++y)
      for (var x = 0; x < 8; ++x) {
        var negative = (horizontal && (x & 1) != 0) ^ (vertical && (y & 1) != 0);
        Assert.That(frame.PixelData[y * 8 + x], Is.EqualTo(negative ? 112 : 144), $"Sample ({x},{y})");
      }
    Assert.That(frame.PixelData.AsSpan(64).ToArray(), Is.All.EqualTo(128));
  }

  [Test]
  [Category("Unit")]
  public void GivenARunBeyondTheBandItIsRefused() {
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    // Ordinary run symbol 3 (0xF0/8), extra byte zero: 21 coefficients in a 16-sample band.
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet([1, 0, 0, 0x80, 0, 0xF0, 0])), out _));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedPacketsTheyAreRefused() {
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    var packet = _Packet();
    for (var length = 1; length < packet.Length; ++length) {
      var truncated = packet.AsSpan(0, length).ToArray();
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, truncated), out _), $"Length {length}");
    }
  }

  [TestCase(2, 0, 1)]
  [TestCase(3, 0x100, 1)]
  [TestCase(3, 0, 7)]
  [Category("Unit")]
  public void GivenUnsupportedConfigurationItIsRefused(int version, int flags, int levels)
    => Assert.Throws<NotSupportedException>(() => MotionWaveletsVideoDecoder.Create(_Stream(version: version, flags: flags, levels: levels)));

  [Test]
  [Category("Unit")]
  public void GivenAnUnknownTagItIsRefused() {
    var packet = _Packet();
    packet[20] = 0xDD; // first band identifier after the frame header and marker
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, packet), out _));
  }

  private static MediaStreamInfo _Stream(string tag = "MWV1", bool avi = false, int version = 3, int flags = 0, int levels = 1) {
    var data = new byte[avi ? 104 : 64];
    if (avi) {
      BinaryPrimitives.WriteInt32LittleEndian(data, 40);
      BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), 8);
      BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), 8);
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 1);
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), 24);
      "MWV1"u8.CopyTo(data.AsSpan(16));
    }
    var extra = data.AsSpan(avi ? 40 : 0);
    BinaryPrimitives.WriteInt32BigEndian(extra, 64);
    BinaryPrimitives.WriteInt32BigEndian(extra[4..], 7);
    BinaryPrimitives.WriteInt32BigEndian(extra[8..], version);
    BinaryPrimitives.WriteInt32BigEndian(extra[12..], 8);
    BinaryPrimitives.WriteInt32BigEndian(extra[16..], 8);
    BinaryPrimitives.WriteUInt16BigEndian(extra[22..], 24);
    BinaryPrimitives.WriteInt32BigEndian(extra[48..], flags);
    for (var i = 52; i < 64; i += 2)
      BinaryPrimitives.WriteUInt16BigEndian(extra[i..], (ushort)levels);
    return new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag), Width = 8, Height = 8, CodecPrivateData = data };
  }

  private static byte[] _Packet(byte[]? firstBand = null, int bandIndex = 0) {
    // AA size includes the four-byte size field; three biases and one additional byte.
    var bytes = new List<byte> { 255, 255, 255, 255, 0xAA, 0, 0, 0, 11, 0, 0, 0, 0, 0, 0, 0 };
    for (var i = 0; i < 12; ++i) {
      bytes.AddRange([255, 255, 255, 255, 0xD1]);
      bytes.AddRange(i == bandIndex && firstBand != null ? firstBand : [0]);
    }
    return bytes.ToArray();
  }
}
