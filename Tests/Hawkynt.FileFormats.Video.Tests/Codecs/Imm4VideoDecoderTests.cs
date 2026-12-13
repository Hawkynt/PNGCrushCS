using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Avi;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class Imm4VideoDecoderTests {

  private static MediaStreamInfo _Stream(int width = 16, int height = 16) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("IMM4"),
    Width = width, Height = height, BitsPerPixel = 12,
    TimeBase = new Rational(1, 15), FrameRate = new Rational(15, 1),
  };

  [Test]
  [Category("Unit")]
  public void GivenImm4FourCcRegistryCreatesDecoder() {
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream()), Is.InstanceOf<Imm4VideoDecoder>());
  }

  [TestCase(1, 1)]
  [TestCase(15, 13)]
  [TestCase(16, 16)]
  [Category("Unit")]
  public void GivenDcOnlyIntraPictureReturnsCroppedFullRangePlanes(int width, int height) {
    var decoder = Imm4VideoDecoder.Create(_Stream(width, height));
    Assert.That(decoder.TryDecode(new(0, _Packet(true, "100011" + _Dc(64, 80, 96, 112, 255, 150))), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(width));
      Assert.That(frame.Height, Is.EqualTo(height));
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
      Assert.That(frame.ColorInfo!.Range, Is.EqualTo(RawColorRange.Full));
      var chroma = ((width + 1) / 2) * ((height + 1) / 2);
      Assert.That(frame.PixelData.Length, Is.EqualTo(width * height + 2 * chroma));
      Assert.That(frame.PixelData[0], Is.EqualTo(64));
      Assert.That(frame.PixelData[width * height], Is.EqualTo(128));
      Assert.That(frame.PixelData[^1], Is.EqualTo(150));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenPredictedResidualThenSkipBothReferToKeyPicture() {
    var decoder = Imm4VideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, _Packet(true, "100011" + _Dc(64, 64, 64, 64, 128, 128))), out var key);
    // Not skipped, inter mode zero, inverted luma pattern 8, two flags zero.
    // Escape, last=1, run=0, level=8: inter factor 30, DC residual 30.
    decoder.TryDecode(new(0, _Packet(false, "01101100" + "0000011" + "1000000" + "00001000")), out var predicted);
    Assert.That(predicted.PixelData[0], Is.EqualTo(94));
    Assert.That(predicted.PixelData[8], Is.EqualTo(64));
    decoder.TryDecode(new(0, _Packet(false, "1")), out var skipped);
    Assert.That(skipped.PixelData, Is.EqualTo(key.PixelData));
    decoder.TryDecode(new(0, Array.Empty<byte>()), out var repeated);
    Assert.That(repeated.PixelData, Is.EqualTo(skipped.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void GivenMissingReferenceOrTruncatedPacketRejectsIt() {
    var decoder = Imm4VideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(false, "1")), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[32]), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(true, "100011")), out _));
  }

  [Test]
  [Category("Unit")]
  public void GivenNewKeyPicturePredictedPicturesUseTheNewReference() {
    var decoder = Imm4VideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, _Packet(true, "100011" + _Dc(30, 30, 30, 30, 128, 128))), out _);
    decoder.TryDecode(new(0, _Packet(true, "100011" + _Dc(90, 90, 90, 90, 128, 128))), out var key);
    decoder.TryDecode(new(0, _Packet(false, "1")), out var predicted);
    Assert.That(predicted.PixelData, Is.EqualTo(key.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void GivenLargePictureWithDcOnlyMacroblocksReturnsAllPlanes() {
    const int width = 1920, height = 1080;
    var decoder = Imm4VideoDecoder.Create(_Stream(width, height));
    var macroblock = "100011" + _Dc(70, 70, 70, 70, 128, 128);
    var bits = string.Concat(Enumerable.Repeat(macroblock, ((width + 15) / 16) * ((height + 15) / 16)));
    decoder.TryDecode(new(0, _Packet(true, bits)), out var frame);
    Assert.That(frame.PixelData.Length, Is.EqualTo(width * height * 3 / 2));
    Assert.That(frame.PixelData[width * height - 1], Is.EqualTo(70));
  }

  [TestCase(0, 3)]
  [TestCase(0, 65535)]
  [Category("Unit")]
  public void GivenInvalidQuantizerRejectsPacket(int hi, int lo) {
    var decoder = Imm4VideoDecoder.Create(_Stream());
    var packet = _Packet(true, "100011" + _Dc(64, 64, 64, 64, 128, 128));
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(28), ((uint)hi << 16) | (uint)lo);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, packet), out _));
  }

  [Test]
  [Category("Conformance")]
  public void GivenConstructedKeyAndPredictedPacketsFfmpegDecodesTheSameNativePlanes() {
    FFmpegOracle.RequireAvailable();
    var stream = _Stream();
    CodedPacket[] packets = [
      new(0, _Packet(true, "100011" + _Dc(64, 64, 64, 64, 128, 128)), 0, IsKeyFrame: true),
      new(0, _Packet(false, "01101100" + "0000011" + "1000000" + "00001000"), 1),
      new(0, _Packet(false, "1"), 2),
    ];
    var film = VideoIO.Mux<AviWriter>([stream], packets);
    var actualStream = VideoFormatRegistry.ReadStreams(film).Single(s => s.Kind == MediaStreamKind.Video);
    Assert.That(actualStream.Codec.EqualsIgnoringCase(stream.Codec), Is.True);
    var decoder = VideoFormatRegistry.CreateDecoder(actualStream);
    var ours = VideoFormatRegistry.ReadPackets(film, actualStream.Index)
      .Select(p => { Assert.That(decoder.TryDecode(p, out var picture), Is.True); return picture.PixelData; })
      .SelectMany(p => p).ToArray();
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".avi");
    try {
      File.WriteAllBytes(path, film);
      var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "yuvj420p");
      Assert.That(decoded, Is.True, detail);
      Assert.That(ours, Is.EqualTo(samples));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("Conformance")]
  [Explicit("Needs both real IMM4 AVI files; point IMM4_SAMPLES at their directory.")]
  public void EveryPictureOfTheRealImm4CorpusMatchesFFmpeg() =>
    RealSampleComparison.Run("IMM4_SAMPLES", Imm4VideoDecoder.Accepts, "yuvj420p");

  private static string _Dc(params int[] values) => string.Concat(values.Select(v => Convert.ToString(v, 2).PadLeft(8, '0')));

  private static byte[] _Packet(bool key, string bits) {
    var bytes = new byte[32 + ((bits.Length + 31) / 32) * 4];
    bytes[8] = 2; // container geometry
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), key ? 0x19781977u : 0x12250926u);
    for (var i = 0; i < bits.Length; ++i)
      if (bits[i] == '1')
        bytes[32 + ((i / 8) ^ 3)] |= (byte)(1 << (7 - i % 8));
    return bytes;
  }
}
