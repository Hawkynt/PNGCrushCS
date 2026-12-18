using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// The Mirillis FIC writer: its header, its skip blocks and skip frames, its key frames, its loss
/// against the source, and FFmpeg's decode of what it writes against this package's decoder.
/// </summary>
/// <remarks>
/// The codec is lossy, so the round trip is held to a stated bound rather than to the source bytes;
/// conformance is FFmpeg and <see cref="FicVideoDecoder"/> agreeing byte for byte on every picture the
/// writer produces, wrapped in AVI.
/// </remarks>
[TestFixture]
public sealed class FicVideoEncoderTests {

  [Test]
  [Category("Unit")]
  public void FicEncoderIsRegisteredUnderItsTag() {
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CreateEncoder(_Stream(32, 32)), Is.InstanceOf<FicVideoEncoder>());
      Assert.That(FicVideoEncoder.CodecName, Is.EqualTo(FicVideoDecoder.CodecName));
      Assert.That(FicVideoEncoder.Codec, Is.EqualTo(CodecTag.FromCharacters("FICV")));
    });
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedKindsAndSizesAreRefused() {
    Assert.Throws<NotSupportedException>(() => FicVideoEncoder.Create(_Stream(32, 32, MediaStreamKind.Audio)));
    Assert.Throws<InvalidDataException>(() => FicVideoEncoder.Create(_Stream(0, 32)));
    Assert.Throws<InvalidDataException>(() => FicVideoEncoder.Create(_Stream(32, -1)));
    Assert.Throws<NotSupportedException>(() => FicVideoEncoder.Create(_Stream(65536, 16)));
    Assert.Throws<NotSupportedException>(() => FicVideoEncoder.Create(_Stream(65535, 65535)));

    var encoder = FicVideoEncoder.Create(_Stream(32, 32));
    Assert.Throws<InvalidDataException>(() => encoder.TryEncode(_Picture(16, 32, 0), 0, out _));
    Assert.Throws<InvalidDataException>(() => encoder.TryEncode(new RawImage {
      Width = 32, Height = 32, Format = PixelFormat.Yuv420P8, PixelData = new byte[100],
    }, 0, out _));
  }

  /// <summary>The header fields the decoder reads and the ones both public films fill the same way.</summary>
  [Test]
  [Category("Unit")]
  public void TheHeaderCarriesWhatTheFilmsCarry() {
    var encoder = FicVideoEncoder.Create(_Stream(640, 511, rate: new Rational(60, 1)));
    Assert.That(encoder.TryEncode(_Picture(640, 511, 0), 0, out var packet), Is.True);
    var data = packet.Data.ToArray();

    Assert.Multiple(() => {
      Assert.That(data[..7], Is.EqualTo(new byte[] { 0, 0, 1, (byte)'F', (byte)'I', (byte)'C', (byte)'V' }));
      Assert.That(BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(7)), Is.EqualTo((uint)data.Length), "the packet's length");
      Assert.That(data[13], Is.EqualTo(2), "one slice per 256 aligned rows");
      Assert.That((data[14] << 16) | (data[15] << 8) | data[16], Is.EqualTo(5120), "the luma block count, as ficv.avi states it");
      Assert.That(data[17], Is.Zero, "not a skip frame");
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(18)), Is.EqualTo(640));
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(20)), Is.EqualTo(511));
      Assert.That(data[22], Is.EqualTo(60), "the frame rate");
      Assert.That(data[23], Is.EqualTo(1), "the high-quality matrix");
      Assert.That(data[24..27], Is.EqualTo(new byte[3]), "no cursor region");
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(encoder.DescribeStream().Codec, Is.EqualTo(CodecTag.FromCharacters("FICV")));
      Assert.That(encoder.DescribeStream().BitsPerPixel, Is.EqualTo(32));
    });
  }

  /// <summary>Lossy, within a stated bound: smooth content keeps at least 40 dB, a hard-edged one at least 30.</summary>
  [TestCase(64, 48, false, 40.0)]
  [TestCase(33, 17, false, 40.0)]
  [TestCase(64, 48, true, 30.0)]
  [Category("Unit")]
  public void RoundTripStaysWithinTheStatedBound(int width, int height, bool edges, double minimumPsnr) {
    var encoder = FicVideoEncoder.Create(_Stream(width, height));
    var decoder = FicVideoDecoder.Create(encoder.DescribeStream());
    var source = edges ? _EdgePicture(width, height) : _Picture(width, height, 0);

    Assert.That(encoder.TryEncode(source, 0, out var packet), Is.True);
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);

    Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    Assert.That(_Psnr(source.PixelData, decoded.PixelData), Is.GreaterThanOrEqualTo(minimumPsnr));
  }

  /// <summary>An RGB picture goes in through BT.601 studio-range YUV and comes back close to its colours.</summary>
  [Test]
  [Category("Unit")]
  public void AnRgbPictureIsConvertedAndComesBackCloseToItsColours() {
    const int width = 32, height = 32;
    var rgb = new byte[width * height * 3];
    for (var i = 0; i < width * height; ++i) {
      rgb[3 * i] = 200;
      rgb[3 * i + 1] = 60;
      rgb[3 * i + 2] = 30;
    }

    var encoder = FicVideoEncoder.Create(_Stream(width, height));
    var decoder = FicVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(encoder.TryEncode(new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb }, 0, out var packet), Is.True);
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);

    var back = FastRawImageConverter.Convert(decoded, PixelFormat.Rgb24);
    Assert.That(back.PixelData.Select((v, i) => Math.Abs(v - rgb[i])).Max(), Is.LessThanOrEqualTo(4));
  }

  /// <summary>An unchanged picture is a skip frame; a picture changed in one corner codes that corner and skips the rest.</summary>
  [Test]
  [Category("Unit")]
  public void UnchangedBlocksAreSkippedAndAnUnchangedPictureIsASkipFrame() {
    const int width = 64, height = 48;
    var encoder = FicVideoEncoder.Create(_Stream(width, height));
    var decoder = FicVideoDecoder.Create(encoder.DescribeStream());

    var first = _Picture(width, height, 0);
    Assert.That(encoder.TryEncode(first, 0, out var key), Is.True);
    Assert.That(encoder.TryEncode(first, 1, out var repeat), Is.True);

    var changed = (byte[])first.PixelData.Clone();
    for (var y = 0; y < 8; ++y)
    for (var x = 0; x < 8; ++x)
      changed[y * width + x] = 250;
    Assert.That(encoder.TryEncode(_Yuv(width, height, changed), 2, out var delta), Is.True);

    Assert.Multiple(() => {
      Assert.That(key.IsKeyFrame, Is.True);
      Assert.That(repeat.IsKeyFrame, Is.False);
      Assert.That(repeat.Data.Length, Is.EqualTo(27 + 4), "a skip frame is the header and the slice table");
      Assert.That(repeat.Data.Span[17], Is.Not.Zero, "the skip-frame flag");
      Assert.That(delta.IsKeyFrame, Is.False);
      Assert.That(delta.Data.Length, Is.LessThan(key.Data.Length / 4), "the delta codes one corner block");
    });

    Assert.That(decoder.TryDecode(key, out var a), Is.True);
    Assert.That(decoder.TryDecode(repeat, out var b), Is.True);
    Assert.That(decoder.TryDecode(delta, out var c), Is.True);

    Assert.Multiple(() => {
      Assert.That(b.PixelData, Is.EqualTo(a.PixelData), "the skip frame hands the picture back");
      Assert.That(c.PixelData[3 * width + 3], Is.InRange(240, 255), "the changed block is coded");
      Assert.That(c.PixelData.AsSpan(20 * width, width).ToArray(), Is.EqualTo(a.PixelData.AsSpan(20 * width, width).ToArray()), "the untouched rows stand");
    });
  }

  /// <summary>Every sixtieth picture codes every block, and a fresh decoder started there rebuilds what the whole run does.</summary>
  [Test]
  [Category("Unit")]
  public void KeyFramesRecurAndADecodeStartedAtOneMatchesTheWholeRun() {
    const int width = 48, height = 32;
    var encoder = FicVideoEncoder.Create(_Stream(width, height));
    var packets = new List<CodedPacket>();
    for (var n = 0; n < 65; ++n) {
      Assert.That(encoder.TryEncode(_Picture(width, height, n / 3), n, out var packet), Is.True);
      packets.Add(packet);
    }

    var keys = packets.Select((p, i) => (p, i)).Where(static t => t.p.IsKeyFrame).Select(static t => t.i).ToArray();
    Assert.That(keys, Does.Contain(0).And.Contain(60));
    Assert.That(packets[61].IsKeyFrame, Is.False);

    var whole = FicVideoDecoder.Create(encoder.DescribeStream());
    var pictures = packets.Select(p => { whole.TryDecode(p, out var f); return f.PixelData; }).ToArray();

    var seek = FicVideoDecoder.Create(encoder.DescribeStream());
    for (var n = 60; n < packets.Count; ++n) {
      Assert.That(seek.TryDecode(packets[n], out var f), Is.True);
      Assert.That(f.PixelData, Is.EqualTo(pictures[n]), $"picture {n}");
    }
  }

  /// <summary>
  /// FFmpeg decodes the writer's output to the same bytes this package's decoder does, over every
  /// geometry the block grid rounds oddly, several slices, skip blocks and a skip frame.
  /// </summary>
  [TestCase(1, 1)]
  [TestCase(33, 17)]
  [TestCase(64, 48)]
  [TestCase(320, 600)]
  [TestCase(1920, 1080)]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void FFmpegDecodesTheWritersPacketsToOurDecodersPictures(int width, int height) {
    FFmpegOracle.RequireAvailable();
    var encoder = FicVideoEncoder.Create(_Stream(width, height));
    var decoder = FicVideoDecoder.Create(encoder.DescribeStream());

    var packets = new List<CodedPacket>();
    var ours = new List<byte[]>();
    var pictures = new[] { _Picture(width, height, 0), _Picture(width, height, 0), _EdgePicture(width, height), _Picture(width, height, 5) };
    for (var n = 0; n < pictures.Length; ++n) {
      Assert.That(encoder.TryEncode(pictures[n], n, out var packet), Is.True);
      packets.Add(packet);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      ours.Add(decoded.PixelData);
    }

    Assert.That(packets[1].Data.Span[17], Is.Not.Zero, "the repeated picture is a skip frame");

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".avi");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (accepted, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "yuv420p");
      Assert.That(accepted, Is.True, detail);
      Assert.That(samples, Is.EqualTo(ours.SelectMany(static b => b).ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  // ==========================================================================================

  private static MediaStreamInfo _Stream(int width, int height, MediaStreamKind kind = MediaStreamKind.Video, Rational? rate = null) => new() {
    Index = 0,
    Kind = kind,
    Codec = CodecTag.FromCharacters("FICV"),
    Handler = CodecTag.FromCharacters("FICV"),
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = rate ?? new Rational(25, 1),
  };

  private static RawImage _Yuv(int width, int height, byte[] pixels) => new() {
    Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels,
  };

  /// <summary>A smooth moving gradient with flat chroma ramps.</summary>
  private static RawImage _Picture(int width, int height, int phase) {
    var chromaWidth = (width + 1) / 2;
    var chromaHeight = (height + 1) / 2;
    var pixels = new byte[width * height + 2 * chromaWidth * chromaHeight];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      pixels[y * width + x] = (byte)(40 + (x * 3 + y * 2 + phase * 4) % 170);
    var u = width * height;
    var v = u + chromaWidth * chromaHeight;
    for (var y = 0; y < chromaHeight; ++y)
    for (var x = 0; x < chromaWidth; ++x) {
      pixels[u + y * chromaWidth + x] = (byte)(100 + (x + phase) % 40);
      pixels[v + y * chromaWidth + x] = (byte)(140 - (y % 30));
    }

    return _Yuv(width, height, pixels);
  }

  /// <summary>Screen-like content: black text-sized bars on white, hard edges everywhere.</summary>
  private static RawImage _EdgePicture(int width, int height) {
    var chromaWidth = (width + 1) / 2;
    var chromaHeight = (height + 1) / 2;
    var pixels = new byte[width * height + 2 * chromaWidth * chromaHeight];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      pixels[y * width + x] = (byte)((x / 3 + y / 5) % 3 == 0 ? 16 : 235);
    Array.Fill(pixels, (byte)128, width * height, 2 * chromaWidth * chromaHeight);
    return _Yuv(width, height, pixels);
  }

  private static double _Psnr(byte[] a, byte[] b) {
    Assert.That(b, Has.Length.EqualTo(a.Length));
    var sum = 0.0;
    for (var i = 0; i < a.Length; ++i) {
      var d = a[i] - b[i];
      sum += d * d;
    }

    return sum == 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 * a.Length / sum);
  }
}
