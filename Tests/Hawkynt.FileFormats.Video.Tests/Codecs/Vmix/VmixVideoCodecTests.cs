using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Codecs.Vmix;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>vMix Video (VMX1): the header, the Golomb codes, a round trip, refusals, and FFmpeg reading what is written.</summary>
[TestFixture]
public sealed class VmixVideoCodecTests {

  [Test]
  [Category("Unit")]
  public void TheTablesHaveFFmpegsSizesAndEnds() {
    Assert.Multiple(() => {
      Assert.That(VmixTables.Quality, Has.Length.EqualTo(100));
      Assert.That(VmixTables.Quant, Has.Length.EqualTo(64));
      Assert.That(VmixTables.Zigzag, Has.Length.EqualTo(64));
      Assert.That(VmixTables.Zigzag.Distinct().Count(), Is.EqualTo(64));
      Assert.That(VmixTables.Quant[0], Is.EqualTo(16));
    });
  }

  [TestCase(0u)]
  [TestCase(1u)]
  [TestCase(2u)]
  [TestCase(254u)]
  [TestCase(65535u)]
  [TestCase(0x7FFFFFFEu)]
  [Category("Unit")]
  public void UnsignedGolombCodesComeBack(uint value) {
    var writer = new VmixBitWriter();
    writer.WriteUnsignedGolomb(value);
    var bytes = writer.ToArray();
    var reader = new VmixBitReader(bytes, 0, bytes.Length);
    Assert.That(reader.ReadUnsignedGolomb(), Is.EqualTo(value));
  }

  [TestCase(0)]
  [TestCase(-1)]
  [TestCase(1)]
  [TestCase(-2047)]
  [TestCase(2047)]
  [Category("Unit")]
  public void SignedGolombCodesComeBack(int value) {
    var writer = new VmixBitWriter();
    writer.WriteSignedGolomb(value);
    var bytes = writer.ToArray();
    var reader = new VmixBitReader(bytes, 0, bytes.Length);
    Assert.That(reader.ReadSignedGolomb(), Is.EqualTo(value));
  }

  [Test]
  [Category("Unit")]
  public void TheEncoderWritesTheSampleHeaderForm() {
    var (packet, _) = _RoundTrip(CodecSampleOracle.Gradient(64, 48, 1));
    Assert.That(packet.Take(5).ToArray(), Is.EqualTo(new byte[] { 3, 3, 1, 99, 3 }));
  }

  [Test]
  [Category("Unit")]
  public void TheRegistryPicksThisCodecForVmx1() {
    var stream = CodecSampleOracle.Stream(64, 32, "VMX1");
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<VmixVideoDecoder>());
      Assert.That(VideoFormatRegistry.CreateEncoder(stream).DescribeStream().Codec, Is.EqualTo(CodecTag.FromCharacters("VMX1")));
    });
  }

  [TestCase(64, 48)]
  [TestCase(72, 40)]
  [TestCase(30, 18)]
  [Category("Unit")]
  public void APictureComesBackClose(int width, int height) {
    var picture = CodecSampleOracle.Gradient(width, height, 3);
    var (packet, decoded) = _RoundTrip(picture);
    var psnr = CodecSampleOracle.Psnr(picture.ToRgb24(), decoded.ToRgb24());
    TestContext.Out.WriteLine($"{width}x{height}: {psnr:F2} dB, {packet.Length} bytes");
    Assert.That(psnr, Is.GreaterThan(34.0));
  }

  [Test]
  [Category("Unit")]
  public void AnOddWidthIsRefusedByTheEncoder()
    => Assert.Throws<NotSupportedException>(() => VmixVideoEncoder.Create(CodecSampleOracle.Stream(33, 16, "VMX1")));

  [Test]
  [Category("Unit")]
  public void AnAbsurdSizeIsRefusedBeforeAnythingIsAllocated()
    => Assert.Throws<NotSupportedException>(() => VmixVideoDecoder.Create(CodecSampleOracle.Stream(1 << 20, 1 << 20, "VMX1")));

  [Test]
  [Category("Unit")]
  public void ForeignAndTruncatedPacketsAreRefused() {
    var decoder = VmixVideoDecoder.Create(CodecSampleOracle.Stream(64, 48, "VMX1"));
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0x89, 0x50, 0x4E, 0x47, 0, 0, 0, 0 }), out _));
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 1 }), out _));
    });
  }

  [Test]
  [Category("Unit")]
  public void DamagedPacketsAreRefusedOrDecodedWithinBudget() {
    var (packet, _) = _RoundTrip(CodecSampleOracle.Gradient(64, 48, 2));
    var stream = CodecSampleOracle.Stream(64, 48, "VMX1");
    MalformedInputProbe.Run(packet, bytes => VmixVideoDecoder.Create(stream).TryDecode(new(0, bytes), out _));
  }

  [TestCase(64, 48)]
  [TestCase(30, 18)]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void FFmpegDecodesWhatTheEncoderWritesToTheSamePlanesAsThisDecoder(int width, int height) {
    FFmpegOracle.RequireComponent("decoder", "vmix");
    var encoder = VmixVideoEncoder.Create(CodecSampleOracle.Stream(width, height, "VMX1"));
    var decoder = VmixVideoDecoder.Create(encoder.DescribeStream());
    var packets = new List<CodedPacket>();
    var ours = new List<byte[]>();
    for (var i = 0; i < 3; ++i) {
      encoder.TryEncode(CodecSampleOracle.Gradient(width, height, i), i, out var packet);
      packets.Add(packet);
      decoder.TryDecode(packet, out var decoded);
      ours.Add(decoded.PixelData);
    }
    CodecSampleOracle.WithFile(VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets), ".avi",
      path => CodecSampleOracle.RequireFFmpegAgrees(path, "yuv422p", ours));
  }

  /// <summary>Real vMix recordings, decoded here and by FFmpeg (whose x86-64 build reads the quantiser matrix transposed; see SPEC.md).</summary>
  [TestCase("vmix.avi")]
  [TestCase("vmx1_hq.avi")]
  [TestCase("vmx1_lq.avi")]
  [TestCase("vmx1_sq.avi")]
  [Category("Conformance")]
  [Explicit("Needs vMix samples; point VMIX_SAMPLES at a folder of them.")]
  public void ARealRecordingMatchesFFmpeg(string file) {
    var path = CodecSampleOracle.Sample("VMIX_SAMPLES", file);
    var (stream, packets) = CodecSampleOracle.Read(path, VmixVideoDecoder.Accepts, 40);
    var decoder = VmixVideoDecoder.Create(stream);
    var ours = packets.Select(p => {
      decoder.TryDecode(p, out var picture);
      return picture.PixelData;
    }).ToList();
    CodecSampleOracle.RequireFFmpegAgrees(path, "yuv422p", ours);
  }

  private static (byte[] Packet, RawImage Decoded) _RoundTrip(RawImage picture) {
    var encoder = VmixVideoEncoder.Create(CodecSampleOracle.Stream(picture.Width, picture.Height, "VMX1"));
    var decoder = VmixVideoDecoder.Create(encoder.DescribeStream());
    encoder.TryEncode(picture, 0, out var packet);
    decoder.TryDecode(packet, out var decoded);
    return (packet.Data.ToArray(), decoded);
  }
}
