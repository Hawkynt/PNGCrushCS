using System;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Fst;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class FstVideoEncoderTests {

  internal static MediaStreamInfo Requested(int width, int height, int fps = 15) => Requested(width, height, new(1, fps), new(fps, 1));

  internal static MediaStreamInfo Requested(int width, int height, Rational timeBase, Rational frameRate) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FSTV"), Width = width, Height = height,
    TimeBase = timeBase, FrameRate = frameRate,
  };

  private static byte[] _Mux(MediaStreamInfo stream, CodedPacket[] packets)
    => VideoFormatRegistry.Mux(VideoFormat.Fst, [stream], packets);

  internal static (byte[] File, RawImage[] Frames) EncodeClip(int width, int height, int count) {
    var frames = Enumerable.Range(0, count).Select(i => {
      var picture = Defcon5VideoEncoderTests.Picture(width, height, i < 2 ? 1 : i);
      // A moving patch over a static background exercises unchanged, two-colour and literal blocks.
      for (var y = 0; y < Math.Min(16, height); ++y)
        for (var x = 4 * i; x < 4 * i + 12 && x < width; ++x)
          picture.PixelData[y * width + x] = (byte)(x * y % 3 == 0 ? 7 : 9);
      return picture;
    }).ToArray();
    var encoder = VideoFormatRegistry.CreateEncoder(Requested(width, height));
    Assert.That(encoder, Is.InstanceOf<FstVideoEncoder>());
    var packets = frames.Select((frame, i) => {
      Assert.That(encoder.TryEncode(frame, i, out var packet), Is.True);
      return packet;
    }).ToArray();
    return (_Mux(encoder.DescribeStream(), packets), frames);
  }

  private static void _AssertAboveBottomRow(RawImage decoded, RawImage source, string message) {
    var visible = source.Width * (source.Height - 4);
    Assert.That(decoded.PixelData.AsSpan(0, visible).ToArray(), Is.EqualTo(source.PixelData.AsSpan(0, visible).ToArray()), message);
    Assert.That(decoded.ToRgb24().AsSpan(0, visible * 3).ToArray(), Is.EqualTo(source.ToRgb24().AsSpan(0, visible * 3).ToArray()), message);
  }

  [TestCase(16, 8, 3)]
  [TestCase(320, 200, 4)]
  [Category("Unit")]
  public void PicturesRoundTripExactlyAboveTheUndrawnBottomRow(int width, int height, int count) {
    var (file, frames) = EncodeClip(width, height, count);
    var container = FstContainer.FromBytes(file);
    var stream = FstContainer.Streams(container)[0];
    Assert.That(stream.FrameRate, Is.EqualTo(new Rational(15, 1)));
    var decoder = FstVideoDecoder.Create(stream);
    var packets = FstContainer.ReadPackets(container).Where(static p => p.StreamIndex == 0).ToArray();
    Assert.That(packets, Has.Length.EqualTo(count));
    for (var i = 0; i < count; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var decoded), Is.True);
      _AssertAboveBottomRow(decoded, frames[i], $"frame {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void FirstPictureCodesEveryBlockWithPaletteAndRepeatsCostOnlyControlBits() {
    var encoder = FstVideoEncoder.Create(Requested(320, 200));
    var picture = Defcon5VideoEncoderTests.Picture(320, 200, 3);
    Assert.That(encoder.TryEncode(picture, 0, out var first), Is.True);
    Assert.That(encoder.TryEncode(picture, 1, out var repeat), Is.True);
    var blocks = 80 * 50;
    var bits = BitConverter.ToUInt16(first.Data.Span);
    Assert.That(bits, Is.EqualTo(1 + 2 * blocks));
    Assert.That(first.Data.Span[2] & 0x80, Is.Not.Zero, "palette bit");
    Assert.That(BitConverter.ToUInt16(repeat.Data.Span), Is.EqualTo(1 + blocks));
    Assert.That(repeat.Data.Length, Is.EqualTo(2 + (1 + blocks) / 8 + 1));
    Assert.That(repeat.Data.ToArray().Skip(2).All(static b => b == 0), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void FreshHeaderFollowsHarvesterFiles() {
    var (file, _) = EncodeClip(320, 200, 2);
    Assert.Multiple(() => {
      Assert.That(file.AsSpan(0, 4).ToArray(), Is.EqualTo("2TSF"u8.ToArray()));
      Assert.That(BitConverter.ToUInt32(file, 12), Is.EqualTo(0x43800u));
      Assert.That(BitConverter.ToUInt32(file, 16), Is.EqualTo(2u));
      Assert.That(BitConverter.ToUInt32(file, 20), Is.EqualTo(15u));
      // A silent soundtrack like Harvester's: 22050 Hz 16-bit, ten frames' worth first, then one each.
      Assert.That(BitConverter.ToUInt32(file, 24), Is.EqualTo(22050u));
      Assert.That(BitConverter.ToUInt16(file, 28), Is.EqualTo(16));
      Assert.That(BitConverter.ToUInt16(file, 32 + 4), Is.EqualTo(29400));
      Assert.That(BitConverter.ToUInt16(file, 32 + 6 + 4), Is.EqualTo(2940));
    });
  }

  [Test]
  [Category("Unit")]
  public void RgbSourceWithAFewColoursIsExact() {
    var rgb = new byte[16 * 8 * 3];
    for (var i = 0; i < 16 * 8; ++i)
      rgb[i * 3 + 1] = (byte)(i % 5 == 0 ? 255 : 0x82);
    var frame = new RawImage { Width = 16, Height = 8, Format = PixelFormat.Rgb24, PixelData = rgb };
    var encoder = FstVideoEncoder.Create(Requested(16, 8));
    Assert.That(encoder.TryEncode(frame, 0, out var packet), Is.True);
    Assert.That(FstVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.ToRgb24().AsSpan(0, 16 * 4 * 3).ToArray(), Is.EqualTo(rgb.AsSpan(0, 16 * 4 * 3).ToArray()));
  }

  [TestCase(18, 8)]
  [TestCase(644, 200)]
  [TestCase(320, 484)]
  [TestCase(320, 4)]
  [Category("Unit")]
  public void UnrepresentableGeometryIsRefused(int width, int height)
    => Assert.Throws<NotSupportedException>(() => FstVideoEncoder.Create(Requested(width, height)));

  [Test]
  [Category("Unit")]
  public void FractionalOrFastFrameRateIsRefusedAndMissingRateDefaultsToFifteen() {
    Assert.Throws<NotSupportedException>(() => FstVideoEncoder.Create(Requested(16, 8, new(1001, 30000), new(30000, 1001))));
    Assert.Throws<NotSupportedException>(() => FstVideoEncoder.Create(Requested(16, 8, 60)));
    var stream = FstVideoEncoder.Create(Requested(16, 8, Rational.Unknown, Rational.Unknown)).DescribeStream();
    Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 15)));
  }

  [Test]
  [Category("ExternalTool")]
  public void NaGameToolDecodesTheEncodedFilePixelExactly() => VerifyWithNaGameTool();

  /// <summary>The check <see cref="NaGameToolOracle.VerifyEncoder"/> holds this encoder to.</summary>
  internal static void VerifyWithNaGameTool() {
    NaGameToolOracle.RequireAvailable();
    var (file, frames) = EncodeClip(320, 200, 5);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".fst");
    try {
      File.WriteAllBytes(path, file);
      var pictures = NaGameToolOracle.DecodeImageSequence(path, "fst");
      Assert.That(pictures, Has.Count.EqualTo(frames.Length));
      var visible = 320 * 196 * 3;
      for (var i = 0; i < frames.Length; ++i)
        Assert.That(pictures[i].Rgb.AsSpan(0, visible).ToArray(), Is.EqualTo(frames[i].ToRgb24().AsSpan(0, visible).ToArray()), $"frame {i}");
    } finally {
      File.Delete(path);
    }
  }

  /// <summary>Decodes Harvester's movies, encodes the pictures again and has NihAV decode both files.</summary>
  [Test]
  [Category("ExternalTool")]
  public void ReencodedHarvesterMoviesDecodeIdenticallyInNaGameTool() {
    NaGameToolOracle.RequireAvailable();
    var corpus = Environment.GetEnvironmentVariable("FST_SAMPLE_DIR");
    if (string.IsNullOrWhiteSpace(corpus) || !Directory.Exists(corpus))
      Assert.Inconclusive("Set FST_SAMPLE_DIR to a directory of Harvester FST movies.");
    foreach (var sample in Directory.EnumerateFiles(corpus!, "*.fst", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).Order()) {
      var source = FstContainer.FromBytes(File.ReadAllBytes(sample));
      var stream = FstContainer.Streams(source)[0];
      var decoder = FstVideoDecoder.Create(stream);
      var encoder = FstVideoEncoder.Create(stream);
      var packets = FstContainer.ReadPackets(source).Where(static p => p.StreamIndex == 0).Select((p, i) => {
        Assert.That(decoder.TryDecode(p, out var picture), Is.True);
        Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
        return packet;
      }).ToArray();
      var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".fst");
      try {
        File.WriteAllBytes(path, _Mux(encoder.DescribeStream(), packets));
        var original = NaGameToolOracle.DecodeImageSequence(sample, "fst");
        var copy = NaGameToolOracle.DecodeImageSequence(path, "fst");
        Assert.That(copy.Count, Is.EqualTo(original.Count), sample);
        for (var i = 0; i < copy.Count; ++i)
          Assert.That(copy[i].Rgb, Is.EqualTo(original[i].Rgb), $"{sample}: frame {i}");
      } finally {
        File.Delete(path);
      }
    }
  }
}
