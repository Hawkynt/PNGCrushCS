using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class TrueMotion2RtVideoCodecTests {

  [Test]
  [Category("Unit")]
  [TestCase(2, 2, false)]
  [TestCase(3, 6, false)]
  [TestCase(4, 8, false)]
  [TestCase(2, 2, true)]
  [TestCase(3, 6, true)]
  [TestCase(4, 8, true)]
  public void GivenConstantPositiveDeltas_AllModesReconstructAndCorrectThePlanes(int bits, int code, bool half) {
    var decoder = TrueMotion2RtVideoDecoder.Create(_Stream(4, 4));
    var packet = _Packet(4, 4, bits, code, half);
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    byte[] full = [6, 54, 102, 149, 54, 149, 245, 255, 102, 245, 255, 255, 149, 255, 255, 255, 168, 168];
    byte[] scaled = [6, 6, 54, 54, 54, 54, 149, 149, 102, 102, 245, 245, 149, 149, 255, 255, 168, 168];
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv410P8));
    Assert.That(frame.PixelData, Is.EqualTo(half ? scaled : full));
  }

  [Test]
  [Category("Unit")]
  public void GivenAnOddWidth_TheLastLumaSampleAndChromaEdgeExist() {
    var decoder = TrueMotion2RtVideoDecoder.Create(_Stream(5, 4));
    Assert.That(decoder.TryDecode(new(0, _Packet(5, 4, 4, 8, true)), out var frame), Is.True);
    Assert.That(frame.GetPlaneData(0)[4], Is.EqualTo(102));
    Assert.That(frame.GetPlaneData(1).ToArray(), Is.EqualTo(new byte[] { 168, 168 }));
    Assert.That(frame.GetPlaneData(2).ToArray(), Is.EqualTo(new byte[] { 168, 168 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedAndInvalidPackets_RefuseThemWithoutState() {
    var decoder = TrueMotion2RtVideoDecoder.Create(_Stream(4, 4));
    var packet = _Packet(4, 4, 4, 8, false);
    for (var length = 1; length <= TrueMotion2RtFormat.HeaderSize; ++length)
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, packet[..length]), out _), $"length {length}");
    var oversized = _Packet(4, 4, 4, 8, false);
    oversized[9] ^= 0xFF; // width becomes 0xFFFB: far more indices than 32 per packet byte
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, oversized), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(4, 4, 1, 0, false)), out _));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    Assert.That(decoder.TryDecode(new(0, packet), out _), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenAPayloadShortOfItsLastBytes_MissingIndicesReadAsZeroBitsAsInFFmpeg() {
    // tr20_mid.avi from the FFmpeg FATE suite carries one byte fewer than its indices need.
    var decoder = TrueMotion2RtVideoDecoder.Create(_Stream(8, 8));
    var packet = _Packet(8, 8, 3, 0xB6, false);
    for (var cut = 1; cut <= 4; ++cut) {
      var padded = (byte[])packet.Clone();
      Array.Clear(padded, padded.Length - cut, cut);
      Assert.That(decoder.TryDecode(new(0, packet[..^cut]), out var shortened), Is.True);
      Assert.That(decoder.TryDecode(new(0, padded), out var reference), Is.True);
      Assert.That(shortened.PixelData, Is.EqualTo(reference.PixelData), $"cut {cut}");
    }
  }

  [Test]
  [Category("Unit")]
  [TestCase(1, 1)]
  [TestCase(5, 9)]
  [TestCase(16, 16)]
  [TestCase(1920, 1080)]
  public void GivenNativePictures_TheWriterEmitsIndependentRegisteredKeyFrames(int width, int height) {
    var stream = _Stream(width, height);
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
    Assert.That(VideoFormatRegistry.CanEncode(stream), Is.True);
    var encoder = TrueMotion2RtVideoEncoder.Create(stream);
    var source = new RawImage {
      Width = width, Height = height, Format = PixelFormat.Yuv410P8,
      PixelData = new byte[width * height + 2 * ((width + 3) / 4) * ((height + 3) / 4)],
    };
    Array.Fill(source.PixelData, (byte)128);
    Assert.That(encoder.TryEncode(source, 7, out var first), Is.True);
    Assert.That(encoder.TryEncode(source, 8, out var second), Is.True);
    Assert.That(first.IsKeyFrame && second.IsKeyFrame, Is.True);
    Assert.That(first.PresentationTimestamp, Is.EqualTo(7));
    Assert.That(first.Data.ToArray(), Is.EqualTo(second.Data.ToArray()));
    var decoder = VideoFormatRegistry.CreateDecoder(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(second, out var decoded), Is.True);
    Assert.That(decoded.PixelData.Length, Is.EqualTo(source.PixelData.Length));
    Assert.That(decoded.PixelData.All(value => Math.Abs(value - 128) <= 24), Is.True);
  }

  internal static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("TR20"),
    Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };

  private static byte[] _Packet(int width, int height, int bits, int code, bool half) {
    var step = half ? 2 : 1;
    var count = ((width + step - 1) / step) * height + 2 * ((width / 4 + step - 1) / step) * (height / 4);
    var result = new byte[14 + (count * bits + 7) / 8];
    result[0] = 0x41;
    byte[] header = [0x11, (byte)bits, 5, (byte)(half ? 1 : 0), 0, 0, 0, 0, 0];
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(5), (ushort)height);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(7), (ushort)width);
    for (var i = 9; i > 0; --i)
      result[i] = (byte)(header[i - 1] ^ result[i + 1]);
    for (var i = 0; i < count; ++i)
      for (var bit = 0; bit < bits; ++bit)
        if ((code & (1 << bit)) != 0) {
          var at = i * bits + bit;
          result[14 + at / 8] |= (byte)(1 << (at % 8));
        }
    return result;
  }
}
