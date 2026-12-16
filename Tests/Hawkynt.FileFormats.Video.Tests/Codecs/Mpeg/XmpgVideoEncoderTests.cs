using System;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using FileFormat.Matroska;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Mpeg.Tests;

[TestFixture]
public sealed class XmpgVideoEncoderTests {

  [TestCase(1, 1)]
  [TestCase(17, 13)]
  [TestCase(64, 48)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void EveryEncodedFrameCanBeDecodedAfterASeek(int width, int height) {
    var stream = XmpgVideoDecoderTests.Stream(width: width, height: height);
    var encoder = XmpgVideoEncoder.Create(stream);
    var described = encoder.DescribeStream();
    Assert.That(described.Codec, Is.EqualTo(stream.Codec));
    Assert.That(described.Handler, Is.EqualTo(stream.Codec));
    foreach (var (value, timestamp) in new[] { (64, 7L), (192, 8L) }) {
      var source = Picture(width, height, value);
      Assert.That(encoder.TryEncode(source, timestamp, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(timestamp));
      Assert.That(packet.DecodeTimestamp, Is.EqualTo(timestamp));
      Assert.That(packet.Duration, Is.EqualTo(1));
      Assert.That(packet.Data.Span[..4].ToArray(), Is.EqualTo(new byte[] { 0, 0, 1, 0xB3 }));
      var decoder = XmpgVideoDecoder.Create(described);
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      Assert.That(frame.Width, Is.EqualTo(width));
      Assert.That(frame.Height, Is.EqualTo(height));
      Assert.That(frame.PixelData.ToArray().All(sample => Math.Abs(sample - value) <= 4), Is.True);
    }
    Assert.That(encoder.Flush(), Is.Empty);
  }

  [Test]
  [Category("Unit")]
  public void AviAndMatroskaPreserveTheFourCcAndPackets() {
    var encoder = VideoFormatRegistry.CreateEncoder(XmpgVideoDecoderTests.Stream());
    Assert.That(encoder.TryEncode(Picture(16, 16, 100), 0, out var packet), Is.True);
    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [packet]);
    var fromAvi = VideoFormatRegistry.ReadStreams(avi).Single();
    Assert.That(fromAvi.Codec, Is.EqualTo(CodecTag.FromCharacters("XMPG")));
    Assert.That(fromAvi.CodecPrivateData.Length, Is.GreaterThanOrEqualTo(40));
    var aviPackets = VideoFormatRegistry.ReadPackets(avi).ToArray();
    Assert.That(aviPackets.Single().Data.ToArray(), Is.EqualTo(packet.Data.ToArray()));
    var mkv = VideoIO.Mux<MatroskaWriter>([fromAvi], aviPackets);
    var fromMkv = VideoFormatRegistry.ReadStreams(mkv).Single();
    Assert.That(fromMkv.Codec, Is.EqualTo(fromAvi.Codec));
    Assert.That(VideoFormatRegistry.ReadPackets(mkv).Single().Data.ToArray(), Is.EqualTo(packet.Data.ToArray()));
    Assert.That(VideoFormatRegistry.DecodeFrames(avi).Count(), Is.EqualTo(1));
    Assert.That(VideoFormatRegistry.DecodeFrames(mkv).Count(), Is.EqualTo(1));
  }

  internal static RawImage Picture(int width, int height, int value) {
    var pixels = new byte[width * height * 3];
    Array.Fill(pixels, (byte)value);
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }
}
