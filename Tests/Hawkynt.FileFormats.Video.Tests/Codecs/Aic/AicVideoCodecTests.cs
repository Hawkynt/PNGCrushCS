using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.Aic;
using FileFormat.Core;
using FileFormat.Mp4;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>The Apple Intermediate Codec: header, slicing, a round trip, refusals, and FFmpeg reading what is written.</summary>
[TestFixture]
public sealed class AicVideoCodecTests {

  [Test]
  [Category("Unit")]
  public void TheScansAreFFmpegs() {
    Assert.Multiple(() => {
      Assert.That(AicTables.LumaScan, Has.Length.EqualTo(64));
      Assert.That(AicTables.ChromaScan, Has.Length.EqualTo(64));
      Assert.That(AicTables.LumaExtScan, Has.Length.EqualTo(192));
      Assert.That(AicTables.ChromaExtScan, Has.Length.EqualTo(192));
      Assert.That(AicTables.QuantMatrix, Has.Length.EqualTo(64));
    });
  }

  [TestCase(31, 31, 1)]
  [TestCase(90, 30, 3)]
  [TestCase(91, 13, 7)]
  [TestCase(37, 16, 3)]
  [TestCase(64, 32, 2)]
  [Category("Unit")]
  public void SlicesAreCutAsFFmpegCutsThem(int macroblocksAcross, int width, int count) {
    var (sliceWidth, across) = AicTables.Slicing(macroblocksAcross);
    Assert.That((sliceWidth, across), Is.EqualTo((width, count)));
  }

  [Test]
  [Category("Unit")]
  public void TheEncoderWritesAVersionOneHeaderWithThePictureSize() {
    var (packet, _) = _RoundTrip(CodecSampleOracle.Gradient(48, 40, 1));
    Assert.Multiple(() => {
      Assert.That(packet[0], Is.EqualTo(1));
      Assert.That(packet[1], Is.EqualTo(22));
      Assert.That((packet[6] << 8) | packet[7], Is.EqualTo(48));
      Assert.That((packet[8] << 8) | packet[9], Is.EqualTo(40));
      Assert.That(((packet[2] << 24) | (packet[3] << 16) | (packet[4] << 8) | packet[5]), Is.EqualTo(packet.Length));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheRegistryPicksThisCodecForIcod() {
    var stream = CodecSampleOracle.Stream(64, 32, "icod");
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<AicVideoDecoder>());
      Assert.That(VideoFormatRegistry.CreateEncoder(stream).DescribeStream().Codec, Is.EqualTo(CodecTag.FromCharacters("icod")));
    });
  }

  [TestCase(64, 48)]
  [TestCase(49, 33)]
  [TestCase(16, 16)]
  [Category("Unit")]
  public void APictureComesBackClose(int width, int height) {
    var picture = CodecSampleOracle.Gradient(width, height, 4);
    var (packet, decoded) = _RoundTrip(picture);
    var psnr = CodecSampleOracle.Psnr(picture.ToRgb24(), decoded.ToRgb24());
    TestContext.Out.WriteLine($"{width}x{height}: {psnr:F2} dB, {packet.Length} bytes");
    Assert.That(psnr, Is.GreaterThan(32.0));
  }

  [Test]
  [Category("Unit")]
  public void AnAbsurdSizeIsRefusedBeforeAnythingIsAllocated()
    => Assert.Throws<NotSupportedException>(() => AicVideoDecoder.Create(CodecSampleOracle.Stream(60000, 60000, "icod")));

