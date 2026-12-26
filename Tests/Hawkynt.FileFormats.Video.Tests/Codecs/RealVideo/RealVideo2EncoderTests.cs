using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.RealMedia;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.RealVideo.Tests;

[TestFixture]
public sealed class RealVideo2EncoderTests {

  /// <summary>A textured picture whose content moves two samples right and one down each picture.</summary>
  internal static byte Moving(int x, int y, int n) {
    x -= 2 * n;
    y -= n;
    return (byte)(40 + ((x * 7 + y * 3) & 63) + (((x >> 3) ^ (y >> 3)) & 1) * 100);
  }

  internal static (MediaStreamInfo Stream, List<CodedPacket> Packets) Encode(
    int width, int height, int count, Func<int, int, int, byte> luma) {
    var (stream, packets, _) = EncodeWithSources(width, height, count, luma);
    return (stream, packets);
  }

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets, List<RawImage> Sources) EncodeWithSources(
    int width, int height, int count, Func<int, int, int, byte> luma) {
    var encoder = RealVideo2Encoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("RV20"),
      Width = width, Height = height, FrameRate = new Rational(10, 1), TimeBase = new Rational(1, 10),
    });
    var packets = new List<CodedPacket>();
    var sources = new List<RawImage>();
    for (var n = 0; n < count; ++n) {
      var picture = Picture(width, height, n, luma);
      sources.Add(picture);
      Assert.That(encoder.TryEncode(picture, n, out var packet), Is.True);
      packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());
    return (encoder.DescribeStream(), packets, sources);
  }

  internal static RawImage Picture(int width, int height, int n, Func<int, int, int, byte> luma) {
    var chromaWidth = (width + 1) >> 1;
    var chromaHeight = (height + 1) >> 1;
    var pixels = new byte[width * height + 2 * chromaWidth * chromaHeight];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        pixels[y * width + x] = luma(x, y, n);
    for (var y = 0; y < chromaHeight; ++y)
      for (var x = 0; x < chromaWidth; ++x) {
        pixels[width * height + y * chromaWidth + x] = (byte)(128 + ((x - n) & 31) - 16);
        pixels[width * height + chromaWidth * chromaHeight + y * chromaWidth + x] = (byte)(128 + ((y + n) & 15) - 8);
      }
    return new() { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels };
  }

  private static double _PeakSignalToNoise(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b) {
    double sum = 0;
    for (var i = 0; i < a.Length; ++i)
      sum += (a[i] - b[i]) * (a[i] - b[i]);
    var mse = sum / a.Length;
    return mse == 0 ? double.PositiveInfinity : 10 * Math.Log10(255d * 255 / mse);
  }

  [Test]
  [Category("Unit")]
  public void TheEncoderDescribesVersionTwoPointOne() {
    var stream = Encode(176, 144, 0, Moving).Stream;
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("RV20")));
      Assert.That(stream.CodecId, Is.EqualTo("V_REAL/RV20"));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 8, 0x20, 0x10, 0x30, 0x01 }));
      Assert.That(RealVideo2Decoder.Accepts(stream), Is.True);
    });
  }

  [Test]
  [Category("Unit")]
  public void TheRegistryReachesTheEncoder() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("RV20"), Width = 64, Height = 48,
    };
    Assert.That(VideoFormatRegistry.CreateEncoder(stream), Is.InstanceOf<RealVideo2Encoder>());
  }

  [TestCase(0, 48)]
  [TestCase(65536, 48)]
  [TestCase(4096, 4096)]
  [Category("Unit")]
  public void ASizeItCannotAddress_IsRefused(int width, int height)
    => Assert.Throws<NotSupportedException>(() => RealVideo2Encoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("RV20"), Width = width, Height = height,
    }));

  [TestCase(176, 144)]
  [TestCase(100, 76)]
  [TestCase(17, 9)]
  [Category("Unit")]
  public void IntraAndPredictedPicturesComeBackClose(int width, int height) {
    var (stream, packets, sources) = EncodeWithSources(width, height, 14, Moving);
    var decoder = RealVideo2Decoder.Create(stream);
    Assert.That(packets.Select(static p => p.IsKeyFrame).ToArray(),
      Is.EqualTo(Enumerable.Range(0, 14).Select(static n => n % 12 == 0).ToArray()));
    for (var n = 0; n < packets.Count; ++n) {
      Assert.That(decoder.TryDecode(packets[n], out var picture), Is.True, $"picture {n}");
      var lumaSize = width * height;
      var psnr = _PeakSignalToNoise(sources[n].PixelData.AsSpan(0, lumaSize), picture.PixelData.AsSpan(0, lumaSize));
      Assert.That(psnr, Is.GreaterThan(30), $"picture {n}");
    }
    Assert.That(decoder.Flush(), Is.Empty);
  }

  [Test]
  [Category("Unit")]
  public void AStillPictureCostsAlmostNothingOnceSent() {
    var (_, packets) = Encode(176, 144, 3, static (x, y, _) => (byte)(x * y & 255));
    Assert.That(packets[1].Data.Length, Is.LessThan(packets[0].Data.Length / 20));
  }

  [Test]
  [Category("Unit")]
  public void APictureTooLargeForOnePacketIsCutAtItsSlices() {
    var random = new Random(7);
    var noise = new byte[640 * 480];
    random.NextBytes(noise);
    var (stream, packets) = Encode(640, 480, 1, (x, y, _) => noise[y * 640 + x]);
    var packet = packets[0];
    Assert.That(packet.FragmentOffsets!.Count, Is.GreaterThan(1));
    Assert.That(packet.Data.Length, Is.GreaterThan(65521));
    Assert.That(RealVideo2Decoder.Create(stream).TryDecode(packet, out _), Is.True);
  }

  [TestCase(176, 144)]
  [TestCase(100, 76)]
  [TestCase(640, 480)]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void FFmpegDecodesTheWrittenFilmAsThisDecoderDoes(int width, int height) {
    FFmpegOracle.RequireAvailable();
    FFmpegOracle.RequireComponent("decoder", "rv20");
    var random = new Random(width);
    var noise = new byte[width * height];
    random.NextBytes(noise);
    var (stream, packets) = Encode(width, height, 14,
      width == 640 ? (x, y, n) => (byte)(noise[y * width + x] / 2 + Moving(x, y, n) / 2) : Moving);
    var decoder = RealVideo2Decoder.Create(stream);
    var expected = new List<byte>();
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      expected.AddRange(picture.PixelData);
    }

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".rm");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<RealMediaWriter>([stream], packets));
      var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "yuv420p");
      Assert.That(decoded, Is.True, detail);
      Assert.That(samples.Length, Is.EqualTo(expected.Count));
      Assert.That(samples, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }
}
