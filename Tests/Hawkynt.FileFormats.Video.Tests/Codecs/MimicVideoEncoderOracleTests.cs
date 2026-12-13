using System;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class MimicVideoEncoderOracleTests {

  [TestCase(160, 120)]
  [TestCase(320, 240)]
  [Category("Conformance")]
  public void FFmpegReadsNativePlanesFromAvi(int width, int height) {
    FFmpegOracle.RequireAvailable();
    var encoder = MimicVideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height,
      TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var decoder = MimicVideoDecoder.Create(encoder.DescribeStream());
    var frameBytes = width * height * 3 / 2;
    var pixels = new byte[frameBytes];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        pixels[y * width + x] = (byte)(32 + (x + y) % 192);
    pixels.AsSpan(width * height, width * height / 4).Fill(96);
    pixels.AsSpan(width * height * 5 / 4).Fill(170);
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels };
    using var expected = new MemoryStream();
    var packets = Enumerable.Range(0, 3).Select(index => {
      if (index == 2)
        pixels[0] = 230;
      Assert.That(encoder.TryEncode(image, index, out var packet), Is.True);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      expected.Write(decoded.PixelData);
      return packet;
    }).ToArray();

    var directory = Directory.CreateTempSubdirectory("mimic-oracle");
    try {
      var input = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(input, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(input, "yuv420p", withoutSimd: true);
      Assert.That(decoded, Is.True, detail);
      Assert.That(samples, Is.EqualTo(expected.ToArray()));
    } finally {
      directory.Delete(recursive: true);
    }
  }
}
