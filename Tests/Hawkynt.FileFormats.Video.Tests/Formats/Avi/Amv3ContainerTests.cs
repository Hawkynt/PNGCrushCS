using System.Linq;
using FileFormat.Core;
using FileFormat.Matroska;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Avi.Tests;

/// <summary>AMV3's container contract, independent of its undocumented picture coding.</summary>
[TestFixture]
public sealed class Amv3ContainerTests {

  [Test]
  [Category("Unit")]
  public void OpaquePacketsAndStreamFormatSurviveAviAndMatroskaRemux() {
    // These are deliberately opaque container payloads, not purported AMV3 frames.
    byte[][] payloads = [[0xAB, 0xCD, 0xEF], [0x12, 0x34, 0x56, 0x78]];
    var avi = AviTestContainer.Build("AMV3", 80, 40, 24, payloads);
    var original = VideoFormatRegistry.ReadStreams(avi).Single();
    var packets = VideoFormatRegistry.ReadPackets(avi).ToArray();

    Assert.That(original.Codec, Is.EqualTo(CodecTag.FromCharacters("AMV3")));
    Assert.That(original.Handler, Is.EqualTo(original.Codec));
    Assert.That(original.CodecPrivateData.Length, Is.EqualTo(40));
    Assert.That(packets.Select(static p => p.Data.ToArray()), Is.EqualTo(payloads));

    var aviAgain = VideoIO.Mux<AviWriter>([original], packets);
    var mkv = VideoIO.Mux<MatroskaWriter>([original], packets);

    foreach (var remuxed in new[] { aviAgain, mkv }) {
      var stream = VideoFormatRegistry.ReadStreams(remuxed).Single();
      Assert.That(stream.Codec, Is.EqualTo(original.Codec));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(original.CodecPrivateData.ToArray()));
      Assert.That(VideoFormatRegistry.ReadPackets(remuxed).Select(static p => p.Data.ToArray()), Is.EqualTo(payloads));
    }

    Assert.That(VideoFormatRegistry.ReadStreams(mkv).Single().CodecId, Is.EqualTo("V_MS/VFW/FOURCC"));
  }
}
