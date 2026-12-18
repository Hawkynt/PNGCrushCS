using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Avi.Tests;

/// <summary>
/// ViVD transport, the WMV2 mapping of its <c>GXVE</c> tag and the named refusals that remain, as
/// specified in codec-investigations.md. The transport packets are synthetic opaque data; the mapping
/// test uses this package's WMV2 encoder, and the real film is compared by the opt-in test in
/// <c>Wmv2VideoCodecTests</c>. The writer's <c>GXVE</c> streams are checked against FFmpeg here and
/// against the vendor's <c>ViVD2.dll</c> through a hash captured from it.
/// </summary>
[TestFixture]
public sealed class ViVdAviTransportTests {

  [TestCase("ViVD")]
  [TestCase("GXVE")]
  [TestCase("gxve")]
  [Category("Unit")]
  public void GivenOpaqueAvi_WhenDemuxedAndRemuxed_ThenTagHeaderAndPacketsSurvive(string fourCC) {
    byte[] extension = [0xA9, 0x11, 0x00, 0xFF];
    byte[][] payloads = [[0x83, 0x00, 0xFF], [0x01, 0x02, 0x03, 0x04], [0x55]];
    var file = AviTestContainer.Build(fourCC, 64, 48, 24, payloads, extension);
    var container = AviContainer.FromBytes(file);
    var stream = AviContainer.Streams(container).Single();
    var packets = AviContainer.ReadPackets(container).ToArray();

    Assert.Multiple(() => {
      Assert.That(stream.Codec.ToString(), Is.EqualTo(fourCC));
      Assert.That(stream.Handler.ToString(), Is.EqualTo(fourCC));
      Assert.That(stream.Width, Is.EqualTo(64));
      Assert.That(stream.Height, Is.EqualTo(48));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(24));
      Assert.That(stream.CodecPrivateData.Length, Is.EqualTo(44));
      Assert.That(stream.CodecPrivateData.Span[40..].ToArray(), Is.EqualTo(extension));
      Assert.That(packets.Select(static packet => packet.Data.ToArray()).ToArray(), Is.EqualTo(payloads));
    });

    // The flags come from the container index, not from assumptions about these opaque bytes.
    var indexed = new[] {
      new CodedPacket(0, packets[0].Data, IsKeyFrame: true),
      new CodedPacket(0, packets[1].Data, IsKeyFrame: false),
      new CodedPacket(0, packets[2].Data, IsKeyFrame: true),
    };
    var writer = AviWriter.Create([stream], new VideoMetadata());
    foreach (var packet in indexed)
      writer.WritePacket(packet);

    var remuxed = AviContainer.FromBytes(writer.Finish());
    var remuxedStream = AviContainer.Streams(remuxed).Single();
    var remuxedPackets = AviContainer.ReadPackets(remuxed).ToArray();

    Assert.Multiple(() => {
      Assert.That(remuxedStream.Codec, Is.EqualTo(stream.Codec));
      Assert.That(remuxedStream.Handler, Is.EqualTo(stream.Handler));
      Assert.That(remuxedStream.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
      Assert.That(remuxedPackets.Select(static packet => packet.Data.ToArray()).ToArray(), Is.EqualTo(payloads));
      Assert.That(remuxedPackets.Select(static packet => packet.IsKeyFrame).ToArray(), Is.EqualTo(new[] { true, false, true }));
    });
  }

