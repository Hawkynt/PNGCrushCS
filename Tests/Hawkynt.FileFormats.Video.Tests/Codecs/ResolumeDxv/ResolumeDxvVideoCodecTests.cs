using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Codecs.ResolumeDxv;
using FileFormat.Core;
using FileFormat.Mp4;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Resolume DXV: the headers, the block decoders, the DXT1 encoder, refusals, and FFmpeg on both sides.</summary>
[TestFixture]
public sealed class ResolumeDxvVideoCodecTests {

  [Test]
  [Category("Unit")]
  public void ADxt1BlockDecodesAsFFmpegsTextureDspDoes() {
    // Red 0xF800 and blue 0x001F, four-colour mode, the pixels walking through the four codes.
    byte[] block = [0x00, 0xF8, 0x1F, 0x00, 0xE4, 0xE4, 0xE4, 0xE4];
    var pixels = new byte[4 * 4 * 4];
    DxvBlocks.Dxt1(block, pixels, 16);
    Assert.Multiple(() => {
      Assert.That(pixels.AsSpan(0, 16).ToArray(), Is.EqualTo(new byte[] { 255, 0, 0, 255, 0, 0, 255, 255, 170, 0, 85, 255, 85, 0, 170, 255 }));
      Assert.That(pixels.AsSpan(48, 16).ToArray(), Is.EqualTo(pixels.AsSpan(0, 16).ToArray()));
    });
  }

  [Test]
  [Category("Unit")]
  public void AGrayBlockUsesTheSixValueTableWhenTheEndpointsAscend() {
    // r0 = 10 <= r1 = 200: codes 6 and 7 are 0 and 255, code 2 is (4 * 10 + 200) / 5 = 48, code 4 (2 * 10 + 3 * 200) / 5 = 124.
    byte[] block = [10, 200, 0b10_111_110, 0b0000_1000, 0, 0, 0, 0];
    var samples = new byte[16];
    DxvBlocks.Gray(block, samples, 4);
    Assert.That(samples.Take(4).ToArray(), Is.EqualTo(new byte[] { 0, 255, 48, 124 }));
  }

