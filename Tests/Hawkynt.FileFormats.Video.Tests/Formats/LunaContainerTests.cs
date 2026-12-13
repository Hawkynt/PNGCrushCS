using System;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Avi.Tests;
using FileFormat.Core;
using FileFormat.Matroska;
using FileFormat.Mp4;
using FileFormat.Mp4.Tests;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests;

/// <summary>Container-level preservation of the Luna tags; the payloads are deliberately not coded pictures.</summary>
[TestFixture]
public sealed class LunaContainerTests {

  [TestCase("LR1A")]
  [TestCase("LY1A")]
  [Category("Unit")]
  public void AviRemux_PreservesTagBitmapHeaderAndOpaquePackets(string tag) {
    byte[][] samples = [[0x11, 0x22, 0x33], [0x44, 0x55]];
    byte[] extension = [0xAB, 0xCD, 0xEF, 0x12];
    var source = AviReader.FromBytes(AviTestContainer.Build(tag, 17, 9, 24, samples, palette: extension));
    var stream = AviContainer.Streams(source).Single();

    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters(tag)));
      Assert.That(stream.Handler, Is.EqualTo(stream.Codec));
      Assert.That(stream.Width, Is.EqualTo(17));
      Assert.That(stream.Height, Is.EqualTo(9));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(24));
      Assert.That(stream.CodecPrivateData.Length, Is.EqualTo(44));
      Assert.That(stream.CodecPrivateData.Span[40..].ToArray(), Is.EqualTo(extension));
      Assert.That(AviContainer.ReadPackets(source).Select(p => p.Data.ToArray()), Is.EqualTo(samples));
    });

    var avi = VideoIO.Mux<AviWriter>([stream], AviContainer.ReadPackets(source));
    var aviStream = VideoFormatRegistry.ReadStreams(avi).Single();

    var mkv = VideoIO.Mux<MatroskaWriter>([stream], AviContainer.ReadPackets(source));
    var mkvStream = VideoFormatRegistry.ReadStreams(mkv).Single();

    Assert.Multiple(() => {
      Assert.That(aviStream.Codec, Is.EqualTo(stream.Codec));
      Assert.That(aviStream.Handler, Is.EqualTo(stream.Handler));
      Assert.That(aviStream.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
      Assert.That(VideoFormatRegistry.ReadPackets(avi).Select(p => p.Data.ToArray()), Is.EqualTo(samples));
      Assert.That(mkvStream.CodecId, Is.EqualTo("V_MS/VFW/FOURCC"));
      Assert.That(mkvStream.Codec, Is.EqualTo(stream.Codec));
      Assert.That(mkvStream.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
      Assert.That(VideoFormatRegistry.ReadPackets(mkv).Select(p => p.Data.ToArray()), Is.EqualTo(samples));
    });
  }

  [TestCase("LR1A")]
  [TestCase("LY1A")]
  [Category("Unit")]
  public void VisualSampleEntry_RemuxPreservesTagAndOpaquePackets(string tag) {
    byte[][] samples = [[0x01, 0x23, 0x45], [0x67, 0x89]];
    var source = Mp4Reader.FromBytes(Mp4TestContainer.Build(
      [new Mp4TestTrack { Codec = tag, Width = 17, Height = 9, Samples = samples }], brand: "qt  "));
    var stream = Mp4Container.Streams(source).Single();
    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters(tag)));
    Assert.That(stream.CodecPrivateData.Length, Is.GreaterThan(8));
    Assert.That(Mp4Container.ReadPackets(source).Select(p => p.Data.ToArray()), Is.EqualTo(samples));

    var remuxed = Mp4Reader.FromBytes(VideoIO.Mux<Mp4Writer>([stream], Mp4Container.ReadPackets(source)));
    var back = Mp4Container.Streams(remuxed).Single();

    Assert.Multiple(() => {
      Assert.That(back.Codec, Is.EqualTo(stream.Codec));
      Assert.That(back.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
      Assert.That(Mp4Container.ReadPackets(remuxed).Select(p => p.Data.ToArray()), Is.EqualTo(samples));
    });
  }

  [Test]
  [Category("Unit")]
  public void UnknownVfwVariant_RefusalIdentifiesActualFourCcRatherThanOnlyWrapper() {
    var source = AviReader.FromBytes(AviTestContainer.Build("LR1Z", 17, 9, 24, [[1, 2, 3]]));
    var mkv = VideoIO.Mux<MatroskaWriter>(AviContainer.Streams(source), AviContainer.ReadPackets(source));
    var stream = VideoFormatRegistry.ReadStreams(mkv).Single();

    var failure = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream));
    Assert.That(failure!.Message, Does.Contain("LR1Z").And.Contain("V_MS/VFW/FOURCC"));
    var encodeFailure = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream));
    Assert.That(encodeFailure!.Message, Does.Contain("LR1Z"));
  }
}
