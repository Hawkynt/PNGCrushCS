using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.Pixlet;
using FileFormat.Core;
using FileFormat.Mp4;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Apple Pixlet: the header, the wavelet, a round trip, refusals, and FFmpeg reading what is written.</summary>
[TestFixture]
public sealed class PixletVideoCodecTests {

  [Test]
  [Category("Unit")]
  public void TheSubbandsTileThePlane() {
    var bands = PixletLayout.Bands(64, 32);
    Assert.Multiple(() => {
      Assert.That(bands[0], Is.EqualTo(new PixletBand(4, 2, 0, 0)));
      Assert.That(bands[1], Is.EqualTo(new PixletBand(4, 2, 4, 0)));
      Assert.That(bands[2], Is.EqualTo(new PixletBand(4, 2, 0, 2)));
      Assert.That(bands[3], Is.EqualTo(new PixletBand(4, 2, 4, 2)));
      Assert.That(bands[12], Is.EqualTo(new PixletBand(32, 16, 32, 16)));
      Assert.That(bands.Sum(static b => b.Width * b.Height), Is.EqualTo(64 * 32));
    });
  }

  [TestCase(8)]
  [TestCase(16)]
  [TestCase(64)]
  [Category("Unit")]
  public void TheAnalysisInvertsTheDecodersSynthesis(int size) {
    var solver = new BandedSolver(size, PixletLayout.Scale(PixletEncoder.Gain));
    var random = new Random(size);
    var subbands = Enumerable.Range(0, size).Select(i => (short)random.Next(-2000, 2000)).ToArray();
    var line = (short[])subbands.Clone();
    PixletDecoder.Synthesise(line, new short[size + 16], PixletLayout.Scale(PixletEncoder.Gain));
    var recovered = solver.Analyse(line.Select(static v => (double)v).ToArray());
    // The synthesis truncates each sample to an integer, so the inverse lands within a few units.
    Assert.That(recovered.Zip(subbands, static (a, b) => Math.Abs(a - b)).Max(), Is.LessThan(4));
  }

