using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.Frwu;

/// <summary>
/// FRWU (Forward Uncompressed), <c>FRWU</c>: the encoder beside <see cref="FrwuVideoDecoderTests"/>,
/// checked by round trip through the decoder, by the packet layout it writes, and by ffmpeg reading
/// back what it writes.
/// </summary>
[TestFixture]
public sealed class FrwuVideoEncoderTests {

  [Test]
  [Category("Unit")]
  public void FrwuHasAnEncoderOfItsOwn() {
    var entry = VideoFormatRegistry.AllEncoders.FirstOrDefault(e => e.CodecName == "Forward Uncompressed (FRWU)");
    Assert.That(entry, Is.Not.Null);
    Assert.That(entry!.Codec, Is.EqualTo(CodecTag.FromCharacters("FRWU")));
    Assert.That(entry.VerifiedBy, Does.Contain(ConformanceOracle.FFmpeg));
  }

  [Test]
  [Category("Unit")]
  public void OddWidthIsRefusedByName() {
    Assert.Throws<NotSupportedException>(() => FrwuVideoEncoder.Create(_Stream(33, 17)));
    Assert.Throws<NotSupportedException>(() => FrwuVideoEncoder.Create(_Stream(1, 1)));
  }

  [Test]
  [Category("Unit")]
  public void ThePacketCarriesTheMarkerTwoFieldHeadersAndTheTwoFields() {
    // 4x3: the top field takes two rows of eight bytes, the bottom one a single row of eight, behind
    // the marker and the two headers — and the bottom field's flags carry the 0x80 the FATE films do.
    var encoder = FrwuVideoEncoder.Create(_Stream(4, 3));
    Assert.That(encoder.TryEncode(_PatternYuv422P8(4, 3, 1), 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);

    var data = packet.Data.ToArray();
    Assert.Multiple(() => {
      Assert.That(data.Length, Is.EqualTo(4 + 8 + 16 + 8 + 8));
      Assert.That(data[..4], Is.EqualTo("FRW1"u8.ToArray()));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4, 4)), Is.EqualTo(0u), "the top field carries no flag");
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8, 4)), Is.EqualTo(16u), "two rows of eight bytes");
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(28, 4)), Is.EqualTo(0x8000_0000u), "the bottom field's flags carry 0x80 in the top byte");
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(32, 4)), Is.EqualTo(8u), "one row of eight bytes");
    });
  }

  [Test]
  [Category("Unit")]
  [TestCase(16, 8)]
  [TestCase(34, 18)]
  [TestCase(8, 5)]   // an odd height, which nothing about 4:2:2 forbids
  [TestCase(2, 2)]
  public void PicturesRoundTripThroughTheDecoder(int width, int height) {
    var encoder = FrwuVideoEncoder.Create(_Stream(width, height));
    var decoder = FrwuVideoDecoder.Create(encoder.DescribeStream());

    foreach (var seed in new[] { 0, 3, 17 }) {
      var picture = _PatternYuv422P8(width, height, seed);
      Assert.That(encoder.TryEncode(picture, seed, out var packet), Is.True);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Yuv422P8));
      Assert.That(decoded.PixelData, Is.EqualTo(picture.PixelData), $"seed {seed} at {width}x{height}");
    }
  }

  [Test]
  [Category("Unit")]
  public void AFrameOfAnotherGeometryThanTheStreamIsRefused() {
    var encoder = FrwuVideoEncoder.Create(_Stream(16, 8));
    Assert.That(() => encoder.TryEncode(_PatternYuv422P8(8, 16, 0), 0, out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("16x8"));
  }

  [Test]
  [Category("Conformance")]
  [TestCase(320, 240)]
  [TestCase(64, 48)]
  [TestCase(16, 17)]  // an odd height
  public void EncodedStreamDecodesBitExactInFFmpeg(int width, int height) {
    FFmpegOracle.RequireAvailable();

    var frames = new[] {
      _ConstantYuv422P8(width, height, 0),
      _PatternYuv422P8(width, height, 3),
      _PatternYuv422P8(width, height, 17),
    };

    var encoder = FrwuVideoEncoder.Create(_Stream(width, height));
    var packets = new List<CodedPacket>();
    foreach (var frame in frames) {
      Assert.That(encoder.TryEncode(frame, packets.Count, out var packet), Is.True);
      packets.Add(packet);
    }

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
    var path = Path.Combine(Path.GetTempPath(), $"frwu-{width}x{height}-{Guid.NewGuid():N}.avi");
    try {
      File.WriteAllBytes(path, avi);
      var frameBytes = width * height * 2;
      var (decoded, output, raw) = FFmpegOracle.TryDecodePicturesAs(path, width, height, frames.Length, "yuv422p", frameBytes);
      Assert.That(decoded, Is.True, output);

      var expected = frames.SelectMany(static f => f.PixelData).ToArray();
      Assert.That(raw, Is.EqualTo(expected));
    } finally {
      try { File.Delete(path); } catch { /* best effort */ }
    }
  }

  // ============================================================================================

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("FRWU"),
    Handler = CodecTag.FromCharacters("FRWU"),
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  private static RawImage _ConstantYuv422P8(int width, int height, byte value) {
    var data = new byte[width * height * 2];
    Array.Fill(data, value);
    return new() { Width = width, Height = height, Format = PixelFormat.Yuv422P8, PixelData = data };
  }

  private static RawImage _PatternYuv422P8(int width, int height, int seed) {
    var cw = width / 2;
    var yLen = width * height;
    var cLen = cw * height;
    var data = new byte[yLen + 2 * cLen];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      data[y * width + x] = (byte)((x * 7 + y * 11 + seed * 29) & 0xFF);
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < cw; ++x) {
      data[yLen + y * cw + x] = (byte)((x * 13 + y * 5 + seed * 17) & 0xFF);
      data[yLen + cLen + y * cw + x] = (byte)((x * 19 + y * 3 + seed * 23) & 0xFF);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Yuv422P8, PixelData = data };
  }
}