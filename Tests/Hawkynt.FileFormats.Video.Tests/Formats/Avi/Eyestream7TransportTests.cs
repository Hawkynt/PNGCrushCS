using System;
using System.Linq;
using FileFormat.Core;
using FileFormat.Matroska;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Avi.Tests;

[TestFixture]
public sealed class Eyestream7TransportTests {

  [Test]
  [Category("Unit")]
  public void Es07AviRemuxPreservesTheTagFormatAndOpaquePackets() {
    // These are arbitrary container payloads, not ES07 bitstream vectors.
    byte[][] payloads = [[0x17, 0x80, 0x00], [0x00, 0xFF, 0x42, 0x71]];
    byte[] extra = [0xDE, 0xAD, 0xBE, 0xEF];
    var source = AviTestContainer.Build("ES07", 64, 48, 24, payloads, palette: extra);
    var stream = VideoFormatRegistry.ReadStreams(source).Single();

    Assert.Multiple(() => {
      Assert.That(stream.Codec.ToString(), Is.EqualTo("ES07"));
      Assert.That(stream.Handler.ToString(), Is.EqualTo("ES07"));
      Assert.That(stream.CodecPrivateData.Length, Is.EqualTo(44));
      Assert.That(stream.CodecPrivateData.Span[40..].ToArray(), Is.EqualTo(extra));
      Assert.That(VideoFormatRegistry.ReadPackets(source).Select(p => p.Data.ToArray()), Is.EqualTo(payloads));
    });

    var remuxed = VideoIO.Mux<AviWriter>([stream], VideoFormatRegistry.ReadPackets(source));
    var copied = VideoFormatRegistry.ReadStreams(remuxed).Single();

    Assert.Multiple(() => {
      Assert.That(copied.Codec, Is.EqualTo(stream.Codec));
      Assert.That(copied.Handler, Is.EqualTo(stream.Handler));
      Assert.That(copied.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
      Assert.That(VideoFormatRegistry.ReadPackets(remuxed).Select(p => p.Data.ToArray()), Is.EqualTo(payloads));
    });
  }

  [Test]
  [Category("Unit")]
  public void Es07AviRemuxToMatroskaRetainsTheOriginalBitmapHeaderAndPackets() {
    // Exercise the existing VFW wrapper without making assumptions about the codec payload.
    byte[][] payloads = [[0x17, 0x80, 0x00], [0x00, 0xFF, 0x42, 0x71]];
    var source = AviTestContainer.Build("ES07", 64, 48, 24, payloads, palette: [0xDE, 0xAD, 0xBE, 0xEF]);
    var stream = VideoFormatRegistry.ReadStreams(source).Single();

    var remuxed = VideoIO.Mux<MatroskaWriter>([stream], VideoFormatRegistry.ReadPackets(source));
    var copied = VideoFormatRegistry.ReadStreams(remuxed).Single();

    Assert.Multiple(() => {
      Assert.That(copied.CodecId, Is.EqualTo("V_MS/VFW/FOURCC"));
      Assert.That(copied.Codec, Is.EqualTo(stream.Codec));
      Assert.That(copied.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
      Assert.That(VideoFormatRegistry.ReadPackets(remuxed).Select(p => p.Data.ToArray()), Is.EqualTo(payloads));
    });
  }

  [Test]
  [Category("Unit")]
  public void Es07DoesNotFallBackToAnUnrelatedCodec() {
    var source = AviTestContainer.Build("ES07", 64, 48, 24, [[0x17]]);
    var stream = VideoFormatRegistry.ReadStreams(source).Single();

    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
      Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream))!.Message,
        Does.Contain("ES07"));
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream))!.Message,
        Does.Contain("ES07"));
    });
  }
}
