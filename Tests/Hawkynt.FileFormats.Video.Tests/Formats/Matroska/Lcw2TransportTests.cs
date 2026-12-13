using System;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Avi.Tests;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Matroska.Tests;

/// <summary>LCW2 container transport without claiming to interpret the proprietary coding.</summary>
[TestFixture]
public sealed class Lcw2TransportTests {

  [Test]
  [Category("Unit")]
  public void OpaqueLcw2PacketsAndBitmapHeaderSurviveRemux() {
    // Deliberately not LCW2 coded pictures: this verifies the container contract only.
    byte[][] payloads = [[0x83, 0x11, 0xFE], [0x00, 0x54, 0xAA, 0x19]];
    byte[] privateBytes = [0xBE, 0xEF, 0x13, 0x37];
    var avi = AviTestContainer.Build("LCW2", 7, 5, 24, payloads, palette: privateBytes);
    var stream = VideoFormatRegistry.ReadStreams(avi).Single();
    var packets = VideoFormatRegistry.ReadPackets(avi).ToArray();

    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("LCW2")));
      Assert.That(stream.Width, Is.EqualTo(7));
      Assert.That(stream.Height, Is.EqualTo(5));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(24));
      Assert.That(stream.CodecPrivateData.Span[40..].ToArray(), Is.EqualTo(privateBytes));
      Assert.That(packets.Select(static p => p.Data.ToArray()), Is.EqualTo(payloads));
    });

    var aviCopy = VideoIO.Mux<AviWriter>([stream], packets);
    var mkv = VideoIO.Mux<MatroskaWriter>([stream], packets);

    Assert.That(VideoFormatRegistry.ReadStreams(mkv).Single().CodecId, Is.EqualTo("V_MS/VFW/FOURCC"));
    foreach (var copy in new[] { aviCopy, mkv }) {
      var back = VideoFormatRegistry.ReadStreams(copy).Single();
      Assert.Multiple(() => {
        Assert.That(back.Codec, Is.EqualTo(stream.Codec));
        Assert.That(back.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
        Assert.That(back.Width, Is.EqualTo(stream.Width));
        Assert.That(back.Height, Is.EqualTo(stream.Height));
        Assert.That(VideoFormatRegistry.ReadPackets(copy).Select(static p => p.Data.ToArray()), Is.EqualTo(payloads));
      });
    }
  }

  [Test]
  [Category("Unit")]
  public void UnknownVfwCodecIsRefusedByItsActualFourCC() {
    // Use a deliberately unregistered tag, so this remains a refusal test once LCW2 is decoded.
    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("zzzz"),
      CodecId = "V_MS/VFW/FOURCC",
      Width = 7,
      Height = 5,
      BitsPerPixel = 24,
    };

    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
    Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);
    var decode = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream));
    var encode = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream));
    Assert.Multiple(() => {
      Assert.That(decode!.Message, Does.Contain("V_MS/VFW/FOURCC").And.Contain("zzzz"));
      Assert.That(encode!.Message, Does.Contain("zzzz"));
    });
  }
}
