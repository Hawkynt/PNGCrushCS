using System;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Avi.Tests;

/// <summary>
/// ViVD transport and the current named codec refusal, as specified in codec-investigations.md.
/// The packet bytes are synthetic opaque data, not valid ViVD bitstreams or oracle vectors.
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
  [TestCase("GXVE")]
  [TestCase("gxve")]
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
}
