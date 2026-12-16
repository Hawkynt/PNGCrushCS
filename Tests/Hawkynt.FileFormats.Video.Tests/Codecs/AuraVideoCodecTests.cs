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
    var cyuv = (byte[])data.Clone();
    data.AsSpan(16, 16).CopyTo(cyuv.AsSpan(0, 16));
    data.AsSpan(32, 16).CopyTo(cyuv.AsSpan(16, 16));
    Assert.That(CreativeYuvVideoDecoder.Create(Stream(8, 2)).DecodeCodedPlanes(cyuv), Is.EqualTo(planes));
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
  public void CaseInsensitiveRegistryAndModuloWrap() {
    var stream = Stream(4, 1);
    var lower = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("aura"),
      Width = 4, Height = 1,
    };
    Assert.That(VideoFormatRegistry.CreateDecoder(lower), Is.TypeOf<AuraVideoDecoder>());
    Assert.That(VideoFormatRegistry.CreateEncoder(stream), Is.TypeOf<AuraVideoEncoder>());
    var data = new byte[51];
    data[17] = 240;
    data[49] = 1;
    Assert.That(AuraVideoDecoder.Create(stream).DecodeCodedPlanes(data)[0], Is.EqualTo(new byte[] { 0, 240, 240, 240 }));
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

  [TestCase(VideoFormat.Avi, ".avi")]
  [TestCase(VideoFormat.Matroska, ".mkv")]
  [Category("Conformance")]
  public void ContainerWriterOutputMatchesFFmpegPlanarSamples(VideoFormat format, string extension) {
    FFmpegOracle.RequireAvailable();
    const int width = 12, height = 7, n = width * height, frames = 3;
    var stream = AuraVideoDecoderTests.Stream(width, height);
    var encoder = AuraVideoEncoder.Create(stream);
    var packets = new CodedPacket[frames];
    var expected = new byte[frames * n * 3 / 2];
    var decoder = AuraVideoDecoder.Create(stream);

    for (var frame = 0; frame < frames; ++frame) {
      var source = new byte[n * 3];
      var expectedAt = frame * n * 3 / 2;
      for (var i = 0; i < n; ++i) {
        source[i] = (byte)((i * 3 + frame * 109) & 255);
        source[n + i] = (byte)(((i / 4) * 31 + frame * 47) & 255);
        source[2 * n + i] = (byte)(((i / 4) * 67 + frame * 83) & 255);
        expected[expectedAt + i] = _Quantised(source[i]);
        if (i % 4 == 0) {
          expected[expectedAt + n + i / 4] = _Quantised(source[n + i]);
          expected[expectedAt + n + n / 4 + i / 4] = _Quantised(source[2 * n + i]);
        }
      }

      var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv444P8, PixelData = source };
      Assert.That(encoder.TryEncode(image, frame, out packets[frame]), Is.True);
      Assert.That(packets[frame].IsKeyFrame, Is.True);
      var planes = decoder.DecodeCodedPlanes(packets[frame].Data.Span);
      Assert.That(planes.SelectMany(static p => p).ToArray(), Is.EqualTo(expected.AsSpan(expectedAt, n * 3 / 2).ToArray()));
    }

    var path = Path.Combine(Path.GetTempPath(), $"aura-{Guid.NewGuid():N}{extension}");
    try {
      var container = VideoFormatRegistry.Mux(format, [encoder.DescribeStream()], packets);
      var demuxedStream = VideoFormatRegistry.ReadStreams(container).Single();
      Assert.That(AuraVideoDecoder.Accepts(demuxedStream), Is.True);
      var demuxed = VideoFormatRegistry.ReadPackets(container, demuxedStream.Index).ToArray();
      Assert.That(demuxed.Length, Is.EqualTo(frames));
      for (var i = 0; i < frames; ++i)
        Assert.That(demuxed[i].Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()));

      File.WriteAllBytes(path, container);
      var (decoded, output, raw) = FFmpegOracle.TryDecodePicturesAs(path, width, height, frames, "yuv411p", n * 3 / 2);
      Assert.That(decoded, Is.True, output);
      Assert.That(raw, Is.EqualTo(expected));
    } finally {
      File.Delete(path);
    }
  }

  private static byte _Quantised(byte value) => (byte)Math.Min(240, ((value + 8) / 16) * 16);
}


/// <summary>Compares the published AURA recordings at their native sample layout.</summary>
[TestFixture]
public sealed class AuraRealSampleOracleTests {

  [TestCase("SOUVIDEO.AVI")]
  [TestCase("fc3drift.avi")]
  [TestCase("mg02.avi")]
  [TestCase("rx7.avi")]
  [Category("Conformance")]
  public void PublishedSampleMatchesFFmpeg(string name) {
    var directory = Environment.GetEnvironmentVariable("AURA_SAMPLE_DIR");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive("Set AURA_SAMPLE_DIR to the files at https://samples.ffmpeg.org/V-codecs/AURA/.");
    var path = Path.Combine(directory!, name);
    if (!File.Exists(path))
      Assert.Inconclusive($"Missing AURA sample: {path}");
    FFmpegOracle.RequireAvailable();

    var bytes = File.ReadAllBytes(path);
    var stream = VideoFormatRegistry.ReadStreams(bytes).First(s => AuraVideoDecoder.Accepts(s));
    var decoder = AuraVideoDecoder.Create(stream);
    var packets = VideoFormatRegistry.ReadPackets(bytes, stream.Index).Where(static p => !p.Data.IsEmpty).ToArray();
    Assert.That(packets, Is.Not.Empty);
    var n = checked(stream.Width * stream.Height);
    var codedBytes = 48 + n * 3 / 4;
    var isCoded = packets.All(p => p.Data.Length == codedBytes);
    var isRaw = packets.All(p => p.Data.Length == n * 2);
    Assert.That(isCoded || isRaw, Is.True, "Mixed packet layouts need a per-packet native oracle comparison.");
    using var expected = new MemoryStream();
    foreach (var packet in packets) {
      if (isCoded) {
        foreach (var plane in decoder.DecodeCodedPlanes(packet.Data.Span))
          expected.Write(plane);
      } else {
        expected.Write(CreativeYuvVideoDecoder.Create(stream).DecodePackedSamples(packet.Data.Span));
      }
    }
    var (decoded, output, raw) = FFmpegOracle.TryDecodePicturesAs(path, stream.Width, stream.Height,
      packets.Length, isCoded ? "yuv411p" : "uyvy422", isCoded ? n * 3 / 2 : n * 2);
    Assert.That(decoded, Is.True, output);
    Assert.That(raw, Is.EqualTo(expected.ToArray()));
  }
}
