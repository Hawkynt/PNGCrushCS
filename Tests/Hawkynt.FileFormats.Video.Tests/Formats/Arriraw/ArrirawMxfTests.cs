using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mxf;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Arriraw;

[TestFixture]
public sealed class ArrirawMxfTests {
  private static void Replace(byte[] file, byte[] original, byte[] replacement) {
    Assert.That(replacement.Length, Is.EqualTo(original.Length));
    var count = 0;
    for (var i = 0; i <= file.Length - original.Length; ++i) {
      if (!file.AsSpan(i, original.Length).SequenceEqual(original))
        continue;
      replacement.CopyTo(file, i);
      ++count;
      i += original.Length - 1;
    }
    Assert.That(count, Is.Positive);
  }

  // This is a generic synthetic MXF envelope, not a conformant camera recording. Preserve its
  // KLV sizes and indexes while replacing descriptor and picture element identifiers.
  private static byte[] Frame(string codingSuffix, bool hde, byte padding) {
    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("UYVY"),
      Width = 8,
      Height = 2,
      FrameRate = new Rational(25, 1),
      TimeBase = new Rational(1, 25),
      BitsPerPixel = 16,
    };
    var payload = Enumerable.Range(0, 32).Select(static n => (byte)(n + 64)).ToArray();
    var file = VideoIO.Mux<MxfWriter>([stream], [new CodedPacket(0, payload, 0, 0, 1, true)]);
    Replace(file, Convert.FromHexString("060E2B34040101010D01030102057F01"),
      Convert.FromHexString(hde ? "060E2B340401010D0D01030102220200" : "060E2B340401010D0D01030102220100"));
    Replace(file, Convert.FromHexString("060E2B340401010A0401020101020101"),
      Convert.FromHexString("060E2B340401010D04010201" + codingSuffix));
    // Replace DisplayWidth with ImageStartOffset (both UInt32 properties) in the synthetic descriptor.
    Replace(file, [0x32, 0x09, 0, 4, 0, 0, 0, 8], [0x32, 0x13, 0, 4, 0, 0, 0, padding]);
    return file;
  }

  [TestCase("02010101", false, "AR12", 12)]
  [TestCase("02010102", false, "AR1R", 12)]
  [TestCase("02010103", false, "AR13", 13)]
  [TestCase("02010201", true, "AH12", 12)]
  [TestCase("02010202", true, "AH13", 13)]
  [Category("Unit")]
  public void GivenArrirawCodingLabel_WhenDemuxed_ThenPreservePrecisionAndOpaquePacket(string suffix, bool hde, string tag, int bits) {
    var container = MxfContainer.FromBytes(Frame(suffix, hde, 8));
    var stream = MxfContainer.Streams(container).Single();
    var packet = MxfContainer.ReadPackets(container).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters(tag)));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(bits));
      Assert.That(stream.CodecId, Does.StartWith("urn:smpte:ul:"));
      Assert.That(packet.Data.ToArray(), Is.EqualTo(Enumerable.Range(72, 24).Select(static n => (byte)n)));
      Assert.That(packet.ContainerPrivateData.ToArray(), Is.EqualTo(Enumerable.Range(64, 8).Select(static n => (byte)n)));
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(packet.PresentationTimestamp, Is.Zero);
    });
  }

  [TestCase(32)]
  [TestCase(33)]
  [Category("Unit")]
  public void GivenPaddingConsumesPicture_WhenRead_ThenRefuse(byte padding) {
    var container = MxfContainer.FromBytes(Frame("02010101", false, padding));
    Assert.Throws<InvalidDataException>(() => MxfContainer.ReadPackets(container).ToArray());
  }
}
