using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Native-plane conformance, without an RGB conversion hiding sample differences.</summary>
[TestFixture]
[Category("Conformance")]
public sealed class TrueMotion2RtOracleTests {

  [Test]
  [Category("ExternalTool")]
  [TestCase(2, false)]
  [TestCase(3, false)]
  [TestCase(4, false)]
  [TestCase(2, true)]
  [TestCase(3, true)]
  [TestCase(4, true)]
  public void FFmpegReadsEveryWrittenFrame(int bits, bool half) {
    FFmpegOracle.RequireAvailable();
    const int width = 32, height = 16;
    var encoder = TrueMotion2RtVideoEncoder.CreateWithOptions(TrueMotion2RtVideoCodecTests._Stream(width, height), bits, half);
    var decoder = TrueMotion2RtVideoDecoder.Create(encoder.DescribeStream());
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    var random = new Random(1435);
    for (var i = 0; i < 3; ++i) {
      var data = new byte[width * height * 9 / 8];
      random.NextBytes(data);
      var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv410P8, PixelData = data };
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      packets.Add(packet);
      Assert.That(decoder.TryDecode(packet, out var reconstructed), Is.True);
      expected.AddRange(reconstructed.PixelData);
    }

    var folder = Directory.CreateTempSubdirectory("tr20-oracle");
    try {
      var path = Path.Combine(folder.FullName, "clip.avi");
      File.WriteAllBytes(path, VideoFormatRegistry.Mux(VideoFormat.Avi, [encoder.DescribeStream()], packets));
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodeUnscaled(path, "yuv410p");
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()), "native YUV410 sample equality on all three frames");
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  [Explicit("Point TR20_SAMPLES at the FFmpeg FATE duck directory.")]
  [TestCase("tr20_low.avi")]
  [TestCase("tr20_mid.avi")]
  [TestCase("tr20_high.avi")]
  public void EveryRealSampleFrameMatchesFFmpeg(string name) {
    var directory = Environment.GetEnvironmentVariable("TR20_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive("Set TR20_SAMPLES to a copy of https://fate-suite.ffmpeg.org/duck/.");
    var path = Path.Combine(directory!, name);
    if (!File.Exists(path))
      Assert.Inconclusive($"Missing FATE sample {path}.");
    FFmpegOracle.RequireAvailable();

    var bytes = File.ReadAllBytes(path);
    var stream = VideoFormatRegistry.ReadStreams(bytes).First(static s => s.Kind == MediaStreamKind.Video);
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    var expected = new List<byte>();
    var frameCount = 0;
    foreach (var packet in VideoFormatRegistry.ReadPackets(bytes, stream.Index)) {
      if (packet.Data.IsEmpty)
        continue;
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      Assert.That(picture.Format, Is.EqualTo(PixelFormat.Yuv410P8));
      Assert.That(picture.Width % 4, Is.Zero, "all chroma samples must be defined for a full-plane comparison");
      Assert.That(picture.Height % 4, Is.Zero);
      expected.AddRange(picture.PixelData);
      ++frameCount;
    }
    Assert.That(frameCount, Is.GreaterThan(0));
    var (decoded, detail, pictures) = FFmpegOracle.TryDecodeUnscaled(path, "yuv410p");
    Assert.That(decoded, Is.True, detail);
    Assert.That(pictures, Is.EqualTo(expected.ToArray()), $"{frameCount} native frames in {name}");
  }
}
