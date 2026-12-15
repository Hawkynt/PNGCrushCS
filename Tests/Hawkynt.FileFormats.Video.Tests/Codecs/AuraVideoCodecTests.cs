using System;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class AuraVideoDecoderTests {

  internal static MediaStreamInfo Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AURA"),
    Handler = CodecTag.FromCharacters("AURA"), Width = width, Height = height,
    TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };

  [Test]
  public void FrameTablesAreSharedByRowsButPredictorsRestart() {
    var data = new byte[60];
    "YUV411"u8.CopyTo(data);
    data[1] = 99;
    data[17] = 5;
    data[18] = unchecked((byte)-7);
    data[33] = 16;
    data[34] = unchecked((byte)-16);
    byte[] rows = [0x82, 0x91, 0x21, 0x11, 0x21, 0x12, 0x43, 0x50, 0, 0, 0, 0];
    rows.CopyTo(data, 48);
    var decoder = AuraVideoDecoder.Create(Stream(8, 2));
    var planes = decoder.DecodeCodedPlanes(data);
    Assert.That(planes[0], Is.EqualTo(new byte[] { 32, 37, 42, 35, 40, 45, 38, 43, 48, 48, 48, 48, 48, 48, 48, 48 }));
    Assert.That(planes[1], Is.EqualTo(new byte[] { 128, 144, 64, 64 }));
    Assert.That(planes[2], Is.EqualTo(new byte[] { 144, 128, 80, 80 }));
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.That(frame.PixelData.Length, Is.EqualTo(48));
  }

  [Test]
  public void PackedUyvyIsBottomUpAndEmptyPacketsDoNotDecode() {
    var decoder = AuraVideoDecoder.Create(Stream(4, 2));
    byte[] raw = [128, 80, 128, 80, 128, 80, 128, 80, 128, 16, 128, 16, 128, 16, 128, 16];
    Assert.That(decoder.TryDecode(new(0, raw), out var frame), Is.True);
    Assert.That(frame.PixelData.Take(12), Is.All.EqualTo(0));
    Assert.That(frame.PixelData.Skip(12), Is.All.EqualTo(75));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
  }

  [TestCase(1)]
  [TestCase(5)]
  public void IncompleteGroupsAreRefused(int width) {
    Assert.Throws<NotSupportedException>(() => AuraVideoDecoder.Create(Stream(width, 1)));
    Assert.Throws<NotSupportedException>(() => AuraVideoEncoder.Create(Stream(width, 1)));
  }

  [Test]
  public void BadPacketLengthIsRefused() {
    var decoder = AuraVideoDecoder.Create(Stream(4, 1));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[50]), out _));
    Assert.Throws<InvalidDataException>(() => decoder.DecodeCodedPlanes(new byte[50]));
  }
}

[TestFixture]
public sealed class AuraVideoEncoderTests {

  [TestCase(4, 1)]
  [TestCase(12, 7)]
  [TestCase(1920, 1080)]
  public void QuantisedPlanesAreBoundedAndFramesAreIndependent(int width, int height) {
    var stream = AuraVideoDecoderTests.Stream(width, height);
    var encoder = AuraVideoEncoder.Create(stream);
    var decoder = AuraVideoDecoder.Create(encoder.DescribeStream());
    var n = width * height;
    var source = new byte[n * 3];
    for (var i = 0; i < n; ++i) {
      source[i] = (byte)(i % 256);
      source[n + i] = 128;
      source[2 * n + i] = 64;
    }
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv444P8, PixelData = source };
    Assert.That(encoder.TryEncode(image, 7, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.Data.Length, Is.EqualTo(48 + n * 3 / 4));
    Assert.That(packet.Data.Span[..6].ToArray(), Is.EqualTo("YUV411"u8.ToArray()));
    var planes = decoder.DecodeCodedPlanes(packet.Data.Span);
    for (var i = 0; i < n; ++i)
      if (Math.Abs(source[i] - planes[0][i]) > 15)
        Assert.Fail($"Luma sample {i} exceeds the 15-unit quantisation bound.");
    Assert.That(planes[1], Is.All.EqualTo(128));
    Assert.That(planes[2], Is.All.EqualTo(64));
    Assert.That(AuraVideoDecoder.Create(stream).DecodeCodedPlanes(packet.Data.Span)[0], Is.EqualTo(planes[0]));
  }

  [Test]
  [Category("Conformance")]
  public void AviWriterOutputMatchesFFmpegPlanarSamples() {
    FFmpegOracle.RequireAvailable();
    const int width = 12, height = 7, n = width * height;
    var source = new byte[n * 3];
    for (var i = 0; i < n; ++i)
      source[i] = (byte)(i * 3);
    source.AsSpan(n, n).Fill(80);
    source.AsSpan(n * 2, n).Fill(160);
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv444P8, PixelData = source };
    var encoder = AuraVideoEncoder.Create(AuraVideoDecoderTests.Stream(width, height));
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    var path = Path.Combine(Path.GetTempPath(), $"aura-{Guid.NewGuid():N}.avi");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [packet]));
      var (decoded, output, raw) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 1, "yuv411p", n * 3 / 2);
      Assert.That(decoded, Is.True, output);
      var expected = AuraVideoDecoder.Create(encoder.DescribeStream()).DecodeCodedPlanes(packet.Data.Span);
      Assert.That(raw, Is.EqualTo(expected.SelectMany(static p => p).ToArray()));
    } finally {
      File.Delete(path);
    }
  }
}
