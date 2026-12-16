using System;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class AjpgVideoCodecTests {
  private static MediaStreamInfo _Stream(int width = 16, int height = 16, string tag = "AJPG") => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
    Width = width, Height = height, FrameRate = new(22, 1), TimeBase = new(1, 22),
  };

  [TestCase("AJPG", true)]
  [TestCase("ajpg", true)]
  [TestCase("MJPG", false)]
  [TestCase("JPEG", false)]
  [Category("Unit")]
  public void OnlyAjpgVideoIsAccepted(string tag, bool expected) =>
    Assert.That(AjpgVideoDecoder.Accepts(_Stream(tag: tag)), Is.EqualTo(expected));

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(3)]
  [Category("Unit")]
  public void LegacyFourPlanePacketDecodesAtFullSize(int pattern) {
    var decoder = AjpgVideoDecoder.Create(_Stream());
    var data = _NeutralPacket((byte)pattern);
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(16));
      Assert.That(frame.Height, Is.EqualTo(16));
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgb24));
      Assert.That(frame.PixelData, Is.All.EqualTo((byte)128));
    });
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    Assert.That(AjpgVideoDecoder.Create(_Stream()).TryDecode(new(0, data), out var sought), Is.True);
    Assert.That(sought.PixelData, Is.EqualTo(frame.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void LegacyNonSquareDimensionsArePreserved() {
    var decoder = AjpgVideoDecoder.Create(_Stream(16, 10));
    Assert.That(decoder.TryDecode(new(0, _NeutralPacket(0, 16, 10)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(16));
      Assert.That(frame.Height, Is.EqualTo(10));
    });
  }

  [Test]
  [Category("Unit")]
  public void NormalizedFourPlaneHeaderStoresHalfTheOutputDimensions() {
    var decoder = AjpgVideoDecoder.Create(_Stream(16, 10));
    Assert.That(decoder.TryDecode(new(0, _NeutralNormalizedPacket()), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(16));
      Assert.That(frame.Height, Is.EqualTo(10));
      Assert.That(frame.PixelData, Is.All.EqualTo((byte)128));
    });
  }

  [Test]
  [Category("Unit")]
  public void BytesBeforeSoiAreIgnored() {
    var packet = new byte[] { 0x41, 0x4A, 0x50, 0x47 }.Concat(_NeutralPacket(0)).ToArray();
    Assert.That(AjpgVideoDecoder.Create(_Stream()).TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.Width, Is.EqualTo(16));
    Assert.That(frame.Height, Is.EqualTo(16));
  }

  [Test]
  [Category("Unit")]
  public void MalformedPacketsAreRefused() {
    var decoder = AjpgVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 255, 216, 255, 192, 0, 20 }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _NeutralPacket(0)[..^2]), out _));
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, _NeutralPacket(4)), out _));
  }

  [Test]
  [Category("Unit")]
  public void OrdinaryJpegMatchesMotionJpeg() {
    var encoder = MotionJpegVideoEncoder.Create(_Stream());
    Assert.That(encoder.TryEncode(_Neutral(16, 16), 0, out var packet), Is.True);
    Assert.That(MotionJpegDecoder.Create(_Stream()).TryDecode(packet, out var expected), Is.True);
    Assert.That(AjpgVideoDecoder.Create(_Stream()).TryDecode(packet, out var actual), Is.True);
    Assert.That(actual.PixelData, Is.EqualTo(expected.PixelData));
  }

  [TestCase(2, 2)]
  [TestCase(18, 22)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void EncodedNeutralFramesAreIndependentKeyFrames(int width, int height) {
    var encoder = AjpgVideoEncoder.Create(_Stream(width, height));
    Assert.That(encoder.TryEncode(_Neutral(width, height), 12, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(encoder.DescribeStream().Codec, Is.EqualTo(CodecTag.FromCharacters("AJPG")));
    Assert.That(AjpgVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var decoded), Is.True);
    Assert.Multiple(() => {
      Assert.That(decoded.Width, Is.EqualTo(width));
      Assert.That(decoded.Height, Is.EqualTo(height));
      Assert.That(decoded.PixelData.All(v => Math.Abs(v - 128) <= 3), Is.True);
    });
  }

  [TestCase(3, 2)]
  [TestCase(2, 3)]
  [Category("Unit")]
  public void OddDimensionsAreRefused(int width, int height) =>
    Assert.Throws<NotSupportedException>(() => AjpgVideoEncoder.Create(_Stream(width, height)));

  [TestCase(VideoFormat.Avi)]
  [TestCase(VideoFormat.Mp4)]
  [TestCase(VideoFormat.Matroska)]
  [Category("Unit")]
  public void EncodedPacketSurvivesContainerAndRegistry(VideoFormat format) {
    var encoder = VideoFormatRegistry.CreateEncoder(_Stream());
    Assert.That(encoder.TryEncode(_Neutral(16, 16), 0, out var packet), Is.True);
    var file = VideoFormatRegistry.Mux(format, [encoder.DescribeStream()], [packet]);
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("AJPG")));
    Assert.That(packets, Has.Length.EqualTo(1));
    Assert.That(packets[0].Data.ToArray(), Is.EqualTo(packet.Data.ToArray()));
    Assert.That(VideoFormatRegistry.CreateDecoder(stream).TryDecode(packets[0], out var decoded), Is.True);
    Assert.That(decoded.PixelData.All(v => Math.Abs(v - 128) <= 3), Is.True);
  }

  private static RawImage _Neutral(int width, int height) => new() {
    Width = width, Height = height, Format = PixelFormat.Rgb24,
    PixelData = Enumerable.Repeat((byte)128, width * height * 3).ToArray(),
  };

  private static byte[] _NeutralPacket(byte pattern, int width = 16, int height = 16) => [
    0xFF, 0xD8,
    0xFF, 0xE1, 0, 14, .. "EPJPGBYR"u8, 0, pattern, 0, 0,
    0xFF, 0xDB, 0, 67, 0, .. Enumerable.Repeat((byte)1, 64),
    0xFF, 0xC0, 0, 20, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 4,
    1, 0x22, 0, 2, 0x22, 0, 3, 0x22, 0, 4, 0x22, 0,
    0xFF, 0xDA, 0, 14, 4, 1, 0, 2, 0, 3, 0, 4, 0, 0, 63, 0,
    // Four blocks: DC category 0 (00), AC EOB (1010) from Annex K luminance tables.
    0x28, 0xA2, 0x8A, 0xFF, 0xD9,
  ];

  private static byte[] _NeutralNormalizedPacket() => [
    0xFF, 0xD8,
    0xFF, 0xE1, 0, 14, .. "EPJPGBYR"u8, 0, 0, 0, 0,
    0xFF, 0xDB, 0, 67, 0, .. Enumerable.Repeat((byte)1, 64),
    0xFF, 0xC0, 0, 20, 8, 0, 5, 0, 8, 4,
    1, 0x11, 0, 2, 0x11, 0, 3, 0x11, 0, 4, 0x11, 0,
    0xFF, 0xDA, 0, 14, 4, 1, 0, 2, 0, 3, 0, 4, 0, 0, 63, 0,
    // Four blocks: DC category 0 (00), AC EOB (1010) from Annex K luminance tables.
    0x28, 0xA2, 0x8A, 0xFF, 0xD9,
  ];
}
