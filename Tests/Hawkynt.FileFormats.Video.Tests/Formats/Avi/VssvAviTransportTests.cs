using System;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Avi.Tests;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats;

[TestFixture]
public sealed class VssvAviTransportTests {

  [Test]
  [Category("Unit")]
  public void VssvFourCcAndOpaqueStreamFormatSurviveRemux() {
    // These are transport probes, not purported VSSV pictures or codec configuration.
    byte[] privateBytes = [0x00, 0xFE, 0x13, 0x80];
    byte[][] payloads = [[0x10, 0xFF, 0x00], [0x81, 0x00, 0x33, 0x09], [0x42]];
    var source = AviReader.FromBytes(AviTestContainer.Build("VSSV", 17, 9, 24, payloads, privateBytes));
    var stream = AviContainer.Streams(source).Single();
    var packets = AviContainer.ReadPackets(source).ToArray();

    Assert.Multiple(() => {
      Assert.That(stream.Codec.ToString(), Is.EqualTo("VSSV"));
      Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(stream.Width, Is.EqualTo(17));
      Assert.That(stream.Height, Is.EqualTo(9));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(24));
      Assert.That(stream.CodecPrivateData.Length, Is.EqualTo(44));
      Assert.That(stream.CodecPrivateData.Span[40..].ToArray(), Is.EqualTo(privateBytes));
      Assert.That(packets.Select(packet => packet.Data.ToArray()), Is.EqualTo(payloads));
    });

    // AVI indexes, not the opaque payload, specify the transport keyframe flags.
    bool[] flags = [true, false, true];
    var indexed = packets.Select((packet, index) => packet with { IsKeyFrame = flags[index] }).ToArray();
    var remuxed = AviReader.FromBytes(VideoIO.Mux<AviWriter>([stream], indexed, new VideoMetadata()));
    var result = AviContainer.Streams(remuxed).Single();
    var outputPackets = AviContainer.ReadPackets(remuxed).ToArray();

    Assert.Multiple(() => {
      Assert.That(result.Codec, Is.EqualTo(stream.Codec));
      Assert.That(result.Handler, Is.EqualTo(stream.Handler));
      Assert.That(result.Width, Is.EqualTo(stream.Width));
      Assert.That(result.Height, Is.EqualTo(stream.Height));
      Assert.That(result.BitsPerPixel, Is.EqualTo(stream.BitsPerPixel));
      Assert.That(result.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
      Assert.That(outputPackets.Select(packet => packet.Data.ToArray()), Is.EqualTo(payloads));
      Assert.That(outputPackets.Select(packet => packet.IsKeyFrame), Is.EqualTo(flags));
    });
  }

  [Test]
  [Category("Unit")]
  public void VssvTransportDoesNotClaimPixelCodecSupport() {
    var source = AviReader.FromBytes(AviTestContainer.Build("VSSV", 17, 9, 24, [new byte[] { 0xFF }]));
    var stream = AviContainer.Streams(source).Single();

    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
      Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream))!.Message,
        Does.Contain("VSSV"));
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream))!.Message,
        Does.Contain("VSSV"));
    });
  }
}
