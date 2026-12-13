using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Codecs.H264;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class Imm5VideoCodecTests {

  [TestCase(1, "42801EF40B0F88")]
  [TestCase(2, "42801EF40583E2")]
  [TestCase(3, "42801EF40581E880")]
  [TestCase(4, "42801EF40B04A2")]
  [TestCase(5, "42801EF405812880")]
  [TestCase(6, "42801EF405809220")]
  [TestCase(7, "42001E9A740B0FC8")]
  [TestCase(8, "42001E9A740583F2")]
  [TestCase(9, "42001E9A740581EC80")]
  [TestCase(10, "42001E9A740B04B2")]
  [TestCase(11, "42001E9A7405812C80")]
  [TestCase(12, "42001E9A7405809320")]
  [TestCase(17, "42801EF40B04A2")]
  [TestCase(18, "42801EF405812880")]
  [Category("Unit")]
  public void FixedIndexRestoresExactlyTheReferenceParameterSets(int index, string sps) {
    byte[] slice = [0, 0, 0, 1, 0x65, 0x80];
    foreach (var type in new byte[] { 2, 1 }) {
      var wrapped = Imm5Packet.Wrap(slice, type, (byte)index);
      var expected = Convert.FromHexString("0000000167" + sps + "0000000168" + (type == 2 ? "DE3C80" : "CE3228") + "000000016580");
      Assert.That(Imm5Packet.Unwrap(wrapped, out var hevc).ToArray(), Is.EqualTo(expected));
      Assert.That(hevc, Is.False);
    }
  }

  [Test]
  [Category("Unit")]
  public void InBandAvcAndHevcAreNotGivenAvcParameterSets() {
    byte[] data = [0, 0, 0, 1, 0x40, 1, 0x80];
    Assert.That(Imm5Packet.Unwrap(data, out var rawHevc).ToArray(), Is.EqualTo(data));
    Assert.That(rawHevc, Is.False);
    Assert.That(Imm5Packet.Unwrap(Imm5Packet.Wrap(data, 10, 0), out var hevc).ToArray(), Is.EqualTo(data));
    Assert.That(hevc, Is.True);
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndUnknownNonAnnexBPacketsAreRefused() {
    var truncated = Imm5Packet.Wrap([0, 0, 1, 0x65, 0x80], 2, 1);
    BinaryPrimitives.WriteUInt32LittleEndian(truncated.AsSpan(4), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => Imm5Packet.Unwrap(truncated, out _));
    Assert.Throws<InvalidDataException>(() => Imm5Packet.Unwrap(new byte[23], out _));
    Assert.Throws<InvalidDataException>(() => Imm5Packet.Unwrap(Imm5Packet.Wrap([1, 2, 3], 2, 99), out _));
  }

  [TestCase(352, 240, 1)]
  [TestCase(704, 240, 2)]
  [TestCase(704, 480, 3)]
  [TestCase(352, 288, 4)]
  [TestCase(704, 288, 5)]
  [TestCase(704, 576, 6)]
  [TestCase(18, 30, 0)]
  [TestCase(2, 2, 0)]
  [TestCase(1920, 1080, 0)]
  [Category("Unit")]
  public void EncodedKeyFrameDecodesIndependentlyAtItsDeclaredSize(int width, int height, int index) {
    var encoder = Imm5VideoEncoder.Create(_Stream(width, height));
    var image = _Image(width, height, 17);
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.Data.Span[10], Is.EqualTo(index));
    var decoder = Imm5VideoDecoder.Create(encoder.DescribeStream());
    var decoded = decoder.TryDecode(packet, out var first) ? new[] { first }.Concat(decoder.Flush()).ToArray() : decoder.Flush().ToArray();
    Assert.That(decoded, Has.Length.EqualTo(1));
    Assert.That(decoded[0].PixelData, Is.EqualTo(image.PixelData));
    Assert.That(VideoFormatRegistry.CanDecode(encoder.DescribeStream()), Is.True);
  }

  [TestCase(1, 352, 240)]
  [TestCase(2, 704, 240)]
  [TestCase(3, 704, 480)]
  [TestCase(4, 352, 288)]
  [TestCase(5, 704, 288)]
  [TestCase(6, 704, 576)]
  [TestCase(7, 352, 240)]
  [TestCase(8, 704, 240)]
  [TestCase(9, 704, 480)]
  [TestCase(10, 352, 288)]
  [TestCase(11, 704, 288)]
  [TestCase(12, 704, 576)]
  [Category("Unit")]
  public void BothPpsVariantsDecodePicturesUnderEveryFixedSps(int index, int width, int height) {
    var stream = _Stream(width, height);
    var avc = H264VideoEncoder.Create(stream);
    var image = _Image(width, height, 17);
    Array.Fill(image.PixelData, (byte)128);
    foreach (var type in new byte[] { 1, 2 }) {
      var slice = avc.EncodeIndependentIdr(image, Imm5Packet.Sequence((byte)index), Imm5Packet.Picture(type), 0);
      var decoder = Imm5VideoDecoder.Create(stream);
      Assert.That(decoder.TryDecode(new(0, Imm5Packet.Wrap(slice, type, (byte)index)), out var result), Is.True);
      Assert.That(result.PixelData, Is.EqualTo(image.PixelData));
    }
  }

  [Test]
  [Category("Conformance")]
  [Explicit("Point IMM5_SAMPLES at the public IMM5 AVI sample directory.")]
  public void EveryPictureOfTheRealImm5SampleMatchesFFmpeg()
    => RealSampleComparison.Run("IMM5_SAMPLES", Imm5VideoDecoder.Accepts, "yuv420p");

  [Test]
  [Category("Unit")]
  public void EmptyPacketsDoNotInventPicturesAndOddDimensionsAreRefused() {
    var decoder = Imm5VideoDecoder.Create(_Stream(352, 240));
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out _), Is.False);
    Assert.Throws<NotSupportedException>(() => Imm5VideoEncoder.Create(_Stream(17, 16)));
  }

  [Test]
  [Category("Unit")]
  public void InBandAvcRetainsReferencesAndReorderStateAcrossEmptyPackets() {
    var stream = _Stream(16, 16);
    var avc = H264VideoEncoder.Create(stream);
    var packets = new List<CodedPacket>();
    for (var index = 0; index < 3; ++index)
      if (avc.TryEncode(_Image(16, 16, index), index, out var packet))
        packets.Add(packet);
    packets.AddRange(avc.Flush());

    var described = avc.DescribeStream();
    var configuration = H264DecoderConfiguration.TryParse(described.CodecPrivateData)!;
    var native = H264VideoDecoder.Create(described);
    var imm5 = Imm5VideoDecoder.Create(stream);
    var expected = new List<byte[]>();
    var actual = new List<byte[]>();

    foreach (var packet in packets) {
      if (native.TryDecode(packet, out var frame))
        expected.Add(frame.PixelData);

      using var annexB = new MemoryStream();
      if (packet.IsKeyFrame)
        foreach (var set in configuration.SequenceParameterSets.Concat(configuration.PictureParameterSets)) {
          annexB.Write([0, 0, 0, 1]);
          annexB.Write(set);
        }

      var data = packet.Data.Span;
      while (!data.IsEmpty) {
        var length = BinaryPrimitives.ReadInt32BigEndian(data);
        annexB.Write([0, 0, 0, 1]);
        annexB.Write(data.Slice(4, length));
        data = data[(4 + length)..];
      }

      if (imm5.TryDecode(packet with { Data = Imm5Packet.Wrap(annexB.ToArray(), 2, 0) }, out var decoded))
        actual.Add(decoded.PixelData);
      Assert.That(imm5.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out _), Is.False);
    }

    expected.AddRange(native.Flush().Select(frame => frame.PixelData));
    actual.AddRange(imm5.Flush().Select(frame => frame.PixelData));
    Assert.That(actual, Has.Count.EqualTo(3));
    Assert.That(actual, Is.EqualTo(expected));
  }

  [TestCase(352, 240)]
  [TestCase(18, 30)]
  [Category("Oracle")]
  public void FFmpegReadsEveryEncodedAviFrameExactly(int width, int height) {
    FFmpegOracle.RequireAvailable();
    var encoder = Imm5VideoEncoder.Create(_Stream(width, height));
    var images = new[] { _Image(width, height, 17), _Image(width, height, 42) };
    var packets = images.Select((image, index) => {
      Assert.That(encoder.TryEncode(image, index, out var packet), Is.True);
      return packet;
    }).ToArray();
    var directory = Directory.CreateTempSubdirectory("imm5-oracle");
    try {
      var path = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (read, diagnostics, pixels) = FFmpegOracle.TryDecodePicturesAs(path, width, height, images.Length, "yuv420p", width * height * 3 / 2);
      Assert.That(read, Is.True, diagnostics);
      Assert.That(pixels, Is.EqualTo(images.SelectMany(image => image.PixelData).ToArray()));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("IMM5"),
    Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
  };

  private static RawImage _Image(int width, int height, int seed) {
    var data = new byte[width * height * 3 / 2];
    new Random(seed).NextBytes(data);
    return new() { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = data, ColorInfo = RawImageColorInfo.Bt601Limited };
  }
}