  [TestCase("ViVD")]
  [TestCase("ViVX")]
  [Category("Unit")]
  public void GivenUnimplementedTag_WhenPixelsAreRequested_ThenRegistryRefusesByName(string fourCC) {
    var file = AviTestContainer.Build(fourCC, 64, 48, 24, [new byte[] { 0x80 }]);
    var stream = AviContainer.Streams(AviContainer.FromBytes(file)).Single();

    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
      Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream))!.Message,
        Does.Contain(fourCC));
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream))!.Message,
        Does.Contain(fourCC));
    });
  }

  [TestCase("GXVE")]
  [TestCase("gxve")]
  [Category("Unit")]
  public void GivenGxveAvi_WhenDecoded_ThenItIsReadAsWmv2(string fourCC) {
    const int width = 64, height = 48;
    var encoder = Wmv2VideoEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = Wmv2VideoEncoder.Codec, Width = width, Height = height,
      Handler = Wmv2VideoEncoder.Codec, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var wmv2 = encoder.DescribeStream();
    var payloads = new List<byte[]>();
    for (var i = 0; i < 4; ++i) {
      var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = new byte[width * height * 3] };
      for (var p = 0; p < picture.PixelData.Length; ++p)
        picture.PixelData[p] = (byte)(p * 7 + i * 13);
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      payloads.Add(packet.Data.ToArray());
    }

    var file = AviTestContainer.Build(fourCC, width, height, 24, payloads.ToArray(), Wmv2VideoDecoder.ExtensionOf(wmv2).ToArray());
    var container = AviContainer.FromBytes(file);
    var stream = AviContainer.Streams(container).Single();
    var gxve = VideoFormatRegistry.CreateDecoder(stream);
    var reference = Wmv2VideoDecoder.Create(wmv2);

    Assert.Multiple(() => {
      Assert.That(gxve, Is.InstanceOf<Wmv2VideoDecoder>());
      Assert.That(VideoFormatRegistry.CanEncode(stream), Is.True);
    });
    foreach (var packet in AviContainer.ReadPackets(container)) {
      Assert.That(gxve.TryDecode(packet, out var ours), Is.True);
      Assert.That(reference.TryDecode(packet, out var expected), Is.True);
      Assert.That(ours.PixelData, Is.EqualTo(expected.PixelData));
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenGxveRequest_WhenEncoded_ThenTheStreamIsTaggedGxveAndDecodesBack() {
    var encoder = VideoFormatRegistry.CreateEncoder(_GxveStream(64, 48));
    var described = encoder.DescribeStream();
    var data = described.CodecPrivateData.ToArray();

    Assert.Multiple(() => {
      Assert.That(encoder, Is.InstanceOf<Wmv2VideoEncoder>());
      Assert.That(described.Codec.ToString(), Is.EqualTo("GXVE"));
      Assert.That(described.Handler.ToString(), Is.EqualTo("GXVE"));
      Assert.That(data, Has.Length.EqualTo(44), "a BITMAPINFOHEADER and WMV2's four-byte extension header, as ViVD2.dll writes it");
      Assert.That(System.Text.Encoding.ASCII.GetString(data, 16, 4), Is.EqualTo("GXVE"));
    });

    var decoder = VideoFormatRegistry.CreateDecoder(described);
    Assert.That(decoder, Is.InstanceOf<Wmv2VideoDecoder>());
    foreach (var (picture, index) in _Pictures(64, 48, 6).Select(static (p, i) => (p, i))) {
      Assert.That(encoder.TryEncode(picture, index, out var packet), Is.True);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenWmv2Request_WhenEncoded_ThenTheTagStaysWmv2() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = Wmv2VideoEncoder.Codec, Width = 64, Height = 48,
      TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    Assert.That(VideoFormatRegistry.CreateEncoder(stream).DescribeStream().Codec.ToString(), Is.EqualTo("WMV2"));
  }

  /// <summary>
  /// The vendor's own decoder, <c>ViVD2.dll</c> (SoftMedia ViVD Video Codec V2, MD5
  /// <c>a7b4bf5cac630bb9262c3f80d8a773a1</c>), was run under Wine through a Video for Windows
  /// <c>ICDecompress</c> host on the AVI this test writes and asked for I420. The SHA-256 of its 26
  /// pictures is the constant below; FFmpeg's <c>wmv2</c> decoder gives the same bytes. A Windows DLL
  /// cannot run in CI, so the captured hash stands in for it, and this decoder must reproduce it.
  /// </summary>
  [Test]
  [Category("Conformance")]
  public void GivenTheWritersGxveStream_WhenDecoded_ThenThePicturesMatchWhatViVd2DllDecoded() {
    const string vendorSha256 = "3c01e59625769e992bafd7b2ddcf22159aa06150a3b13098a91e0a4762320933";
    var (stream, packets) = _EncodeGxve(176, 144);
    var file = VideoIO.Mux<AviWriter>([stream], packets);
    var container = AviContainer.FromBytes(file);
    var read = AviContainer.Streams(container).Single();
    var decoder = VideoFormatRegistry.CreateDecoder(read);
    var all = new List<byte>();
    foreach (var packet in AviContainer.ReadPackets(container)) {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      all.AddRange(picture.PixelData);
    }

    Assert.Multiple(() => {
      Assert.That(read.Codec.ToString(), Is.EqualTo("GXVE"));
      Assert.That(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(all.ToArray())), Is.EqualTo(vendorSha256));
    });
  }

  [TestCase(176, 144)]
  [TestCase(34, 18)]
  [Category("Conformance")]
  public void GivenTheWritersGxveAvi_WhenFFmpegDecodesIt_ThenItsPicturesAreThisDecodersPictures(int width, int height) {
    FFmpegOracle.RequireAvailable();
    var (stream, packets) = _EncodeGxve(width, height);
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    var ours = new List<byte>();
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      ours.AddRange(picture.PixelData);
    }

    var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.IO.Path.GetRandomFileName() + ".avi");
    try {
      System.IO.File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([stream], packets));
      var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "yuv420p");
      Assert.That(decoded, Is.True, detail);
      Assert.That(samples, Is.EqualTo(ours.ToArray()));
    } finally {
      System.IO.File.Delete(path);
    }
  }

  private static MediaStreamInfo _GxveStream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("GXVE"), Handler = CodecTag.FromCharacters("GXVE"),
    Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _EncodeGxve(int width, int height) {
    var encoder = VideoFormatRegistry.CreateEncoder(_GxveStream(width, height));
    var packets = new List<CodedPacket>();
    foreach (var (picture, index) in _Pictures(width, height, 26).Select(static (p, i) => (p, i))) {
      Assert.That(encoder.TryEncode(picture, index, out var packet), Is.True);
      packets.Add(packet);
    }
    return (encoder.DescribeStream(), packets);
  }

  /// <summary>Noise every ninth picture, a moving box over a gradient between them.</summary>
  private static IEnumerable<RawImage> _Pictures(int width, int height, int count) {
    for (var i = 0; i < count; ++i) {
      var pixels = new byte[width * height * 3];
      if (i % 9 == 0)
        new Random(i).NextBytes(pixels);
      else
        for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var at = (y * width + x) * 3;
          var inside = x >= 10 + i * 3 && x < 50 + i * 3 && y >= 12 + i && y < 52 + i;
          pixels[at] = inside ? (byte)220 : (byte)(40 + x / 2);
          pixels[at + 1] = inside ? (byte)200 : (byte)(90 + y / 2);
          pixels[at + 2] = inside ? (byte)30 : (byte)(160 - x / 3);
        }

      yield return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
    }
  }
}
