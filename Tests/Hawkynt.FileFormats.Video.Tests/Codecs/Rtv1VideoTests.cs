using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class Rtv1VideoTests {
  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("RTV1"),
    Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };

  private static byte[] _Packet(int width, int height, uint flags, params byte[] body) {
    var data = new byte[Math.Max(22, 16 + body.Length)];
    "DXT1"u8.CopyTo(data);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), flags);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), width);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), height);
    body.CopyTo(data, 16);
    return data;
  }

  [Test]
  public void SolidAndRunCrossBlockRows() {
    var decoder = Rtv1VideoDecoder.Create(_Stream(8, 8));
    var packet = _Packet(8, 8, 1, 0, 248, 0, 248, 0, 0, 3, 0);
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Bgr24));
    for (var i = 0; i < frame.PixelData.Length; i += 3)
      Assert.That(frame.PixelData.AsSpan(i, 3).ToArray(), Is.EqualTo(new byte[] { 255, 0, 0 }));
  }

  [Test]
  public void PunchThroughIsBlackAndEndpointsUseBgrOrder() {
    var decoder = Rtv1VideoDecoder.Create(_Stream(4, 4));
    var packet = _Packet(4, 4, 0, 31, 0, 0, 248, 228, 228, 228, 228);
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData.Take(12), Is.EqualTo(new byte[] { 0, 0, 255, 255, 0, 0, 127, 0, 127, 0, 0, 0 }));
  }

  [Test]
  public void OddDimensionsCropTheTopLeftOfThePaddedPicture() {
    var body = new byte[52];
    body[0] = 1;
    body[2] = body[3] = 255;
    for (var y = 0; y < 4; ++y)
      for (var x = 0; x < 4; ++x)
        body[4 + (y * 4 + x) * 3] = (byte)(10 * y + x);
    var decoder = Rtv1VideoDecoder.Create(_Stream(2, 3));
    Assert.That(decoder.TryDecode(new(0, _Packet(2, 3, 0, body)), out var frame), Is.True);
    Assert.That(frame.PixelData.Where((_, i) => i % 3 == 0), Is.EqualTo(new byte[] { 30, 31, 20, 21, 10, 11 }));
  }

  [Test]
  public void InvalidCommandsAndDimensionsRefuse() {
    var decoder = Rtv1VideoDecoder.Create(_Stream(4, 4));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(4, 4, 0, 1, 0, 255, 255)), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(int.MaxValue, 4, 0, 0, 0, 0, 0)), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(-4, 4, 0, 0, 0, 0, 0)), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(65536, 65536, 0, 0, 0, 0, 0)), out _));
  }

  [Test]
  public void ARunReachingPastTheLastBlockStopsAtThePictureEdgeAsFFmpegDoes() {
    // FFmpeg's decode_rtv1 leaves its loops when the picture is full; the rest of the run is unused.
    var decoder = Rtv1VideoDecoder.Create(_Stream(4, 4));
    Assert.That(decoder.TryDecode(new(0, _Packet(4, 4, 0, 0, 0, 2, 0)), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[4 * 4 * 3]));
  }

  [Test]
  public void TruncatedAndBitFlippedPacketsEitherDecodeOrRefuseCleanly() {
    const int width = 37, height = 23;
    var encoder = Rtv1VideoEncoder.Create(_Stream(width, height));
    var pixels = new byte[width * height * 3];
    var random = new Random(1527);
    random.NextBytes(pixels);
    for (var i = 0; i < pixels.Length / 2; ++i)
      pixels[i] = (byte)(i / 97);
    Assert.That(encoder.TryEncode(new RawImage { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels }, 0, out var packet), Is.True);
    var original = packet.Data.ToArray();
    var decoder = Rtv1VideoDecoder.Create(_Stream(width, height));

    void Attempt(byte[] data) {
      try {
        if (decoder.TryDecode(new(0, data), out var frame))
          Assert.That(frame.PixelData.Length, Is.EqualTo(frame.Width * frame.Height * 3));
      } catch (InvalidDataException) {
      }
    }

    for (var length = 0; length < original.Length; length += 7)
      Attempt(original[..length]);
    for (var trial = 0; trial < 500; ++trial) {
      var damaged = (byte[])original.Clone();
      for (var flips = 0; flips < 4; ++flips)
        damaged[16 + random.Next(damaged.Length - 16)] ^= (byte)(1 << random.Next(8));
      Attempt(damaged);
    }
  }

  [TestCase(1, 1)]
  [TestCase(7, 5)]
  [TestCase(1920, 1080)]
  public void EncoderBoundsErrorAndEachPictureIsIndependent(int width, int height) {
    var encoder = Rtv1VideoEncoder.Create(_Stream(width, height));
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)(i * 13 + i / 17);
    var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels };
    Assert.That(encoder.TryEncode(picture, 42, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(42));
    var decoder = VideoFormatRegistry.CreateDecoder(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.PixelData.Length, Is.EqualTo(pixels.Length));
    Assert.That(frame.PixelData.Select((v, i) => Math.Abs(v - pixels[i])).Max(), Is.LessThanOrEqualTo(16));
  }

  [Test]
  public void EmptyPacketDoesNotChangeTheNextIndependentPicture() {
    var decoder = Rtv1VideoDecoder.Create(_Stream(4, 4));
    var packet = _Packet(4, 4, 1, 0, 248, 0, 248);
    Assert.That(decoder.TryDecode(new(0, packet), out var first), Is.True);
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    Assert.That(decoder.TryDecode(new(0, packet), out var second), Is.True);
    Assert.That(second.PixelData, Is.EqualTo(first.PixelData));
  }

  [Test]
  [Category("ExternalTool")]
  public void ConstructedCommandStreamAgreesWithFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 15, height = 7;
    // Eight tiles: four-color BC1, repeat across the row, raw BGR, repeat
    // of the BC1 before the raw tile, solid and three-color BC1.
    byte[] body = [
      0, 248, 31, 0, 228, 27, 228, 27,
      0, 0, 3, 0,
      1, 0, 255, 255,
      .. Enumerable.Range(0, 48).Select(i => (byte)(i * 5)),
      0, 0, 1, 0,
      224, 7, 224, 7,
      31, 0, 0, 248, 228, 27, 228, 27,
    ];
    var stream = Rtv1VideoEncoder.Create(_Stream(width, height)).DescribeStream();
    var packet = new CodedPacket(0, _Packet(width, height, 1, body), PresentationTimestamp: 0, IsKeyFrame: true);
    var avi = VideoIO.Mux<AviWriter>([stream], [packet]);
    var expected = VideoFormatRegistry.DecodeFrames(avi).Single().Image.PixelData;
    _CompareWithFFmpeg(avi, width, height, expected);
  }

  [Test]
  [Category("ExternalTool")]
  public void AviWriterOutputAgreesWithFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 7, height = 5;
    var encoder = Rtv1VideoEncoder.Create(_Stream(width, height));
    var pixels = new byte[width * height * 3];
    new Random(1527).NextBytes(pixels);
    var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels };
    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [packet]);
    var expected = VideoFormatRegistry.DecodeFrames(avi).Single().Image.PixelData;
    _CompareWithFFmpeg(avi, width, height, expected);
  }

  private static void _CompareWithFFmpeg(byte[] avi, int width, int height, byte[] expected) {
    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".avi");
    try {
      File.WriteAllBytes(path, avi);
      var (ok, diagnostic, actual) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 1, "bgr0", width * height * 4);
      Assert.That(ok, Is.True, diagnostic);
      Assert.That(actual.Where((_, i) => i % 4 != 3), Is.EqualTo(expected));
    } finally {
      File.Delete(path);
    }
  }
}
