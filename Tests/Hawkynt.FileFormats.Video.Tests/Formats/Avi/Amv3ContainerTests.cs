using System.Linq;
using FileFormat.Core;
using FileFormat.Matroska;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Avi.Tests;

/// <summary>AMV3's container contract, independent of its undocumented picture coding.</summary>
[TestFixture]
public sealed class Amv3ContainerTests {

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void OpaquePacketsAndStreamFormatSurviveAviAndMatroskaRemux(bool hasPrivateBytes) {
    // These are deliberately opaque container payloads, not purported AMV3 frames.
    byte[][] payloads = [[0xAB, 0xCD, 0xEF], [0x12, 0x34, 0x56, 0x78]];
    // The helper can append arbitrary bytes after BITMAPINFOHEADER. These stand in for opaque
    // private data; their contents and the helper's palette count do not describe AMV3 syntax.
    byte[]? privateBytes = hasPrivateBytes ? [0xA1, 0x00, 0xBC, 0xFF, 0x55, 0x00, 0x10, 0x20] : null;
    var avi = AviTestContainer.Build("AMV3", 80, 40, 24, payloads, palette: privateBytes);
    var original = VideoFormatRegistry.ReadStreams(avi).Single();
    var packets = VideoFormatRegistry.ReadPackets(avi).ToArray();

    Assert.That(original.Codec, Is.EqualTo(CodecTag.FromCharacters("AMV3")));
    Assert.That(original.Handler, Is.EqualTo(original.Codec));
    Assert.That(original.CodecPrivateData.Length, Is.EqualTo(40 + (privateBytes?.Length ?? 0)));
    Assert.That(original.CodecPrivateData.Span[40..].ToArray(), Is.EqualTo(privateBytes ?? []));
    Assert.That(packets.Select(static p => p.Data.ToArray()), Is.EqualTo(payloads));

    var aviAgain = VideoIO.Mux<AviWriter>([original], packets);
    var mkv = VideoIO.Mux<MatroskaWriter>([original], packets);
    var mkvStream = VideoFormatRegistry.ReadStreams(mkv).Single();
    var aviFromMkv = VideoIO.Mux<AviWriter>([mkvStream], VideoFormatRegistry.ReadPackets(mkv));

    foreach (var remuxed in new[] { aviAgain, mkv, aviFromMkv }) {
      var stream = VideoFormatRegistry.ReadStreams(remuxed).Single();
      Assert.That(stream.Codec, Is.EqualTo(original.Codec));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(original.CodecPrivateData.ToArray()));
      Assert.That(VideoFormatRegistry.ReadPackets(remuxed).Select(static p => p.Data.ToArray()), Is.EqualTo(payloads));
    }

    Assert.That(mkvStream.CodecId, Is.EqualTo("V_MS/VFW/FOURCC"));
  }
}
