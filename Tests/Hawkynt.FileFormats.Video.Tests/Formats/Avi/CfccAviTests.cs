using System;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Avi.Tests;

[TestFixture]
public sealed class CfccAviTests {

  [TestCase("CFCC")]
  [TestCase("cfcc")]
  [Category("Unit")]
  public void ReferenceLikePackets_ArePreservedButNeverDecoded(string fourCC) {
    // Constructed opaque payloads, not a claim about the proprietary reference grammar.
    var first = "C:\\capture\\clip.pvd\0"u8.ToArray();
    var second = "D:\\capture\\other.pvd\0"u8.ToArray();
    byte[] extra = [0x12, 0x34, 0x56, 0x78];
    var data = AviTestContainer.Build(fourCC, 64, 48, 24, [first, second], extra);
    var container = AviReader.FromBytes(data);
    var stream = AviContainer.Streams(container).Single();
    var packets = AviContainer.ReadPackets(container).ToArray();

    Assert.That(stream.Codec.ToString(), Is.EqualTo(fourCC));
    Assert.That(stream.Handler.ToString(), Is.EqualTo(fourCC));
    Assert.That(stream.CodecPrivateData.Span[^extra.Length..].ToArray(), Is.EqualTo(extra));
    Assert.That(packets, Has.Length.EqualTo(2));
    Assert.That(packets[0].Data.ToArray(), Is.EqualTo(first));
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(second));
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
    Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);

    var decode = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream));
    Assert.That(decode!.Message, Does.Contain("DPS Perception").And.Contain("CFCC").And.Contain("external"));
    var encode = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream));
    Assert.That(encode!.Message, Does.Contain("DPS Perception").And.Contain("CFCC").And.Contain("undocumented"));
    var pictures = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.DecodeFrames(data).ToList());
    Assert.That(pictures!.Message, Does.Contain("DPS Perception"));
  }

  [Test]
  [Category("Unit")]
  public void UnknownNeighbourTag_DoesNotGetPerceptionDiagnostic() {
    var data = AviTestContainer.Build("CFCX", 64, 48, 24, [[1, 2, 3]]);
    var stream = AviContainer.Streams(AviReader.FromBytes(data)).Single();

    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
    Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);
    var decode = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream));
    Assert.That(decode!.Message, Does.Contain("CFCX").And.Not.Contain("DPS Perception"));
    var encode = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream));
    Assert.That(encode!.Message, Does.Contain("CFCX").And.Not.Contain("DPS Perception"));
  }
}
