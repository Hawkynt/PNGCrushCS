using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Bink;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;
using NUnit.Framework;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// The Bink Video 1 encoder: lossless and lossy films through this package's decoder and FFmpeg's, the
/// packet layout, key frames and the refusals.
/// </summary>
[TestFixture]
public sealed class BinkVideoEncoderTests {

  private static MediaStreamInfo _Request(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("BIKi"),
    Width = width, Height = height, TimeBase = new(1, 25), FrameRate = new(25, 1),
  };

  /// <summary>A YUV 4:2:0 picture with flat areas, edges, gradients and noise, moving with <paramref name="frame"/>.</summary>
  private static RawImage _Picture(int width, int height, int frame, int seed = 1) {
    var chromaWidth = (width + 1) / 2;
    var chromaHeight = (height + 1) / 2;
    var pixels = new byte[width * height + 2 * chromaWidth * chromaHeight];
    var random = new Random(seed * 1000 + frame);
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var region = (x / 16 + y / 16) % 4;
        var sx = x - frame * 2;
        pixels[y * width + x] = region switch {
          0 => 40,
          1 => (byte)(((sx >> 2) + (y >> 2) & 1) != 0 ? 200 : 30),
          2 => (byte)(16 + ((sx * 3 + y * 2) & 0xFF) * 219 / 255),
          _ => (byte)random.Next(16, 236),
        };
      }
    for (var i = 0; i < chromaWidth * chromaHeight; ++i) {
      pixels[width * height + i] = (byte)(128 + ((i + frame) % 40) - 20);
      pixels[width * height + chromaWidth * chromaHeight + i] = (byte)(100 + (i % 17));
    }
    return new() { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels };
  }

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(IVideoPacketEncoder encoder, IEnumerable<RawImage> pictures) {
    var packets = new List<CodedPacket>();
    var timestamp = 0L;
    foreach (var picture in pictures)
      packets.AddRange(encoder.EncodePackets(picture, timestamp++));
    packets.AddRange(encoder.Flush());
    return (encoder.DescribeStream(), packets);
  }

  private static List<byte[]> _DecodeHere(MediaStreamInfo stream, IEnumerable<CodedPacket> packets) {
    var decoder = BinkVideoDecoder.Create(stream);
    var frames = new List<byte[]>();
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      frames.Add(frame.PixelData);
    }
    return frames;
  }

  [TestCase(64, 48)]
  [TestCase(70, 38)]
  [TestCase(8, 8)]
  [TestCase(1, 1)]
  [Category("Unit")]
  public void LosslessFilmsDecodeToTheirInput(int width, int height) {
    var pictures = Enumerable.Range(0, 4).Select(f => _Picture(width, height, f)).ToList();
    var (stream, packets) = _Encode(BinkVideoEncoder.CreateLossless(_Request(width, height)), pictures);

    Assert.That(packets, Has.Count.EqualTo(4));
    Assert.That(packets.Select(static p => p.Data.Length % 4), Is.All.Zero, "planes end on 32-bit boundaries");
    var decoded = _DecodeHere(stream, packets);
    for (var i = 0; i < pictures.Count; ++i)
      Assert.That(decoded[i], Is.EqualTo(pictures[i].PixelData), $"frame {i}");
  }

  [Test]
  [Category("Unit")]
  public void LossyFilmsStayCloseAndAreSmaller() {
    const int width = 96, height = 64;
    var pictures = Enumerable.Range(0, 6).Select(f => _Picture(width, height, f)).ToList();
    var (lossyStream, lossy) = _Encode(BinkVideoEncoder.Create(_Request(width, height)), pictures);
    var (_, lossless) = _Encode(BinkVideoEncoder.CreateLossless(_Request(width, height)), pictures);

    Assert.That(lossy.Sum(static p => p.Data.Length), Is.LessThan(lossless.Sum(static p => p.Data.Length)));
    var decoded = _DecodeHere(lossyStream, lossy);
    for (var i = 0; i < pictures.Count; ++i) {
      double error = 0;
      for (var p = 0; p < width * height; ++p)
        error += Math.Abs(decoded[i][p] - pictures[i].PixelData[p]);
      Assert.That(error / (width * height), Is.LessThan(12), $"frame {i} luma error");
    }
  }

  [Test]
  [Category("Unit")]
  public void AStaticFilmCostsAlmostNothingAfterItsFirstFrame() {
    const int width = 64, height = 64;
    var picture = _Picture(width, height, 0);
    var (_, packets) = _Encode(BinkVideoEncoder.Create(_Request(width, height)), Enumerable.Repeat(picture, 5));

    for (var i = 1; i < packets.Count; ++i)
      Assert.That(packets[i].Data.Length, Is.LessThan(packets[0].Data.Length / 10), $"frame {i}");
  }

  [Test]
  [Category("Unit")]
  public void KeyFramesAreMarkedEvery120Pictures() {
    var picture = _Picture(16, 16, 0);
    var (_, packets) = _Encode(BinkVideoEncoder.Create(_Request(16, 16)), Enumerable.Repeat(picture, 122));

    Assert.That(packets.Select((p, i) => (p.IsKeyFrame, i)).Where(static x => x.IsKeyFrame).Select(static x => x.i), Is.EqualTo(new[] { 0, 120 }));
  }

  [Test]
  [Category("Unit")]
  public void RgbPicturesAreConvertedAndCoded() {
    const int width = 32, height = 16;
    var rgb = new byte[width * height * 3];
    for (var i = 0; i < rgb.Length; ++i)
      rgb[i] = (byte)(i * 5);
    var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
    var (stream, packets) = _Encode(BinkVideoEncoder.CreateLossless(_Request(width, height)), [picture]);

    Assert.That(_DecodeHere(stream, packets).Single(), Has.Length.EqualTo(width * height * 3 / 2));
  }

  [TestCase(0, 16)]
  [TestCase(7681, 16)]
  [TestCase(16, 4801)]
  [Category("Unit")]
  public void SizesBinkCannotHoldAreRefused(int width, int height)
    => Assert.That(() => BinkVideoEncoder.Create(_Request(width, height)), Throws.TypeOf<NotSupportedException>());

  [Test]
  [Category("Unit")]
  public void OnlyRevisionIIsAccepted() {
    Assert.That(BinkVideoEncoder.Accepts(_Request(16, 16)), Is.True);
    Assert.That(BinkVideoEncoder.Accepts(new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("BIKf"), Width = 16, Height = 16 }), Is.False);
    Assert.That(VideoFormatRegistry.AllEncoders.Any(static e => e.Codec == CodecTag.FromCharacters("BIKi")), Is.True);
  }

  /// <summary>Both coding modes, written into a Bink file and decoded by FFmpeg as YUV 4:2:0: every sample
  /// equals what this package's decoder produces, and in lossless mode the input.</summary>
  [TestCase(false, 96, 64)]
  [TestCase(true, 96, 64)]
  [TestCase(false, 70, 38)]
  [TestCase(true, 70, 38)]
  [Category("ExternalTool")]
  public void FFmpegDecodesTheEncodedFilmSampleForSample(bool lossless, int width, int height) {
    FFmpegOracle.RequireAvailable();
    var pictures = Enumerable.Range(0, 8).Select(f => _Picture(width, height, f)).ToList();
    var request = _Request(width, height);
    var (stream, packets) = _Encode(lossless ? BinkVideoEncoder.CreateLossless(request) : BinkVideoEncoder.Create(request), pictures);
    var ours = _DecodeHere(stream, packets);
    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".bik");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<BinkWriter>([stream], packets));
      var frameBytes = ours[0].Length;
      var (decoded, detail, samples) = FFmpegOracle.TryDecodePicturesAs(path, width, height, pictures.Count, "yuv420p", frameBytes);
      Assert.That(decoded, Is.True, detail);
      for (var i = 0; i < pictures.Count; ++i) {
        Assert.That(samples.AsSpan(i * frameBytes, frameBytes).ToArray(), Is.EqualTo(ours[i]), $"frame {i}");
        if (lossless)
          Assert.That(ours[i], Is.EqualTo(pictures[i].PixelData), $"frame {i} input");
      }
    } finally {
      File.Delete(path);
    }
  }
}
