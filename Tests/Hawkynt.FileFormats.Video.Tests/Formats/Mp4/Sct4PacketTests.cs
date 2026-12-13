using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Mp4.Tests;

/// <summary>Opaque visual sample entry handling, without asserting a real SCT4 packet syntax.</summary>
[TestFixture]
public sealed class Sct4PacketTests {

  [TestCase("SCT4")]
  [TestCase("sct4")]
  [Category("Unit")]
  public void OpaquePacketsAndCompleteSampleEntrySurviveRemux(string fourCC) {
    byte[][] payloads = [[0x83, 0x00, 0xF1], [0x00, 0xFF, 0xA5, 0x38]];
    var source = Mp4TestContainer.Build(fourCC, 64, 48, payloads);
    var stream = VideoFormatRegistry.ReadStreams(source).Single();

    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters(fourCC)));
      Assert.That(stream.CodecPrivateData.Length, Is.GreaterThan(8));
      Assert.That(VideoFormatRegistry.ReadPackets(source).Select(p => p.Data.ToArray()), Is.EqualTo(payloads));
    });

    var remuxed = VideoIO.Mux<Mp4Writer>([stream], VideoFormatRegistry.ReadPackets(source));
    var back = VideoFormatRegistry.ReadStreams(remuxed).Single();

    Assert.Multiple(() => {
      Assert.That(back.Codec, Is.EqualTo(stream.Codec));
      Assert.That(back.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
      Assert.That(VideoFormatRegistry.ReadPackets(remuxed).Select(p => p.Data.ToArray()), Is.EqualTo(payloads));
    });
  }
}