  [Test]
  [Category("Unit")]
  public void TheEncoderWritesAppleStyleHeaderFields() {
    var packet = _Encode(CodecSampleOracle.Gradient(48, 40, 1));
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadUInt32BigEndian(packet), Is.EqualTo(packet.Length));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4)), Is.EqualTo(1));
      Assert.That(BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(20)), Is.EqualTo(48));
      Assert.That(BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(24)), Is.EqualTo(40));
      Assert.That(BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(28)), Is.EqualTo(4));
      Assert.That(BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(32)), Is.EqualTo(15));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheRegistryPicksThisCodecForPxlt() {
    var stream = CodecSampleOracle.Stream(64, 64, "pxlt");
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<PixletVideoDecoder>());
      Assert.That(VideoFormatRegistry.CreateEncoder(stream).DescribeStream().Codec, Is.EqualTo(CodecTag.FromCharacters("pxlt")));
    });
  }

  [TestCase(64, 48)]
  [TestCase(37, 45)]
  [TestCase(100, 70)]
  [Category("Unit")]
  public void APictureComesBackClose(int width, int height) {
    var picture = CodecSampleOracle.Gradient(width, height, 3);
    var packet = _Encode(picture);
    var decoder = PixletVideoDecoder.Create(CodecSampleOracle.Stream(width, height, "pxlt"));
    decoder.TryDecode(new(0, packet), out var decoded);
    var psnr = CodecSampleOracle.Psnr(picture.ToRgb24(), decoded.ToRgb24());
    TestContext.Out.WriteLine($"{width}x{height}: {psnr:F2} dB, {packet.Length} bytes");
    Assert.That(psnr, Is.GreaterThan(30.0));
  }

  [Test]
  [Category("Unit")]
  public void PicturesTooSmallForTheChromaWaveletAreRefusedByTheEncoder()
    => Assert.Throws<NotSupportedException>(() => PixletVideoEncoder.Create(CodecSampleOracle.Stream(32, 64, "pxlt")));

  [Test]
  [Category("Unit")]
  public void ForeignTruncatedAndAbsurdPacketsAreRefused() {
    var packet = _Encode(CodecSampleOracle.Gradient(48, 40, 1));
    var huge = (byte[])packet.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(20), 1u << 20);
    var decoder = new PixletDecoder();
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => decoder.Decode(new byte[300]));
      Assert.Throws<InvalidDataException>(() => decoder.Decode(packet.AsSpan(0, packet.Length - 5).ToArray()));
      Assert.Throws<InvalidDataException>(() => decoder.Decode(huge));
    });
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(16 << 20));
  }

  [Test]
  [Category("Unit")]
  public void DamagedPacketsAreRefusedOrDecodedWithinBudget() {
    var packet = _Encode(CodecSampleOracle.Gradient(48, 40, 2));
    MalformedInputProbe.Run(packet, bytes => new PixletDecoder().Decode(bytes));
  }

  [TestCase(64, 48)]
  [TestCase(37, 45)]
  [TestCase(100, 70)]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void FFmpegDecodesWhatTheEncoderWritesToTheSamePlanesAsThisDecoder(int width, int height) {
    FFmpegOracle.RequireAvailable();
    var encoder = PixletVideoEncoder.Create(CodecSampleOracle.Stream(width, height, "pxlt"));
    var decoder = PixletVideoDecoder.Create(encoder.DescribeStream());
    var packets = new List<CodedPacket>();
    var ours = new List<byte[]>();
    for (var i = 0; i < 3; ++i) {
      encoder.TryEncode(CodecSampleOracle.Gradient(width, height, i), i, out var packet);
      packets.Add(packet);
      decoder.TryDecode(packet, out var decoded);
      ours.Add(decoded.PixelData);
    }
    CodecSampleOracle.WithFile(VideoIO.Mux<Mp4Writer>([encoder.DescribeStream()], packets), ".mov",
      path => CodecSampleOracle.RequireFFmpegAgrees(path, "yuv420p16le", ours));
  }

  /// <summary>FFmpeg's FATE sample against the <c>framecrc</c> checksum FFmpeg commits for it in <c>tests/ref/fate/pixlet-rgb</c>.</summary>
  [Test]
  [Category("Conformance")]
  [Explicit("Needs FFmpeg's FATE sample pixlet_rgb.mov under PIXLET_SAMPLES.")]
  public void TheFateSampleDecodesToFFmpegsCommittedChecksum() {
    var path = CodecSampleOracle.Sample("PIXLET_SAMPLES", "pixlet_rgb.mov");
    var (stream, packets) = CodecSampleOracle.Read(path, PixletVideoDecoder.Accepts, 1);
    PixletVideoDecoder.Create(stream).TryDecode(packets[0], out var picture);
    Assert.That(CodecSampleOracle.FrameCrc(picture.PixelData), Is.EqualTo(0x93f1ba6du));
  }

  [TestCase("pixlet_rgb.mov")]
  [TestCase("aletrekpixhigh.mov")]
  [TestCase("aletrekpixlow.mov")]
  [Category("Conformance")]
  [Explicit("Needs Pixlet films; point PIXLET_SAMPLES at a folder of them.")]
  public void ARealFilmMatchesFFmpeg(string file) {
    var path = CodecSampleOracle.Sample("PIXLET_SAMPLES", file);
    var (stream, packets) = CodecSampleOracle.Read(path, PixletVideoDecoder.Accepts, 80);
    var decoder = PixletVideoDecoder.Create(stream);
    var ours = packets.Select(p => {
      decoder.TryDecode(p, out var picture);
      return picture.PixelData;
    }).ToList();
    CodecSampleOracle.RequireFFmpegAgrees(path, "yuv420p16le", ours);
  }

  private static byte[] _Encode(RawImage picture) {
    var encoder = PixletVideoEncoder.Create(CodecSampleOracle.Stream(picture.Width, picture.Height, "pxlt"));
    encoder.TryEncode(picture, 0, out var packet);
    return packet.Data.ToArray();
  }
}
