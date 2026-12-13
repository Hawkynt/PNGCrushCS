using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class Imm4VideoDecoderTests {

  private static MediaStreamInfo _Stream(int width = 16, int height = 16) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("IMM4"),
    Width = width, Height = height,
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
  [Category("ExternalTool")]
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
