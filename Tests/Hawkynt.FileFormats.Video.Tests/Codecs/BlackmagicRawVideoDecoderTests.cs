using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class BlackmagicRawVideoDecoderTests {
  [TestCase("braw")]
  [TestCase("brxq")]
  [TestCase("brst")]
  [TestCase("brvn")]
  [TestCase("brs2")]
  [TestCase("brxh")]
  [Category("Unit")]
  public void GivenKnownVideoTag_RegistrySelectsDecoder(string tag) {
    var stream = _Stream(tag);
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
    Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<BlackmagicRawVideoDecoder>());
  }

  [TestCase(1)]
  [TestCase(2)]
  [Category("Unit")]
  public void GivenZeroCoefficients_DecodesMidpointMosaic(int version) {
    var decoder = BlackmagicRawVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Packet(version)), out var frame), Is.True);
    Assert.That(frame.Width, Is.EqualTo(16));
    Assert.That(frame.Height, Is.EqualTo(8));
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Cfa16));
    Assert.That(frame.CfaInfo, Is.EqualTo(new RawCfaInfo(RawCfaPattern.Rggb, 12)));
    for (var i = 0; i < frame.PixelData.Length; i += 2)
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(i)), Is.EqualTo(2048));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedTile_RefusesRatherThanReadingPadding() {
    var data = _Packet(1);
    Array.Resize(ref data, data.Length - 1);
    _U32(data, 0x104, data.Length - 0x100);
    var decoder = BlackmagicRawVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, data), out _));
  }

  [Test]
  [Category("Unit")]
  public void GivenOffsetIntoHeader_Refuses() {
    var data = _Packet(1);
    _U32(data, 0x180, 0);
    var decoder = BlackmagicRawVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, data), out _));
  }

  [Test]
  [Category("Unit")]
  public void GivenUnknownVersion_RefusesByName() {
    var decoder = BlackmagicRawVideoDecoder.Create(_Stream());
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, _Packet(3)), out _));
  }

  [Test]
  [Category("Unit")]
  public void GivenEmptyPacket_ReturnsNoPicture() {
    var decoder = BlackmagicRawVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void GivenOtherTagOrAudio_DoesNotClaimStream() {
    Assert.That(BlackmagicRawVideoDecoder.Accepts(_Stream("jpeg")), Is.False);
    Assert.That(BlackmagicRawVideoDecoder.Accepts(new() {
      Index = 0, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("braw"),
    }), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void GivenTwoTiles_DcPredictionResetsAndRedDifferenceOnlyAffectsRedSites() {
    var data = _Packet(2);
    Array.Resize(ref data, 0x130A);
    _U32(data, 0x104, data.Length - 0x100);
    data[0x10A] = 2;
    _U16(data, 0x10C, 32);
    _U16(data, 0x142, 16);
    _U32(data, 0x184, 0x1206);
    _U16(data, 0x1180, 64);
    _U16(data, 0x1200, 64);
    // DC +8 in the first brightness and second difference blocks; other DC deltas zero.
    _Bits(data.AsSpan(0x1300, 6), "10110001010" + "001010" + "001010" + "10110001010" + "00000000");
    _Bits(data.AsSpan(0x1306, 4), "00101000101000101000101000000000");
    var decoder = BlackmagicRawVideoDecoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("braw"),
    });
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    for (var y = 0; y < 8; ++y)
      for (var x = 0; x < 32; ++x) {
        var expected = x >= 16 ? 2048 : (x % 2 == 0 && y % 2 == 0 ? 2072 : 2056);
        Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan((y * 32 + x) * 2)), Is.EqualTo(expected), $"({x},{y})");
      }
    Assert.That(decoder.TryDecode(new(0, _Packet(1)), out var next), Is.True);
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(next.PixelData), Is.EqualTo(2048));
  }

  [Test]
  [Category("Unit")]
  public void GivenAcCoefficient_DecodesSpatialVariation() {
    var data = _Packet(1);
    Array.Resize(ref data, 0x1305);
    _U32(data, 0x104, data.Length - 0x100);
    _U16(data, 0x1182, 512);
    // DC zero, AC run zero with +1 magnitude, EOB, then three zero blocks and side byte.
    _Bits(data.AsSpan(0x1300), "000011010" + "001010001010001010" + "00000000");
    var decoder = BlackmagicRawVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData), Is.EqualTo(2059));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(14)), Is.EqualTo(2037));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(16)), Is.EqualTo(2048));
  }

  [Test]
  [Category("Unit")]
  public void GivenBrawTag_NoEncoderIsRegistered()
    => Assert.That(VideoFormatRegistry.CanEncode(_Stream()), Is.False);

  [Test]
  [Category("Unit")]
  public void GivenPacket_DecodedPlanesPreserveMetadataAndSideByte() {
    var data = _Packet(2);
    data[8] = 0xD5;
    data[0x1303] = 0xA7;
    var decoder = BlackmagicRawVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecodeSensorPlanes(new(0, data), out var planes), Is.True);
    Assert.That(planes.Width, Is.EqualTo(16));
    Assert.That(planes.Height, Is.EqualTo(8));
    Assert.That(planes.Brightness.Length, Is.EqualTo(128));
    Assert.That(planes.BlueDifference.Length, Is.EqualTo(32));
    Assert.That(planes.RedDifference.Length, Is.EqualTo(32));
    Assert.That(planes.Brightness, Is.All.EqualTo(2048));
    Assert.That(planes.BlueDifference, Is.All.EqualTo(2048));
    Assert.That(planes.RedDifference, Is.All.EqualTo(2048));
    Assert.That(planes.MetadataBox, Is.EqualTo(data[..0x100]));
    Assert.That(planes.MacroblockSideBytes, Is.EqualTo(new byte[] { 0xA7 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenLargePositiveDc_ClipsBiasedCoefficientRatherThanWrapping() {
    var data = _Packet(1);
    Array.Resize(ref data, 0x1306);
    _U32(data, 0x104, data.Length - 0x100);
    _U16(data, 0x1180, 32768);
    // DC +8, then zero differences; biased DC exceeds signed 16-bit and saturates.
    _Bits(data.AsSpan(0x1300), "10110001010" + "001010001010001010" + "00000000");
    var decoder = BlackmagicRawVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecodeSensorPlanes(new(0, data), out var planes), Is.True);
    Assert.That(planes.Brightness, Is.All.EqualTo(4095));
  }

  private static void _Bits(Span<byte> destination, string bits) {
    destination.Clear();
    for (var i = 0; i < bits.Length; ++i)
      if (bits[i] == '1')
        destination[i / 8] |= (byte)(1 << (7 - i % 8));
  }

  private static MediaStreamInfo _Stream(string tag = "braw") => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag), Width = 16, Height = 8,
  };

  private static byte[] _Packet(int version) {
    var data = new byte[0x1304];
    _U32(data, 0, 0x100);
    "bmdf"u8.CopyTo(data.AsSpan(4));
    "braw"u8.CopyTo(data.AsSpan(0x100));
    _U32(data, 0x104, data.Length - 0x100);
    data[0x108] = (byte)version;
    data[0x10A] = data[0x10B] = 1;
    _U16(data, 0x10C, 16);
    _U16(data, 0x10E, 8);
    _U16(data, 0x110, 8);
    _U16(data, 0x140, 16);
    _U32(data, 0x180, 0x1200);
    for (var i = 0; i < 96; ++i)
      _U16(data, 0x1180 + 2 * i, 1);
    // Four blocks of DC zero (00), EOB (1010), followed by eight side bits.
    data[0x1300] = 0x28;
    data[0x1301] = 0xA2;
    data[0x1302] = 0x8A;
    return data;
  }

  private static void _U32(byte[] data, int offset, int value)
    => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), (uint)value);

  private static void _U16(byte[] data, int offset, int value)
    => BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset), (ushort)value);
}
