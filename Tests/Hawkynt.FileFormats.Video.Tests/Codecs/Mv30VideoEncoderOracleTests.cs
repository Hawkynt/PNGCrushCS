using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class Mv30VideoEncoderOracleTests {

  [TestCase(32, 32, 75)]
  [TestCase(32, 32, 100)]
  [TestCase(17, 19, 75)]
  [Category("Conformance")]
  public void FFmpegDecodesEveryWrittenPictureExactly(int width, int height, int quality) {
    FFmpegOracle.RequireAvailable();
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MV30"),
      Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    };
    var encoder = Mv30VideoEncoder.Create(stream, quality);
    var decoder = Mv30VideoDecoder.Create(encoder.DescribeStream());
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    for (var i = 0; i < 6; ++i) {
      // Constant, horizontal low frequencies and high frequencies, a repeated frame, then moved blocks.
      var pixels = new byte[width * height + 2 * ((width + 1) / 2) * ((height + 1) / 2)];
      Array.Fill(pixels, (byte)128);
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x)
          pixels[y * width + x] = i switch {
            0 => 144,
            1 => (byte)(100 + x % 8 * 4),
            2 or 3 => (byte)(64 + ((x + y) % 2) * 128),
            4 => (byte)(32 + ((x * 11 + y * 17 + (x / 16) * 41) % 192)),
            _ => (byte)(32 + ((((x + 16) % 32) * 11 + y * 17 + (((x + 16) % 32) / 16) * 41) % 192)),
          };
      var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels };
      Assert.That(encoder.TryEncode(image, i, out var packet), Is.True);
      packets.Add(packet);
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      expected.AddRange(picture.PixelData);
    }

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".avi");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "yuv420p");
      Assert.That(decoded, Is.True, detail);
      Assert.That(samples, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  /// <summary>Point MV30_SAMPLES at the directory containing samples.ffmpeg.org/V-codecs/mv30.avi.</summary>
  [Test]
  [Category("Conformance")]
  [Explicit("Needs the real MV30 AVI; point MV30_SAMPLES at its directory.")]
  public void EveryPictureOfTheRealFilmMatchesFFmpeg()
    => RealSampleComparison.Run("MV30_SAMPLES", Mv30VideoDecoder.Accepts, "yuv420p");
}