  [Test]
  [Category("Unit")]
  public void TheEncoderWritesADxv3Dxt1HeaderWithThePayloadSize() {
    var packet = _Encode(CodecSampleOracle.Gradient(40, 24, 1));
    Assert.Multiple(() => {
      Assert.That(packet.AsSpan(0, 8).ToArray(), Is.EqualTo(new byte[] { (byte)'1', (byte)'T', (byte)'X', (byte)'D', 4, 0, 0, 0 }));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(8)), Is.EqualTo(packet.Length - 12));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheRegistryPicksThisCodecForBothTags() {
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CreateDecoder(CodecSampleOracle.Stream(64, 32, "DXD3")), Is.InstanceOf<ResolumeDxvVideoDecoder>());
      Assert.That(VideoFormatRegistry.CreateDecoder(CodecSampleOracle.Stream(64, 32, "DXDI")), Is.InstanceOf<ResolumeDxvVideoDecoder>());
      Assert.That(VideoFormatRegistry.CreateEncoder(CodecSampleOracle.Stream(64, 32, "DXD3")).DescribeStream().Codec,
        Is.EqualTo(CodecTag.FromCharacters("DXD3")));
    });
  }

  [TestCase(64, 48)]
  [TestCase(37, 21)]
  [Category("Unit")]
  public void APictureComesBackClose(int width, int height) {
    var picture = CodecSampleOracle.Gradient(width, height, 3);
    var packet = _Encode(picture);
    var decoder = ResolumeDxvVideoDecoder.Create(CodecSampleOracle.Stream(width, height, "DXD3"));
    decoder.TryDecode(new(0, packet), out var decoded);
    var psnr = CodecSampleOracle.Psnr(picture.ToRgb24(), decoded.ToRgb24());
    TestContext.Out.WriteLine($"{width}x{height}: {psnr:F2} dB, {packet.Length} bytes");
    Assert.That(psnr, Is.GreaterThan(30.0));
  }

  [Test]
  [Category("Unit")]
  public void RepeatedBlocksAreCodedAsReferences() {
    var flat = new RawImage { Width = 256, Height = 256, Format = PixelFormat.Rgba32, PixelData = Enumerable.Repeat((byte)90, 256 * 256 * 4).ToArray() };
    Assert.That(_Encode(flat).Length, Is.LessThan(256 * 256 / 2 / 8));
  }

  [Test]
  [Category("Unit")]
  public void ForeignTruncatedAndShortPicturesAreRefused() {
    var packet = _Encode(CodecSampleOracle.Gradient(40, 24, 1));
    var decoder = new DxvDecoder(40, 24);
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => decoder.Decode(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0, 0, 0, 0, 0, 0, 0, 0 }));
      Assert.Throws<InvalidDataException>(() => decoder.Decode(packet.AsSpan(0, packet.Length - 1).ToArray()));
      Assert.Throws<NotSupportedException>(() => ResolumeDxvVideoDecoder.Create(CodecSampleOracle.Stream(64, 4, "DXD3")));
      Assert.Throws<NotSupportedException>(() => ResolumeDxvVideoDecoder.Create(CodecSampleOracle.Stream(1 << 20, 64, "DXD3")));
    });
  }

  [Test]
  [Category("Unit")]
  public void DamagedPacketsAreRefusedOrDecodedWithinBudget() {
    var packet = _Encode(CodecSampleOracle.Gradient(40, 24, 2));
    MalformedInputProbe.Run(packet, bytes => new DxvDecoder(40, 24).Decode(bytes));
  }

  [TestCase(64, 48)]
  [TestCase(37, 21)]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void FFmpegDecodesWhatTheEncoderWritesToTheSamePixelsAsThisDecoder(int width, int height) {
    FFmpegOracle.RequireAvailable();
    // Resolume lays its texture out sixteen pixels wide per row of blocks; FFmpeg read it four wide until 9.0.
    if (width % 16 != 0)
      CodecSampleOracle.RequireFFmpegFix(8, 1, "8.1.4", "DXV coded width aligned to sixteen");
    var encoder = ResolumeDxvVideoEncoder.Create(CodecSampleOracle.Stream(width, height, "DXD3"));
    var decoder = ResolumeDxvVideoDecoder.Create(encoder.DescribeStream());
    var packets = new List<CodedPacket>();
    var ours = new List<byte[]>();
    for (var i = 0; i < 3; ++i) {
      encoder.TryEncode(CodecSampleOracle.Gradient(width, height, i), i, out var packet);
      packets.Add(packet);
      decoder.TryDecode(packet, out var decoded);
      ours.Add(decoded.PixelData);
    }
    CodecSampleOracle.WithFile(VideoIO.Mux<Mp4Writer>([encoder.DescribeStream()], packets), ".mov",
      path => CodecSampleOracle.RequireFFmpegAgrees(path, "rgba", ours));
  }

  /// <summary>FFmpeg's own DXV encoder, given the same picture, writes the same packet byte for byte.</summary>
  [TestCase(64, 48)]
  [TestCase(37, 21)]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void FFmpegsEncoderWritesTheSamePacket(int width, int height) {
    FFmpegOracle.RequireComponent("encoder", "dxv");
    var picture = CodecSampleOracle.Gradient(width, height, 9);
    var ours = _Encode(picture);
    var raw = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".rgba");
    var film = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".mov");
    try {
      File.WriteAllBytes(raw, picture.PixelData);
      var start = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
      foreach (var argument in new[] {
        "-hide_banner", "-loglevel", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgba", "-s", $"{width}x{height}", "-i", raw,
        "-c:v", "dxv", "-format", "dxt1", "-threads", "1", film,
      })
        start.ArgumentList.Add(argument);
      using (var process = Process.Start(start)!) {
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.Zero, error);
      }
      var (_, packets) = CodecSampleOracle.Read(film, ResolumeDxvVideoDecoder.Accepts, 1);
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(ours));
    } finally {
      File.Delete(raw);
      File.Delete(film);
    }
  }

  /// <summary>
  /// FFmpeg's FATE samples against the <c>framecrc</c> checksums FFmpeg commits for them in
  /// <c>tests/ref/fate/dxv*</c>: RGBA for the DXT forms, YUV 4:2:0 (with alpha for YG10) for the others.
  /// </summary>
  [TestCase("dxv-na.mov", 0x0797cd53u)]
  [TestCase("dxv-wa.mov", 0x0797cd53u)]
  [TestCase("dxv3-nqna.mov", 0x98bbcc85u)]
  [TestCase("dxv3-nqwa.mov", 0x0797cd53u)]
  [TestCase("dxv3-hqna.mov", 0x22992f41u)]
  [TestCase("dxv3-hqwa.mov", 0x5f1d3e32u)]
  [Category("Conformance")]
  [Explicit("Needs FFmpeg's FATE DXV samples under DXV_SAMPLES.")]
  public void TheFateSamplesDecodeToFFmpegsCommittedChecksums(string file, uint expected) {
    var path = CodecSampleOracle.Sample("DXV_SAMPLES", file);
    var (stream, packets) = CodecSampleOracle.Read(path, ResolumeDxvVideoDecoder.Accepts, 1);
    var decoder = ResolumeDxvVideoDecoder.Create(stream);
    decoder.TryDecode(packets[0], out var picture);
    Assert.That(CodecSampleOracle.FrameCrc(_Bytes(decoder, picture)), Is.EqualTo(expected));
  }

  [TestCase("dxv-na.mov", "rgba")]
  [TestCase("dxv-wa.mov", "rgba")]
  [TestCase("dxv3-nqna.mov", "rgba")]
  [TestCase("dxv3-nqwa.mov", "rgba")]
  [TestCase("dxv3-hqna.mov", "yuv420p")]
  [TestCase("dxv3-hqwa.mov", "yuva420p")]
  [TestCase("Orange-Strings-07_640_DXV.mov", "rgba")]
  [Category("Conformance")]
  [Explicit("Needs DXV films; point DXV_SAMPLES at a folder of them.")]
  public void ARealFilmMatchesFFmpeg(string file, string pixelFormat) {
    var path = CodecSampleOracle.Sample("DXV_SAMPLES", file);
    var (stream, packets) = CodecSampleOracle.Read(path, ResolumeDxvVideoDecoder.Accepts, 30);
    var decoder = ResolumeDxvVideoDecoder.Create(stream);
    var ours = packets.Select(p => {
      decoder.TryDecode(p, out var picture);
      return _Bytes(decoder, picture);
    }).ToList();
    CodecSampleOracle.RequireFFmpegAgrees(path, pixelFormat, ours);
  }

  // ==========================================================================================

  private static byte[] _Encode(RawImage picture) {
    var encoder = ResolumeDxvVideoEncoder.Create(CodecSampleOracle.Stream(picture.Width, picture.Height, "DXD3"));
    encoder.TryEncode(picture, 0, out var packet);
    return packet.Data.ToArray();
  }

  /// <summary>The picture as FFmpeg lays it out: RGBA, or the YCoCg planes (and alpha) as YUV.</summary>
  private static byte[] _Bytes(ResolumeDxvVideoDecoder decoder, RawImage picture) {
    if (decoder.LastPlanes is not { } planes)
      return picture.PixelData;
    return planes.Alpha == null ? planes.Yuv.PixelData : [.. planes.Yuv.PixelData, .. planes.Alpha];
  }
}