  [Test]
  [Category("Unit")]
  public void ForeignTruncatedAndMismatchedPacketsAreRefused() {
    var (packet, _) = _RoundTrip(CodecSampleOracle.Gradient(48, 40, 1));
    var decoder = AicVideoDecoder.Create(CodecSampleOracle.Stream(48, 40, "icod"));
    var other = AicVideoDecoder.Create(CodecSampleOracle.Stream(64, 40, "icod"));
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[64]), out _));
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, packet.AsSpan(0, 30).ToArray()), out _));
      Assert.Throws<InvalidDataException>(() => other.TryDecode(new(0, packet), out _));
    });
  }

  [Test]
  [Category("Unit")]
  public void DamagedPacketsAreRefusedOrDecodedWithinBudget() {
    var (packet, _) = _RoundTrip(CodecSampleOracle.Gradient(48, 40, 2));
    var stream = CodecSampleOracle.Stream(48, 40, "icod");
    MalformedInputProbe.Run(packet, bytes => AicVideoDecoder.Create(stream).TryDecode(new(0, bytes), out _));
  }

  [TestCase(64, 48)]
  [TestCase(49, 33)]
  [TestCase(560, 32)]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void FFmpegDecodesWhatTheEncoderWritesToTheSamePlanesAsThisDecoder(int width, int height) {
    CodecSampleOracle.RequireFFmpegFix(9, 1, "n9.1", "commit 0dbd789931 (avcodec/aic: fix coefficient dequantization)");
    var encoder = AicVideoEncoder.Create(CodecSampleOracle.Stream(width, height, "icod"));
    var decoder = AicVideoDecoder.Create(encoder.DescribeStream());
    var packets = new List<CodedPacket>();
    var ours = new List<byte[]>();
    for (var i = 0; i < 3; ++i) {
      encoder.TryEncode(CodecSampleOracle.Gradient(width, height, i), i, out var packet);
      packets.Add(packet);
      decoder.TryDecode(packet, out var decoded);
      ours.Add(decoded.PixelData);
    }
    CodecSampleOracle.WithFile(VideoIO.Mux<Mp4Writer>([encoder.DescribeStream()], packets), ".mov",
      path => CodecSampleOracle.RequireFFmpegAgrees(path, "yuv420p", ours));
  }

  /// <summary>
  /// FFmpeg's FATE sample <c>aic/aic_odd_dimensions.mov</c> against the <c>framecrc</c> checksums FFmpeg
  /// commits for it in <c>tests/ref/fate/aic-oddsize</c> (decoded there with <c>-idct simple</c>).
  /// </summary>
  [Test]
  [Category("Conformance")]
  [Explicit("Needs FFmpeg's FATE sample aic_odd_dimensions.mov under AIC_SAMPLES.")]
  public void TheOddSizedFateSampleDecodesToFFmpegsCommittedChecksums() {
    var path = CodecSampleOracle.Sample("AIC_SAMPLES", "aic_odd_dimensions.mov");
    var (stream, packets) = CodecSampleOracle.Read(path, AicVideoDecoder.Accepts, 7);
    var decoder = AicVideoDecoder.Create(stream);
    uint[] expected = [0xe3458153, 0x4839aacd, 0x4839aacd, 0x4839aacd, 0x4839aacd, 0x4839aacd, 0x4839aacd];
    var checksums = packets.Select(p => {
      decoder.TryDecode(p, out var picture);
      return CodecSampleOracle.FrameCrc(picture.PixelData);
    }).ToArray();
    Assert.That(checksums, Is.EqualTo(expected));
  }

  [TestCase("aic_odd_dimensions.mov")]
  [TestCase("small_apple_intermediate_codec.mov")]
  [TestCase("Title-40_Percent_Speed.mov")]
  [Category("Conformance")]
  [Explicit("Needs AIC films; point AIC_SAMPLES at a folder of them.")]
  public void ARealFilmMatchesFFmpeg(string file) {
    var path = CodecSampleOracle.Sample("AIC_SAMPLES", file);
    CodecSampleOracle.RequireFFmpegFix(9, 1, "n9.1", "commit 0dbd789931 (avcodec/aic: fix coefficient dequantization)");
    // FFmpeg's FATE copy of small_apple_intermediate_codec.mov is cut short after its fifteenth picture.
    var (stream, packets) = CodecSampleOracle.Read(path, AicVideoDecoder.Accepts, 15);
    var decoder = AicVideoDecoder.Create(stream);
    var ours = packets.Select(p => {
      decoder.TryDecode(p, out var picture);
      return picture.PixelData;
    }).ToList();
    // Title-40_Percent_Speed.mov carries a clean aperture that FFmpeg would otherwise cut the picture to;
    // past the fifteenth picture of the cut-short film FFmpeg reports the missing bytes.
    CodecSampleOracle.RequireFFmpegAgrees(path, "yuv420p", ours, uncropped: true,
      tolerateDiagnostics: file == "small_apple_intermediate_codec.mov");
  }

  private static (byte[] Packet, RawImage Decoded) _RoundTrip(RawImage picture) {
    var encoder = AicVideoEncoder.Create(CodecSampleOracle.Stream(picture.Width, picture.Height, "icod"));
    var decoder = AicVideoDecoder.Create(encoder.DescribeStream());
    encoder.TryEncode(picture, 0, out var packet);
    decoder.TryDecode(packet, out var decoded);
    return (packet.Data.ToArray(), decoded);
  }
}
