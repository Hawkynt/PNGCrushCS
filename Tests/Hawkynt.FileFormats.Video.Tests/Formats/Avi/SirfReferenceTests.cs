using System;
using System.Buffers.Binary;
using System.Linq;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Avi.Tests;

[TestFixture]
public sealed class SirfReferenceTests {

  [Test]
  [Category("Unit")]
  public void ReferencePacketsAndStreamFormatSurviveOpaqueAviRemux() {
    // Deliberately opaque test bytes, not a purported SIRF frame or reference record.
    byte[][] payloads = [[0x12, 0x34, 0x56], [0x78, 0x90]];
    byte[] extra = [0xF1, 0xE2, 0xD3, 0xC4];
    var source = AviReader.FromBytes(AviTestContainer.Build("SIRF", 7, 5, 24, payloads, palette: extra));
    var stream = AviContainer.Streams(source).Single();
    var packets = AviContainer.ReadPackets(source).ToArray();

    Assert.Multiple(() => {
      Assert.That(stream.Codec.Value, Is.EqualTo(0x46524953u));
      Assert.That(stream.Handler, Is.EqualTo(stream.Codec));
      Assert.That(stream.Width, Is.EqualTo(7));
      Assert.That(stream.Height, Is.EqualTo(5));
      Assert.That(stream.CodecPrivateData.Length, Is.EqualTo(44));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(stream.CodecPrivateData.Span[16..]), Is.EqualTo(0x46524953u));
      Assert.That(stream.CodecPrivateData.Span[40..].ToArray(), Is.EqualTo(extra));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(payloads));
    });

    var writer = AviWriter.Create(AviContainer.Streams(source), AviContainer.Metadata(source));
    foreach (var packet in packets)
      writer.WritePacket(packet);

    var remuxed = AviReader.FromBytes(writer.Finish());
    var remuxedStream = AviContainer.Streams(remuxed).Single();
    Assert.Multiple(() => {
      Assert.That(remuxedStream.Codec, Is.EqualTo(stream.Codec));
      Assert.That(remuxedStream.Handler, Is.EqualTo(stream.Handler));
      Assert.That(remuxedStream.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
      Assert.That(AviContainer.ReadPackets(remuxed).Select(p => p.Data.ToArray()), Is.EqualTo(payloads));
    });
  }

  [TestCase("SIRF")]
  [TestCase("sirf")]
  [Category("Unit")]
  public void ReferenceMediaIsExplicitlyUnsupportedForBothCodecDirections(string tag) {
    var source = AviReader.FromBytes(AviTestContainer.Build(tag, 7, 5, 24, [[0x12]]));
    var stream = AviContainer.Streams(source).Single();

    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
      Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream))!.Message,
        Does.Contain("SIRF").And.Contain("reference media"));
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream))!.Message,
        Does.Contain("SIRF").And.Contain("reference media"));
    });
  }

  [Test]
  [Category("Unit")]
  public void UnrelatedFourCcDoesNotReceiveTheSirfDiagnostic() {
    var source = AviReader.FromBytes(AviTestContainer.Build("SIRX", 7, 5, 24, [[0x12]]));
    var stream = AviContainer.Streams(source).Single();

    Assert.Multiple(() => {
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream))!.Message,
        Does.Contain("SIRX").And.Not.Contain("reference media"));
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream))!.Message,
        Does.Contain("SIRX").And.Not.Contain("reference media"));
    });
  }
}
