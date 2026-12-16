using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mxf;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mxf;

[TestFixture]
public sealed class SonyRawMxfTests {

  // A synthetic MXF exercising the KLV/descriptor boundary only. The payload is
  // not a Sony frame and must never be treated as one.
  private static (byte[] File, byte[] Payload, int PayloadOffset) _Fixture(byte family, byte profile, bool sonyContainer = true) {
    var (stream, packets) = MxfContainerTests.Encode("MPG2", 64, 48, 1);
    var file = VideoIO.Mux<MxfWriter>([stream], packets);
    var payload = packets.Single().Data.ToArray();
    var offset = file.AsSpan().IndexOf(payload);
    Assert.That(offset, Is.GreaterThanOrEqualTo(20));

    // Keep the track number and BER length, but replace the private key's prefix.
    Convert.FromHexString("060E2B34010201060E06").CopyTo(file, offset - 20);
    var codingPrefix = Convert.FromHexString("32010010060E2B34040101030401020201");
    var coding = Convert.FromHexString("060E2B34040101060E06040102060001");
    coding[13] = family;
    coding[14] = profile;
    var container = Convert.FromHexString("060E2B34040101060E060D0302020100");
    if (family == 4)
      container[13] = 1;

    var oldContainer = Convert.FromHexString("060E2B34040101020D01030102046001");
    var codingCount = 0;
    for (var i = 0; i <= offset - 20 - 20; ++i) {
      if (file.AsSpan(i).StartsWith(codingPrefix)) {
        coding.CopyTo(file, i + 4);
        ++codingCount;
      }
      if (sonyContainer && file.AsSpan(i).StartsWith(oldContainer))
        container.CopyTo(file, i);
    }
    Assert.That(codingCount, Is.GreaterThan(0), "fixture picture descriptor");
    return (file, payload, offset);
  }

  [TestCase(6, 5, "Sony X-OCN ST")]
  [TestCase(6, 6, "Sony X-OCN LT")]
  [TestCase(6, 7, "Sony X-OCN XT")]
  [TestCase(6, 0x7F, "Sony X-OCN")]
  [TestCase(4, 2, "Sony RAW SQ")]
  [Category("Unit")]
  public void KnownSonyLabel_IsNamedAndOpaque(int family, int profile, string name) {
    var (file, payload, _) = _Fixture((byte)family, (byte)profile);
    var container = MxfContainer.FromBytes(file);
    var stream = MxfContainer.Streams(container).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.None));
      Assert.That(stream.CodecId, Is.EqualTo($"{name} (urn:smpte:ul:060e2b34.04010106.0e060401.02{family:x2}{profile:x2}01)"));
      Assert.That(MxfContainer.ReadPackets(container, stream.Index).Single().Data.ToArray(), Is.EqualTo(payload));
      Assert.That(() => VideoFormatRegistry.CreateDecoder(stream), Throws.TypeOf<NotSupportedException>().With.Message.Contains(name));
      Assert.That(() => MxfWriter.Create([stream], VideoMetadata.Empty), Throws.TypeOf<NotSupportedException>().With.Message.Contains(name));
    });
  }

  [Test]
  [Category("Unit")]
  public void UnknownPrivateLabel_WithoutSonyContainer_IsNotIdentifiedAsSonyRaw() {
    var (file, _, _) = _Fixture(0x7F, 5, sonyContainer: false);
    var stream = MxfContainer.Streams(MxfContainer.FromBytes(file)).Single();
    Assert.That(stream.CodecId, Is.EqualTo("urn:smpte:ul:060e2b34.04010106.0e060401.027f0501"));
  }

  [Test]
  [Category("Unit")]
  public void SyntheticOpaquePayload_ThousandSingleByteMutations_AreNeverDecoded() {
    var (file, payload, offset) = _Fixture(6, 6);
    var random = new Random(1561);
    for (var i = 0; i < 1000; ++i) {
      var index = random.Next(payload.Length);
      var original = file[offset + index];
      file[offset + index] ^= (byte)random.Next(1, 256);
      try {
        var container = MxfContainer.FromBytes(file);
        var stream = MxfContainer.Streams(container).Single();
        var packet = MxfContainer.ReadPackets(container, stream.Index).Single();
        Assert.That(packet.Data.Span.SequenceEqual(file.AsSpan(offset, payload.Length)), Is.True, $"mutation {i}");
        Assert.That(() => VideoFormatRegistry.CreateDecoder(stream), Throws.TypeOf<NotSupportedException>().With.Message.Contains("Sony X-OCN LT"), $"mutation {i}");
      } finally {
        file[offset + index] = original;
      }
    }
  }
}
