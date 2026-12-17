using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Avi.Tests;

/// <summary>
/// ViVD transport, the WMV2 mapping of its <c>GXVE</c> tag and the named refusals that remain, as
/// specified in codec-investigations.md. The transport packets are synthetic opaque data; the mapping
/// test uses this package's WMV2 encoder, and the real film is compared by the opt-in test in
/// <c>Wmv2VideoCodecTests</c>.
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
  public void GivenGxveAvi_WhenDecoded_ThenItIsReadAsWmv2AndNotWritten(string fourCC) {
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
      Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False, "no ViVD2.dll check of a written file exists");
    });
    foreach (var packet in AviContainer.ReadPackets(container)) {
      Assert.That(gxve.TryDecode(packet, out var ours), Is.True);
      Assert.That(reference.TryDecode(packet, out var expected), Is.True);
      Assert.That(ours.PixelData, Is.EqualTo(expected.PixelData));
    }
  }
}
