using System;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Avi.Tests;

[TestFixture]
public sealed class GlccContainerTests {

  [Test]
  [Category("Unit")]
  public void GlccTaggedAvi_PreservesOpaqueFormatAndPacketsAcrossRemux() {
    // These are arbitrary container-test bytes, not a valid GLCC bitstream.
    byte[] extra = [0xA1, 0xB2, 0xC3, 0xD4];
    byte[][] payloads = [[0x10, 0x20, 0x30], [0x40, 0x50, 0x60, 0x70]];
    var file = AviTestContainer.Build("GLCC", 8, 4, 24, payloads, extra);
    var tag = CodecTag.FromCharacters("GLCC");

    var streams = VideoFormatRegistry.ReadStreams(file);
    Assert.That(streams, Has.Count.EqualTo(1));
    var stream = streams[0];
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();

    Assert.Multiple(() => {
      Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(stream.Codec, Is.EqualTo(tag));
      Assert.That(stream.Handler, Is.EqualTo(tag));
      Assert.That(stream.Width, Is.EqualTo(8));
      Assert.That(stream.Height, Is.EqualTo(4));
      Assert.That(stream.CodecPrivateData.Length, Is.EqualTo(44));
      Assert.That(stream.CodecPrivateData.Span[40..].ToArray(), Is.EqualTo(extra));
      Assert.That(packets.Select(static packet => packet.Data.ToArray()), Is.EqualTo(payloads));
    });

    var remuxed = VideoFormatRegistry.Mux(VideoFormat.Avi, streams, packets);
    var result = VideoFormatRegistry.ReadStreams(remuxed).Single();

    Assert.Multiple(() => {
      Assert.That(result.Codec, Is.EqualTo(tag));
      Assert.That(result.Handler, Is.EqualTo(tag));
      Assert.That(result.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
      Assert.That(VideoFormatRegistry.ReadPackets(remuxed).Select(static packet => packet.Data.ToArray()),
        Is.EqualTo(payloads));
    });
  }
  // GLCC packets are references into external media files; see Codecs/Glcc/SPEC.md. A stream format
  // without the referenced media type is refused by name, and nothing encodes pictures to GLCC.
  [Test]
  [Category("Unit")]
  public void GlccTaggedAvi_WithoutAReferencedMediaTypeIsRefusedByName() {
    var file = AviTestContainer.Build("GLCC", 8, 4, 24, [new byte[96]]);
    var stream = VideoFormatRegistry.ReadStreams(file).Single();

    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
      Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);
      Assert.That(Assert.Throws<System.IO.InvalidDataException>(() => VideoFormatRegistry.CreateDecoder(stream))!.Message,
        Does.Contain("GLCC"));
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream))!.Message,
        Does.Contain("GLCC"));
    });
  }
}
