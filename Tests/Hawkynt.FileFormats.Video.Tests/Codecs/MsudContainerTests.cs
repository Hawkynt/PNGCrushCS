using System;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Avi.Tests;
using FileFormat.Core;
using FileFormat.Matroska;
using FileFormat.Mp4;
using FileFormat.Mp4.Tests;

namespace Hawkynt.FileFormats.Video.Tests;

/// <summary>MSUD's opaque container boundary, not a compressed-frame conformance fixture.</summary>
[TestFixture]
public sealed class MsudContainerTests {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("MSUD");

  // Deliberately arbitrary payloads and private bytes: they exercise transport, not the vendor bitstream.
  private static byte[][] _Packets() => [[0x12, 0x34, 0x56], [0xAB, 0xCD, 0xEF, 0x01]];
  private static byte[] _Avi() => AviTestContainer.Build("MSUD", 8, 4, 24, _Packets(), [0xDE, 0xAD, 0xBE, 0xEF]);

  [Test]
  [Category("Unit")]
  public void GivenMsudAvi_WhenRemuxed_ThenHeaderAndOpaquePacketsSurvive() {
    var avi = _Avi();
    var stream = VideoFormatRegistry.ReadStreams(avi).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(_Tag));
      Assert.That(stream.Handler, Is.EqualTo(_Tag));
      Assert.That(stream.Width, Is.EqualTo(8));
      Assert.That(stream.Height, Is.EqualTo(4));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(24));
      Assert.That(stream.CodecPrivateData.ToArray().Skip(40), Is.EqualTo(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }));
    });
    var remuxed = VideoIO.Mux<AviWriter>([stream], VideoFormatRegistry.ReadPackets(avi));
    var back = VideoFormatRegistry.ReadStreams(remuxed).Single();
    Assert.That(back.Codec, Is.EqualTo(_Tag));
    Assert.That(back.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
    Assert.That(VideoFormatRegistry.ReadPackets(remuxed).Select(p => p.Data.ToArray()), Is.EqualTo(_Packets()));
    _AssertUnsupported(back);
  }

  [Test]
  [Category("Unit")]
  public void GivenMsudVfwTrack_WhenRemuxedToMatroska_ThenEmbeddedCodecIsIdentified() {
    var avi = _Avi();
    var stream = VideoFormatRegistry.ReadStreams(avi).Single();
    var mkv = VideoIO.Mux<MatroskaWriter>([stream], VideoFormatRegistry.ReadPackets(avi));
    var back = VideoFormatRegistry.ReadStreams(mkv).Single();
    Assert.Multiple(() => {
      Assert.That(back.CodecId, Is.EqualTo("V_MS/VFW/FOURCC"));
      Assert.That(back.Codec, Is.EqualTo(_Tag));
      Assert.That(back.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
      Assert.That(VideoFormatRegistry.ReadPackets(mkv).Select(p => p.Data.ToArray()), Is.EqualTo(_Packets()));
    });
    _AssertUnsupported(back);
  }

  [Test]
  [Category("Unit")]
  public void GivenSyntheticMsudSampleEntry_WhenRemuxed_ThenEntryAndSyncFlagsSurvive() {
    var mov = Mp4TestContainer.Build([new Mp4TestTrack {
      Codec = "MSUD", Samples = _Packets(), SyncSamples = [1],
    }], brand: "qt  ");
    var stream = VideoFormatRegistry.ReadStreams(mov).Single();
    Assert.That(stream.Codec, Is.EqualTo(_Tag));
    var remuxed = VideoIO.Mux<Mp4Writer>([stream], VideoFormatRegistry.ReadPackets(mov));
    var back = VideoFormatRegistry.ReadStreams(remuxed).Single();
    var packets = VideoFormatRegistry.ReadPackets(remuxed).ToArray();
    Assert.Multiple(() => {
      Assert.That(back.Codec, Is.EqualTo(_Tag));
      Assert.That(back.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(_Packets()));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false }));
    });
    _AssertUnsupported(back);
  }

  private static void _AssertUnsupported(MediaStreamInfo stream) {
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
    Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);
    Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream))!.Message, Does.Contain("MSUD"));
    Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream))!.Message, Does.Contain("MSUD"));
  }
}
