using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class CDToonsVideoTests {

  private static MediaStreamInfo _Stream(int width = 3, int height = 1) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("QkBk"),
    Width = width, Height = height, BitsPerPixel = 8, TimeBase = new Rational(1, 25),
  };

  [Test]
  [Category("Unit")]
  public void GivenBackgroundAndSprite_WhenDecoded_ThenOnlyRepeatedZeroIsTransparent() {
    var decoder = CDToonsVideoDecoder.Create(_Stream());
    var data = _Packet(1, 1, true, true, 0x80, 0, 1, 2, 0);
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Indexed8));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 1, 2, 0 }));
    Assert.That(frame.Palette![3], Is.EqualTo(17));
    Assert.That(frame.AlphaTable![0], Is.Zero);
    Assert.That(frame.AlphaTable[1], Is.EqualTo(255));
  }

  [Test]
  [Category("Unit")]
  public void GivenPaletteChange_WhenDecoded_ThenRetainedIndicesAreRecoloredWithoutMutatingPriorFrame() {
    var decoder = CDToonsVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, _Packet(1, 1, true, true, 0x82, 2)), out var first);
    decoder.TryDecode(new(0, _Packet(2, 2, false, false)), out var second);
    Assert.That(second.PixelData, Is.EqualTo(new byte[] { 2, 2, 2 }));
    Assert.That(first.Palette![3], Is.EqualTo(17));
    Assert.That(second.Palette![3], Is.EqualTo(34));
    decoder.TryDecode(new(0, Array.Empty<byte>()), out var repeated);
    Assert.That(repeated.Palette, Is.EqualTo(second.Palette));
    Assert.That(repeated.PixelData, Is.EqualTo(second.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedDefinition_WhenDecoded_ThenInvalidDataIsReported() {
    var decoder = CDToonsVideoDecoder.Create(_Stream());
    var packet = _Packet(1, 1, true, true, 0x82, 2);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, packet[..^1]), out _));
    Assert.Throws<InvalidDataException>(() => CDToonsVideoDecoder.Create(_Stream()).TryDecode(new(0, new byte[43]), out _));
  }

  [Test]
  [Category("Unit")]
  public void GivenQkBk_WhenRegistered_ThenDecoderIsAvailable() {
    Assert.That(VideoFormatRegistry.CanDecode(_Stream()), Is.True);
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream()), Is.InstanceOf<CDToonsVideoDecoder>());
  }

  [TestCase(1, 1)]
  [TestCase(3, 5)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void GivenRepresentablePixels_WhenEncoded_ThenEveryPacketIsIndependentlyDecodable(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = CDToonsVideoEncoder.Create(stream);
    var decoder = CDToonsVideoDecoder.Create(encoder.DescribeStream());
    for (var n = 0; n < 3; ++n) {
      var pixels = new byte[width * height * 4];
      for (var i = 0; i < pixels.Length; i += 4) {
        pixels[i] = (byte)((i / 4 + n) % 3 * 70);
        pixels[i + 1] = (byte)(n * 20);
        pixels[i + 3] = 255;
      }
      var frame = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = pixels };
      Assert.That(encoder.TryEncode(frame, n, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.ToRgba32(), Is.EqualTo(pixels));
      Assert.That(CDToonsVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var sought), Is.True);
      Assert.That(sought.ToRgba32(), Is.EqualTo(pixels));
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenClippedSprite_WhenDecoded_ThenOnlyVisibleIndicesChange() {
    var decoder = CDToonsVideoDecoder.Create(_Stream());
    var packet = _Packet(1, 1, true, true, 2, 4, 5, 6);
    _Word(packet, 58, ushort.MaxValue); // signed left = -1
    decoder.TryDecode(new(0, packet), out var frame);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 5, 6, 1 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenEmbeddedDiff_WhenDecoded_ThenTheRectangleChangesThePreviousCanvas() {
    var decoder = CDToonsVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, _Packet(1, 1, true, true, 0x82, 2)), out _);
    var packet = new byte[44 + 8 + 10 + 16 + 4 + 4];
    _Word(packet, 2, 2);
    _Word(packet, 30, 44);
    _Dword(packet, 44, 0x44696666);
    _Dword(packet, 48, (uint)(packet.Length - 44));
    _Word(packet, 52, 1);
    _Word(packet, 64, 1); // left
    _Dword(packet, 70, 12); // 8-byte overhead, 4 row bytes
    _Word(packet, 74, 1);
    _Word(packet, 76, 1);
    _Word(packet, 82, 2);
    packet[84] = 0x80;
    packet[85] = 7;
    decoder.TryDecode(new(0, packet), out var frame);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 2, 7, 2 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenUnrepresentableAlpha_WhenEncoded_ThenItIsRefused() {
    var encoder = CDToonsVideoEncoder.Create(_Stream(1, 1));
    var frame = new RawImage { Width = 1, Height = 1, Format = PixelFormat.Rgba32, PixelData = [1, 2, 3, 128] };
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(frame, 0, out _));
  }

  // Hand-built records, not produced by the writer under test.
  private static byte[] _Packet(ushort frame, ushort palette, bool clear, bool sprite, params byte[] row) {
    var placements = clear ? (sprite ? 2 : 1) : 0;
    var offset = 44 + placements * 10;
    var data = new byte[offset + 14 + 1536 + (sprite ? 14 + 14 + 2 + row.Length + 4 : 0)];
    _Word(data, 0, 9);
    _Word(data, 2, frame);
    data[7] = 1;
    _Word(data, 28, (ushort)(sprite ? 2 : 1));
    _Word(data, 30, (ushort)offset);
    data[34] = (byte)placements;
    _Word(data, 36, palette);
    if (sprite) {
      _Word(data, 54, 3);
      _Word(data, 60, 1);
      _Word(data, 62, 3);
    }
    _Word(data, offset, palette);
    _Dword(data, offset + 4, 1550);
    _Word(data, offset + 10, frame);
    data[offset + 14 + 6] = (byte)(palette * 17);
    offset += 1550;
    if (sprite) {
      _Word(data, offset, 3);
      _Dword(data, offset + 4, (uint)(14 + 14 + 2 + row.Length + 4));
      _Word(data, offset + 10, frame);
      _Word(data, offset + 14, 1);
      _Word(data, offset + 16, 3);
      _Word(data, offset + 28, (ushort)row.Length);
      row.CopyTo(data, offset + 30);
    }
    return data;
  }

  private static void _Word(byte[] data, int offset, ushort value)
    => BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset), value);

  private static void _Dword(byte[] data, int offset, uint value)
    => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
}
