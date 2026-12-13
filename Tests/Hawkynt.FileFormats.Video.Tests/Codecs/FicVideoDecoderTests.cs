using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class FicVideoDecoderTests {

  [Test]
  [Category("Unit")]
  public void ZeroIntraPictureIsRegisteredAndDecoded() {
    var stream = _Stream(16, 16);
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
    var decoder = FicVideoDecoder.Create(stream);
    Assert.That(decoder.TryDecode(new(0, _Packet([0, 0, 0, 0, 0, 0])), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    Assert.That(frame.PixelData, Is.EqualTo(Enumerable.Repeat((byte)0, 384).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void SkipsAndRepeatPreservePreviousPicture() {
    var decoder = FicVideoDecoder.Create(_Stream(16, 16));
    // First block: count 1, signed Exp-Golomb +8 (000010000); five neutral blocks.
    Assert.That(decoder.TryDecode(new(0, _Packet([1, 0x08, 0, 0, 0, 0, 0, 0])), out var first), Is.True);
    Assert.That(decoder.TryDecode(new(0, _Packet([0xFC, 0])), out var second), Is.True);
    var repeat = _Packet([0, 0]);
    repeat[17] = 1;
    Assert.That(decoder.TryDecode(new(0, repeat), out var third), Is.True);
    Assert.That(first.PixelData[0], Is.EqualTo(1));
    Assert.That(second.PixelData, Is.EqualTo(first.PixelData));
    Assert.That(third.PixelData, Is.EqualTo(first.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void PaddedPictureIsCropped() {
    var decoder = FicVideoDecoder.Create(_Stream(10, 6));
    Assert.That(decoder.TryDecode(new(0, _Packet([0, 0, 0, 0, 0, 0])), out var frame), Is.True);
    Assert.That(frame.Width, Is.EqualTo(10));
    Assert.That(frame.Height, Is.EqualTo(6));
    Assert.That(frame.PixelData, Is.EqualTo(Enumerable.Repeat((byte)0, 90).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void InvalidPacketsDoNotReplaceReference() {
    var decoder = FicVideoDecoder.Create(_Stream(16, 16));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet([0xFC, 0])), out _));
    Assert.That(decoder.TryDecode(new(0, _Packet([0, 0, 0, 0, 0, 0])), out var first), Is.True);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet([65, 0])), out _));
    var invalid = _Packet([0, 0, 0, 0, 0, 0]);
    BinaryPrimitives.WriteUInt32BigEndian(invalid.AsSpan(27), 999);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, invalid), out _));
    Assert.That(decoder.TryDecode(new(0, _Packet([0xFC, 0])), out var second), Is.True);
    Assert.That(second.PixelData, Is.EqualTo(first.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void CursorDoesNotBecomePartOfThePrediction() {
    var decoder = FicVideoDecoder.Create(_Stream(32, 32));
    var without = FicVideoDecoder.Create(_Stream(32, 32), skipCursor: true);
    var packet = new byte[27 + 4128 + 4 + 24];
    _Packet(new byte[24]).AsSpan(0, 27).CopyTo(packet);
    packet[24] = 0;
    packet[25] = 16;
    packet[26] = 32;
    packet[37] = packet[39] = 32;
    packet.AsSpan(59, 4096).Fill(255);
    Assert.That(decoder.TryDecode(new(0, packet), out var painted), Is.True);
    Assert.That(without.TryDecode(new(0, packet), out var clean), Is.True);
    Assert.That(painted.PixelData[0], Is.GreaterThan(clean.PixelData[0]));
    Assert.That(decoder.TryDecode(new(0, _Packet([255, 255, 255, 0])), out var skipped), Is.True);
    Assert.That(skipped.PixelData, Is.EqualTo(clean.PixelData));
  }

  [TestCase(1, 1)]
  [TestCase(17, 15)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void IntraPictureHasExactlyTheVisiblePlaneSizes(int width, int height) {
    var decoder = FicVideoDecoder.Create(_Stream(width, height));
    var blocks = ((width + 15) / 16) * ((height + 15) / 16) * 6;
    Assert.That(decoder.TryDecode(new(0, _Packet(new byte[blocks])), out var image), Is.True);
    Assert.That(image.PixelData.Length, Is.EqualTo(width * height + 2 * ((width + 1) / 2) * ((height + 1) / 2)));
  }

  [Test]
  [Category("Unit")]
  public void TwoSlicesDecodeAtTheirOwnVerticalOffsets() {
    var packet = new byte[35 + 6 + 8];
    _Packet([]).AsSpan(0, 27).CopyTo(packet);
    packet[13] = 2;
    BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(31), 6);
    // Second slice starts with a DC coefficient of +8, which reconstructs to 1.
    packet[41] = 1;
    packet[42] = 8;
    var decoder = FicVideoDecoder.Create(_Stream(16, 32));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData[0], Is.Zero);
    Assert.That(frame.PixelData[16 * 16], Is.EqualTo(1));
    Assert.That(frame.PixelData[16 * 16 + 8], Is.Zero);
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out var repeated), Is.True);
    Assert.That(repeated.PixelData, Is.EqualTo(frame.PixelData));
  }

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FICV"), Width = width, Height = height,
  };

  private static byte[] _Packet(byte[] slice) {
    var packet = new byte[31 + slice.Length];
    new byte[] { 0, 0, 1, 70, 73, 67, 86 }.CopyTo(packet, 0);
    packet[13] = packet[23] = 1;
    slice.CopyTo(packet, 31);
    return packet;
  }
}
