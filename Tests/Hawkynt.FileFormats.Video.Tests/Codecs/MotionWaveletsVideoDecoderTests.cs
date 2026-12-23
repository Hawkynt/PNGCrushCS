using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.Mpeg;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Hand-built MWV1 packets whose pictures follow from SPEC.md by hand.</summary>
/// <remarks>
/// The pictures here are 32x32 with two transform levels unless stated: luma has an 8x8 low band, three
/// 8x8 and three 16x16 detail bands; chroma (16x16) has one level, an 8x8 low band and three 8x8 detail
/// bands. A constant luma low band v comes out as (8v + 4 + 128 * 32) >> 5, and a luma sample s shows as
/// the grey (s - 16) * 74 >> 6, so mid-grey 128 shows as 129.
/// </remarks>
[TestFixture]
public sealed class MotionWaveletsVideoDecoderTests {

  [Test]
  [Category("Unit")]
  public void GivenMwv1OnlyTheMatchingVideoTagIsClaimed() {
    Assert.That(MotionWaveletsVideoDecoder.Accepts(_Stream()), Is.True);
    Assert.That(MotionWaveletsVideoDecoder.Accepts(_Stream(tag: "MWV2")), Is.False);
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream()), Is.InstanceOf<MotionWaveletsVideoDecoder>());
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void GivenAbsentBandsThePictureIsMidGrey(bool avi) {
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream(avi: avi));
    Assert.That(decoder.TryDecode(new(0, _Packet()), out var frame), Is.True);
    Assert.That(frame.Width, Is.EqualTo(32));
    Assert.That(frame.Height, Is.EqualTo(32));
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Bgr24));
    Assert.That(frame.PixelData, Has.Length.EqualTo(32 * 32 * 3));
    Assert.That(frame.PixelData, Is.All.EqualTo(129));
  }

  [Test]
  [Category("Unit")]
  public void GivenTheConfigurationTheLayoutFollowsIt() {
    var layout = FileFormat.Codecs.MotionWavelets.MotionWaveletsLayout.Create(_Stream(width: 320, height: 240, levels: 4));
    Assert.That(layout.Version, Is.EqualTo(6));
    Assert.That(layout.Levels, Is.EqualTo(4));
    Assert.That(layout.Planes.Select(p => p.Levels), Is.EqualTo(new[] { 4, 3, 3 }));
    Assert.That(layout.Bands, Has.Length.EqualTo(3 + 3 * 3 * 3 + 3));
    Assert.That(layout.Bands[0], Is.EqualTo(new FileFormat.Codecs.MotionWavelets.MotionWaveletsLayout.Band(0, 0, 0, 20, 15, 0, true)));
    Assert.That(layout.Bands[^1], Is.EqualTo(new FileFormat.Codecs.MotionWavelets.MotionWaveletsLayout.Band(0, 160, 120, 160, 120, 3, false)));

    var gray = FileFormat.Codecs.MotionWavelets.MotionWaveletsLayout.Create(_Stream(width: 320, height: 240, levels: 4, flags: 0x100));
    Assert.That(gray.Bands, Has.Length.EqualTo(1 + 3 * 4));
    var fields = FileFormat.Codecs.MotionWavelets.MotionWaveletsLayout.Create(_Stream(width: 320, height: 480, levels: 4, flags: 0x42));
    Assert.That(fields.FieldMode, Is.EqualTo(FileFormat.Codecs.MotionWavelets.MotionWaveletsFieldMode.TwoFields));
    Assert.That(fields.CodedHeight, Is.EqualTo(240));
    var single = FileFormat.Codecs.MotionWavelets.MotionWaveletsLayout.Create(_Stream(width: 320, height: 480, levels: 4, flags: 0x16));
    Assert.That(single.FieldMode, Is.EqualTo(FileFormat.Codecs.MotionWavelets.MotionWaveletsFieldMode.SingleField));
    Assert.That(single.Interpolates, Is.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenALowBandOffsetTheLumaMovesByIt() {
    // Offset 136 adds (136 - 128) << 2 = 32 to the low band, i.e. 8 to every luma sample: (136 - 16) * 74 >> 6 = 138.
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Packet(lumaOffset: 136)), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo(138));
  }

  [Test]
  [Category("Unit")]
  public void GivenADifferentialLowBandTheLumaFollowsIt() {
    // Mode 5, step 1: +32 then a run of 63 repeats it; luma 136, shown as 138.
    var bits = new MpegBitWriter();
    bits.WriteBits(0x1FE5, 13);
    bits.WriteBits(0xF0, 8);
    bits.WriteBits(63 - 21, 8);
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Packet(_Band(5, 32768, bits))), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo(138));
  }

  [TestCase(1, 130)]
  [TestCase(2, 130)]
  [TestCase(9, 131)]
  [TestCase(10, 131)]
  [Category("Unit")]
  public void GivenAbsoluteModesTheHalfStepBiasIsAddedOnlyWhenSignalled(int mode, int expected) {
    // 64 coefficients of +1 at step 4 become 4, or 6 with the bias; luma 129 or 130 after synthesis.
    var bits = new MpegBitWriter();
    for (var i = 0; i < 64; ++i)
      if (mode is 1 or 9)
        bits.WriteBits(0b010, 3);
      else
        bits.WriteBits(0b01, 2);
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Packet(_Band(mode, 4 * 32768, bits))), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo(expected));
  }

  [TestCase(12, true, false)]
  [TestCase(13, false, true)]
  [TestCase(14, true, true)]
  [Category("Unit")]
  public void GivenAConstantDetailBandItsOrientationDecidesWhichSamplesAlternate(int bandIndex, bool horizontal, bool vertical) {
    // A finest-level band in mode 1: quantiser 16384 and gain 2 make a step of 1, and 256 coefficients of
    // +32 (ordinary codeword 1FE5/13) make luma alternate between 136 and 120, shown as 138 and 120.
    var bits = new MpegBitWriter();
    for (var i = 0; i < 256; ++i)
      bits.WriteBits(0x1FE5, 13);
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Packet(_Band(1, 16384, bits), bandIndex)), out var frame), Is.True);
    for (var y = 0; y < 32; ++y)
      for (var x = 0; x < 32; ++x) {
        var low = (horizontal && (x & 1) != 0) ^ (vertical && (y & 1) != 0);
        Assert.That(frame.PixelData[(y * 32 + x) * 3], Is.EqualTo(low ? 120 : 138), $"Sample ({x},{y})");
      }
  }

  [Test]
  [Category("Unit")]
  public void GivenAnEightBitEscapeTheDifferentialValueIsRestored() {
    // Escape symbol 0 (FF6B/16) with payload 0x80 is +124; luma 159, shown as 165.
    var bits = new MpegBitWriter();
    bits.WriteBits(0xFF6B, 16);
    bits.WriteBits(0x80, 8);
    bits.WriteBits(0xF0, 8);
    bits.WriteBits(63 - 21, 8);
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Packet(_Band(5, 32768, bits))), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo(165));
  }

  [Test]
  [Category("Unit")]
  public void GivenAGrayStreamOnlyLumaIsCoded() {
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream(flags: 0x100));
    Assert.That(decoder.TryDecode(new(0, _Packet(gray: true, lumaOffset: 136)), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo(138));
  }

  [Test]
  [Category("Unit")]
  public void GivenARectangleTheLumaOutsideItIsShifted() {
    // D7 x=16 y=0 w=16 h=16 n=2: everything but the bottom-right quarter is doubled (256 saturates to 255).
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    byte[] rectangle = [255, 255, 255, 255, 0xD7, 0, 0, 0, 13, 0, 16, 0, 0, 0, 16, 0, 16, 2];
    Assert.That(decoder.TryDecode(new(0, _Packet(extra: rectangle)), out var frame), Is.True);
    for (var y = 0; y < 32; ++y)
      for (var x = 0; x < 32; ++x)
        Assert.That(frame.PixelData[(y * 32 + x) * 3], Is.EqualTo(y >= 16 && x >= 16 ? 129 : 255), $"Sample ({x},{y})");
  }

  [Test]
  [Category("Unit")]
  public void GivenUnknownChunksTheyAreSkippedByTheirLength() {
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    byte[] text = [255, 255, 255, 255, 0xDD, 0, 0, 0, 8, 1, 2, 3, 4];
    Assert.That(decoder.TryDecode(new(0, _Packet(extra: text, lumaOffset: 136)), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo(138));
  }

  [Test]
  [Category("Unit")]
  public void GivenTwoFieldsTheSecondFillsTheOddLines() {
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream(height: 64, flags: 0x42));
    var packet = _Packet().Concat(_Packet(lumaOffset: 136, tag: 0xAB)).ToArray();
    // The first header's length field covers the whole packet.
    BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(16), packet.Length);
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    for (var y = 0; y < 64; ++y)
      Assert.That(frame.PixelData.AsSpan(y * 96, 96).ToArray(), Is.All.EqualTo((y & 1) == 0 ? 129 : 138), $"Line {y}");
  }

  [TestCase(0x06, 0, 0)]
  [TestCase(0x16, 129, 128)]
  [Category("Unit")]
  public void GivenOneFieldItFillsTheOddLinesAndTheOthersAreKeptOrInterpolated(int flags, int top, int even) {
    // With 0x10 the top line repeats the first field line, the others take (a >> 1) + (b >> 1) per byte.
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream(height: 64, flags: flags));
    Assert.That(decoder.TryDecode(new(0, _Packet()), out var frame), Is.True);
    for (var y = 0; y < 64; ++y)
      Assert.That(frame.PixelData.AsSpan(y * 96, 96).ToArray(), Is.All.EqualTo((y & 1) != 0 ? 129 : y == 0 ? top : even), $"Line {y}");
  }

  [Test]
  [Category("Unit")]
  public void GivenAnEmptyPacketThePreviousPictureRepeats() {
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Packet(lumaOffset: 136)), out var first), Is.True);
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out var repeated), Is.True);
    Assert.That(repeated.PixelData, Is.EqualTo(first.PixelData));
    Assert.That(decoder.TryDecode(new(0, _Packet()), out var next), Is.True);
    Assert.That(next.PixelData, Is.All.EqualTo(129));
  }

  [Test]
  [Category("Unit")]
  public void GivenARunBeyondTheBandItIsRefused() {
    // Ordinary run symbol 3 (F0/8) with an 8-bit extension of 255: 276 zeros in a 64-coefficient band.
    var bits = new MpegBitWriter();
    bits.WriteBits(0xF0, 8);
    bits.WriteBits(255, 8);
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(_Band(1, 32768, bits))), out _));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedOrForeignPacketsTheyAreRefused() {
    var decoder = MotionWaveletsVideoDecoder.Create(_Stream());
    var packet = _Packet();
    for (var length = 1; length < packet.Length; ++length) {
      var truncated = packet.AsSpan(0, length).ToArray();
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, truncated), out _), $"Length {length}");
    }
    var foreign = (byte[])packet.Clone();
    foreign[2] = 0;
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, foreign), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, "RIFF....AVI LIST"u8.ToArray()), out _));
  }

  [TestCase(2, 0, 1, 1, 16, 16)]
  [TestCase(1, 0, 1, 1, 16, 16)]
  [TestCase(6, 0, 1, 2, 16, 16)]
  [TestCase(6, 0, 0, 0, 16, 16)]
  [TestCase(6, 0, 5, 5, 320, 240)]
  [TestCase(6, 0, 1, 1, 12, 16)]
  [TestCase(6, 0, 1, 1, 16, 15)]
  [TestCase(6, 0x6, 1, 1, 16, 30)]
  [TestCase(6, 0, 1, 1, 8, 8)]
  [TestCase(6, 0, 4, 4, 72, 72)]
  [TestCase(6, 0, 1, 1, 100000, 16)]
  [Category("Unit")]
  public void GivenUnsupportedConfigurationItIsRefusedByName(int version, int flags, int vertical, int horizontal, int width, int height)
    => Assert.Throws<NotSupportedException>(() => MotionWaveletsVideoDecoder.Create(
      _Stream(version: version, flags: flags, levels: vertical, horizontal: horizontal, width: width, height: height)));

  [Test]
  [Category("Unit")]
  public void GivenAnImpossibleVersionOrLengthItIsRefused() {
    Assert.Throws<InvalidDataException>(() => MotionWaveletsVideoDecoder.Create(_Stream(version: 7)));
    var shortened = _WithConfiguration(_Stream().CodecPrivateData[..60].ToArray());
    Assert.Throws<InvalidDataException>(() => MotionWaveletsVideoDecoder.Create(shortened));
  }

  [Test]
  [Category("Unit")]
  public void GivenDamagedPacketsTheyAreRefusedWithoutRunawayWork() {
    var encoder = MotionWaveletsVideoEncoder.Create(new() { Index = 0, Kind = MediaStreamKind.Video, Width = 80, Height = 60 });
    var stream = encoder.DescribeStream();
    Assert.That(encoder.TryEncode(MotionWaveletsVideoEncoderTests.Pattern(80, 60), null, out var packet), Is.True);
    MalformedInputProbe.Run(packet.Data.ToArray(), bytes => MotionWaveletsVideoDecoder.Create(stream).TryDecode(new(0, bytes), out _));
    MalformedInputProbe.Run(stream.CodecPrivateData.ToArray(), bytes => {
      var decoder = MotionWaveletsVideoDecoder.Create(_WithConfiguration(bytes));
      decoder.TryDecode(packet, out _);
    }, seed: 2);
  }

  private static MediaStreamInfo _WithConfiguration(byte[] data) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MWV1"), CodecPrivateData = data,
  };

  private static MediaStreamInfo _Stream(string tag = "MWV1", bool avi = false, int version = 6, int flags = 0, int levels = 2,
    int? horizontal = null, int width = 32, int height = 32) {
    var data = new byte[avi ? 104 : 64];
    if (avi) {
      BinaryPrimitives.WriteInt32LittleEndian(data, 104);
      BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), width);
      BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), height);
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 1);
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), 24);
      "MWV1"u8.CopyTo(data.AsSpan(16));
    }
    var extra = data.AsSpan(avi ? 40 : 0);
    BinaryPrimitives.WriteInt32BigEndian(extra, 64);
    BinaryPrimitives.WriteInt32BigEndian(extra[4..], 7);
    BinaryPrimitives.WriteInt32BigEndian(extra[8..], version);
    BinaryPrimitives.WriteInt32BigEndian(extra[12..], width);
    BinaryPrimitives.WriteInt32BigEndian(extra[16..], height);
    BinaryPrimitives.WriteUInt16BigEndian(extra[22..], 24);
    BinaryPrimitives.WriteInt32BigEndian(extra[48..], flags);
    BinaryPrimitives.WriteUInt16BigEndian(extra[52..], (ushort)levels);
    BinaryPrimitives.WriteUInt16BigEndian(extra[54..], (ushort)(horizontal ?? levels));
    for (var i = 56; i < 64; i += 2)
      BinaryPrimitives.WriteUInt16BigEndian(extra[i..], (ushort)Math.Max(levels - 1, 0));
    return new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag), Width = width, Height = height, CodecPrivateData = data,
    };
  }

  private static byte[] _Band(int mode, uint quantiser, MpegBitWriter bits) {
    var band = new byte[5];
    band[0] = (byte)mode;
    BinaryPrimitives.WriteUInt32BigEndian(band.AsSpan(1), quantiser);
    return [.. band, .. bits.ToArray()];
  }

  /// <summary>A version 6 picture of 32x32 with two levels; every band absent except an optional one.</summary>
  private static byte[] _Packet(byte[]? band = null, int bandIndex = 0, int lumaOffset = 128, bool gray = false,
    byte[]? extra = null, int tag = 0xAA) {
    var bytes = new List<byte> { 255, 255, 255, 255, (byte)tag };
    var length = 4 + (gray ? 2 : 6) + 1 + (tag == 0xAA ? 4 : 0);
    bytes.AddRange([0, 0, 0, (byte)length, (byte)(lumaOffset >> 8), (byte)lumaOffset]);
    if (!gray)
      bytes.AddRange([0, 128, 0, 128]);
    bytes.Add(0);
    var lengthAt = bytes.Count;
    if (tag == 0xAA)
      bytes.AddRange([0, 0, 0, 0]);
    if (extra != null)
      bytes.AddRange(extra);
    var bands = gray ? 7 : 15;
    for (var i = 0; i < bands; ++i) {
      bytes.AddRange([255, 255, 255, 255, 0xD1]);
      bytes.AddRange(i == bandIndex && band != null ? band : [0]);
    }
    var packet = bytes.ToArray();
    if (tag == 0xAA)
      BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(lengthAt), packet.Length);
    return packet;
  }
}
