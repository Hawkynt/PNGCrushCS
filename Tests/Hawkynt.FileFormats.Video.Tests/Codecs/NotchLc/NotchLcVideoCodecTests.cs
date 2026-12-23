using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.NotchLc;
using FileFormat.Core;
using FileFormat.Mp4;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>NotchLC: the three packings, alpha, a round trip, refusals, and FFmpeg reading what is written.</summary>
[TestFixture]
public sealed class NotchLcVideoCodecTests {

  [Test]
  [Category("Unit")]
  public void TheEncoderWritesAnLz4PacketWithTheNlc1Tag() {
    var packet = _Encode(CodecSampleOracle.Gradient(40, 24, 1));
    Assert.Multiple(() => {
      Assert.That(packet.AsSpan(0, 4).ToArray(), Is.EqualTo("1CLN"u8.ToArray()));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(8)), Is.EqualTo(packet.Length - 16));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(12)), Is.EqualTo(1));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheRegistryPicksThisCodecForBothTags() {
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CreateDecoder(CodecSampleOracle.Stream(64, 32, "nclc")), Is.InstanceOf<NotchLcVideoDecoder>());
      Assert.That(VideoFormatRegistry.CreateDecoder(CodecSampleOracle.Stream(64, 32, "nlc1")), Is.InstanceOf<NotchLcVideoDecoder>());
      Assert.That(VideoFormatRegistry.CreateEncoder(CodecSampleOracle.Stream(64, 32, "nclc")).DescribeStream().Codec,
        Is.EqualTo(CodecTag.FromCharacters("nclc")));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheLz4PackerRoundTripsThroughTheDecodersLz4() {
    var random = new Random(5);
    var data = new byte[70000];
    for (var i = 0; i < data.Length; ++i)
      data[i] = i % 1000 < 600 ? (byte)(i / 7) : (byte)random.Next(256);
    var packed = Lz4Packer.Pack(data);
    Assert.Multiple(() => {
      Assert.That(packed.Length, Is.LessThan(data.Length));
      Assert.That(NotchLcDecoder._Lz4(packed, data.Length), Is.EqualTo(data));
    });
  }

  [Test]
  [Category("Unit")]
  public void Lz4ReferencesBeforeTheStartReadZeros() {
    // One literal, then a match of six reaching four bytes back: three zeros of history, then the literal, twice.
    byte[] packed = [0x12, 0xAA, 0x04, 0x00, 0x00];
    Assert.That(NotchLcDecoder._Lz4(packed, 7), Is.EqualTo(new byte[] { 0xAA, 0, 0, 0, 0xAA, 0, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void AllThreePackingsOfOneFrameDecodeAlike() {
    var lz4 = _Encode(CodecSampleOracle.Gradient(40, 24, 2, alpha: true));
    var frame = _Frame(lz4);
    var decoder = new NotchLcDecoder();
    var expected = decoder.Decode(lz4);
    foreach (var packet in new[] { _Packet(_LiteralLzf(frame), frame.Length, 0), _Packet(frame, frame.Length, 2) }) {
      var picture = decoder.Decode(packet);
      Assert.Multiple(() => {
        Assert.That(picture.Y, Is.EqualTo(expected.Y));
        Assert.That(picture.U, Is.EqualTo(expected.U));
        Assert.That(picture.V, Is.EqualTo(expected.V));
        Assert.That(picture.A, Is.EqualTo(expected.A));
      });
    }
  }

  [TestCase(64, 48)]
  [TestCase(37, 21)]
  [Category("Unit")]
  public void APictureComesBackClose(int width, int height) {
    var picture = CodecSampleOracle.Gradient(width, height, 3);
    var packet = _Encode(picture);
    var decoder = NotchLcVideoDecoder.Create(CodecSampleOracle.Stream(width, height, "nclc"));
    decoder.TryDecode(new(0, packet), out var decoded);
    var psnr = CodecSampleOracle.Psnr(picture.ToRgb24(), decoded.ToRgb24());
    TestContext.Out.WriteLine($"{width}x{height}: {psnr:F2} dB, {packet.Length} bytes");
    Assert.Multiple(() => {
      Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Yuv444P12));
      Assert.That(psnr, Is.GreaterThan(34.0));
    });
  }

  [Test]
  [Category("Unit")]
  public void AlphaComesBack() {
    var picture = CodecSampleOracle.Gradient(48, 32, 6, alpha: true);
    var decoder = NotchLcVideoDecoder.Create(CodecSampleOracle.Stream(48, 32, "nclc"));
    decoder.TryDecode(new(0, _Encode(picture)), out var decoded);
    var source = picture.ToRgba32();
    var worst = Enumerable.Range(0, 48 * 32).Max(i => Math.Abs(source[i * 4 + 3] - decoded.PixelData[i * 4 + 3]));
    Assert.Multiple(() => {
      Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Rgba32));
      Assert.That(worst, Is.LessThanOrEqualTo(3));
    });
  }

  [Test]
  [Category("Unit")]
  public void ForeignAndTruncatedPacketsAreRefused() {
    var packet = _Encode(CodecSampleOracle.Gradient(40, 24, 1));
    var decoder = new NotchLcDecoder();
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => decoder.Decode(new byte[64]));
      Assert.Throws<InvalidDataException>(() => decoder.Decode(packet.AsSpan(0, packet.Length - 3).ToArray()));
      Assert.Throws<NotSupportedException>(() => decoder.Decode(_Packet(new byte[40], 40, 3)));
    });
  }

  [Test]
  [Category("Unit")]
  public void AnAbsurdSizeIsRefusedBeforeAnythingIsAllocated() {
    var frame = _Frame(_Encode(CodecSampleOracle.Gradient(40, 24, 1)));
    BinaryPrimitives.WriteUInt32LittleEndian(frame, 16000);
    BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4), 16000);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => new NotchLcDecoder().Decode(_Packet(frame, frame.Length, 2)));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void DamagedPacketsAreRefusedOrDecodedWithinBudget() {
    var packet = _Encode(CodecSampleOracle.Gradient(40, 24, 2, alpha: true));
    MalformedInputProbe.Run(packet, bytes => new NotchLcDecoder().Decode(bytes));
    var frame = _Frame(packet);
    MalformedInputProbe.Run(_Packet(frame, frame.Length, 2), bytes => new NotchLcDecoder().Decode(bytes), seed: 2);
  }

  [TestCase(64, 48, false)]
  [TestCase(37, 21, true)]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void FFmpegDecodesWhatTheEncoderWritesToTheSamePlanesAsThisDecoder(int width, int height, bool alpha) {
    CodecSampleOracle.RequireFFmpegFix(9, 1, "n9.1", "NotchLC chroma and alpha fixes of November 2026 (commits dc70496d4f, 01fc714fc4, 213c4205b0)");
    var encoder = NotchLcVideoEncoder.Create(CodecSampleOracle.Stream(width, height, "nclc"));
    var decoder = NotchLcVideoDecoder.Create(encoder.DescribeStream());
    var packets = new List<CodedPacket>();
    var ours = new List<byte[]>();
    for (var i = 0; i < 3; ++i) {
      encoder.TryEncode(CodecSampleOracle.Gradient(width, height, i, alpha), i, out var packet);
      packets.Add(packet);
      decoder.TryDecode(packet, out _);
      ours.Add(_Planes(decoder));
    }
    CodecSampleOracle.WithFile(VideoIO.Mux<Mp4Writer>([encoder.DescribeStream()], packets), ".mov",
      path => CodecSampleOracle.RequireFFmpegAgrees(path, "yuva444p12le", ours));
  }

  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void FFmpegReadsAnLzfPackedFrameAsThisDecoderDoes() {
    CodecSampleOracle.RequireFFmpegFix(9, 1, "n9.1", "NotchLC chroma and alpha fixes of November 2026 (commits dc70496d4f, 01fc714fc4, 213c4205b0)");
    var stream = CodecSampleOracle.Stream(40, 24, "nclc");
    var frame = _Frame(_Encode(CodecSampleOracle.Gradient(40, 24, 7, alpha: true)));
    var packet = _Packet(_LiteralLzf(frame), frame.Length, 0);
    var decoder = NotchLcVideoDecoder.Create(stream);
    decoder.TryDecode(new(0, packet), out _);
    var encoder = NotchLcVideoEncoder.Create(stream);
    CodecSampleOracle.WithFile(VideoIO.Mux<Mp4Writer>([encoder.DescribeStream()], [new CodedPacket(0, packet, 0, 0, 1, true)]), ".mov",
      path => CodecSampleOracle.RequireFFmpegAgrees(path, "yuva444p12le", [_Planes(decoder)]));
  }

  [TestCase("alpha-blocks.mov")]
  [TestCase("alpha-macroblocks.mov")]
  [TestCase("alpha-ramp.mov")]
  [TestCase("alpha-ramp-500x300.mov")]
  [TestCase("chroma-alpha.mov")]
  [TestCase("gt_1920x734.mov")]
  [Category("Conformance")]
  [Explicit("Needs NotchLC films; point NOTCHLC_SAMPLES at a folder of them.")]
  public void ARealFilmMatchesFFmpeg(string file) {
    var path = CodecSampleOracle.Sample("NOTCHLC_SAMPLES", file);
    CodecSampleOracle.RequireFFmpegFix(9, 1, "n9.1", "NotchLC chroma and alpha fixes of November 2026 (commits dc70496d4f, 01fc714fc4, 213c4205b0)");
    var (stream, packets) = CodecSampleOracle.Read(path, NotchLcVideoDecoder.Accepts, 10);
    var decoder = NotchLcVideoDecoder.Create(stream);
    var ours = packets.Select(p => {
      decoder.TryDecode(p, out _);
      return _Planes(decoder);
    }).ToList();
    CodecSampleOracle.RequireFFmpegAgrees(path, "yuva444p12le", ours);
  }

  /// <summary>
  /// A frame whose alpha offsets point past its data: FFmpeg refuses every picture of it, and so does
  /// this decoder.
  /// </summary>
  [Test]
  [Category("Conformance")]
  [Explicit("Needs rgb-stale-alpha-fields.mov under NOTCHLC_SAMPLES.")]
  public void TheStaleAlphaFieldSampleIsRefusedAsFFmpegRefusesIt() {
    var path = CodecSampleOracle.Sample("NOTCHLC_SAMPLES", "rgb-stale-alpha-fields.mov");
    FFmpegOracle.RequireAvailable();
    var (stream, packets) = CodecSampleOracle.Read(path, NotchLcVideoDecoder.Accepts, 10);
    Assert.That(packets, Is.Not.Empty);
    foreach (var packet in packets)
      Assert.That(() => NotchLcVideoDecoder.Create(stream).TryDecode(packet, out _), Throws.InstanceOf<InvalidDataException>());
    var (decoded, _, pictures) = FFmpegOracle.TryDecodeUnscaled(path, "yuva444p12le", packets.Count, tolerateDiagnostics: true);
    Assert.That(decoded && pictures.Length > 0, Is.False, "FFmpeg decoded a picture of it");
  }

  /// <summary>
  /// The one sample of the uncompressed packing: FFmpeg measures its offsets from the start of the packet,
  /// this decoder from the start of the payload. Read the second way, the vendor file's tables tile its
  /// frame exactly; this records what it decodes to here.
  /// </summary>
  [Test]
  [Category("Conformance")]
  [Explicit("Needs rgb-format2.mov under NOTCHLC_SAMPLES.")]
  public void TheUncompressedSampleDecodesHere() {
    var path = CodecSampleOracle.Sample("NOTCHLC_SAMPLES", "rgb-format2.mov");
    var (stream, packets) = CodecSampleOracle.Read(path, NotchLcVideoDecoder.Accepts, 2);
    var decoder = NotchLcVideoDecoder.Create(stream);
    foreach (var packet in packets) {
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(packet.Data.Span[12..]), Is.EqualTo(2));
      decoder.TryDecode(packet, out var picture);
      TestContext.Out.WriteLine($"{picture.Width}x{picture.Height} {picture.Format}: framecrc 0x{CodecSampleOracle.FrameCrc(_Planes(decoder)):x8}");
    }
  }

  // ==========================================================================================

  private static byte[] _Encode(RawImage picture) {
    var encoder = NotchLcVideoEncoder.Create(CodecSampleOracle.Stream(picture.Width, picture.Height, "nclc"));
    encoder.TryEncode(picture, 0, out var packet);
    return packet.Data.ToArray();
  }

  /// <summary>The unpacked frame of an LZ4 packet.</summary>
  private static byte[] _Frame(byte[] packet)
    => NotchLcDecoder._Lz4(packet.AsSpan(16), (int)BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4)));

  private static byte[] _Packet(byte[] payload, int uncompressed, uint format) {
    var packet = new byte[16 + payload.Length];
    "1CLN"u8.CopyTo(packet);
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)uncompressed);
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), (uint)payload.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12), format);
    payload.CopyTo(packet, 16);
    return packet;
  }

  /// <summary>Valid LZF of nothing but literal runs, plus the three bytes FFmpeg's loop needs to stay running to the end.</summary>
  private static byte[] _LiteralLzf(byte[] data) {
    var output = new List<byte>();
    for (var at = 0; at < data.Length; at += 32) {
      var run = Math.Min(32, data.Length - at);
      output.Add((byte)(run - 1));
      output.AddRange(data.AsSpan(at, run).ToArray());
    }
    output.AddRange([0, 0, 0]);
    return [.. output];
  }

  /// <summary>The last picture's twelve-bit planes as FFmpeg's <c>yuva444p12le</c> lays them out.</summary>
  private static byte[] _Planes(NotchLcVideoDecoder decoder) {
    var (yuv, alpha) = decoder.LastPlanes!.Value;
    var bytes = new byte[yuv.PixelData.Length + alpha.Length * 2];
    yuv.PixelData.CopyTo(bytes, 0);
    for (var i = 0; i < alpha.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(yuv.PixelData.Length + i * 2), alpha[i]);
    return bytes;
  }
}
