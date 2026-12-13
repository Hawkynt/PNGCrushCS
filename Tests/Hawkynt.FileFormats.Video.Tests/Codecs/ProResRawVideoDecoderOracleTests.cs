using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mp4;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class ProResRawVideoDecoderOracleTests {

  [TestCase("PRORES_RAW_APRN_SAMPLE", "aprn")]
  [TestCase("PRORES_RAW_APRH_SAMPLE", "aprh")]
  [Category("Oracle")]
  public void CameraFramesMatchTheNativeBayerOracle(string variable, string tag) {
    var path = Environment.GetEnvironmentVariable(variable);
    if (string.IsNullOrWhiteSpace(path))
      Assert.Inconclusive($"Set {variable} to a camera MOV file containing {tag}.");
    FFmpegOracle.RequireAvailable();

    var container = Mp4Reader.FromFile(new FileInfo(path!));
    var stream = Mp4Container.Streams(container).First(s => s.Kind == MediaStreamKind.Video);
    Assert.That(stream.Codec.ToString(), Is.EqualTo(tag));
    var packets = Mp4Container.ReadPackets(container, stream.Index).Where(p => !p.Data.IsEmpty).Take(3).ToArray();
    Assert.That(packets, Is.Not.Empty);
    // The RAW scalar transform uses the natural coefficient order. Disable SIMD to avoid
    // FFmpeg's documented AVX2 ProRes RAW coefficient-permutation regression.
    var oracle = FFmpegOracle.TryDecodeUnscaled(path!, "bayer_rggb16le", maxFrames: packets.Length, withoutSimd: true);
    Assert.That(oracle.Decoded, Is.True, oracle.Output);

    var at = 0;
    var decoder = ProResRawVideoDecoder.Create(stream);
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Cfa16));
      Assert.That(frame.Width, Is.EqualTo(stream.Width));
      Assert.That(frame.Height, Is.EqualTo(stream.Height));
      Assert.That(oracle.Pictures.Length - at, Is.GreaterThanOrEqualTo(frame.PixelData.Length));
      Assert.That(frame.PixelData, Is.EqualTo(oracle.Pictures.AsSpan(at, frame.PixelData.Length).ToArray()));
      at += frame.PixelData.Length;
    }
    Assert.That(at, Is.EqualTo(oracle.Pictures.Length));
  }
}
