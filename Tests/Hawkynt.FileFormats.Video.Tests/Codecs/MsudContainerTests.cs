using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Avi;
using FileFormat.Avi.Tests;
using FileFormat.Core;
using FileFormat.Matroska;
using FileFormat.Mp4;
using FileFormat.Mp4.Tests;

namespace Hawkynt.FileFormats.Video.Tests;

/// <summary>
/// MSUD's container boundary. The payloads here are opaque; the coding itself is tested by
/// <c>MsudVideoCodecTests</c>. Their private bytes name no implemented coding mode (222 in AVI, none in QuickTime), which is refused by name.
/// </summary>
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
    _AssertModeRefused(back);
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
    _AssertModeRefused(back);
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
    _AssertModeRefused(back);
  }

  /// <summary>
  /// The public msud.avi (samples.mplayerhq.hu/V-codecs/MSUD) carries 274 MSUD packets; FFmpeg's
  /// AVI demuxer (<c>-c copy -f framemd5</c>) reports byte-identical packets with key frames at 0, 85
  /// and 86. The first packet's MD5 and the key-frame positions are pinned here.
  /// </summary>
  [Test]
  [Category("Conformance")]
  public void GivenPublicMsudSample_WhenRead_ThenPacketsMatchFFmpegAndTheStreamIsDecodable() {
    var directory = Environment.GetEnvironmentVariable("MSUD_SAMPLES");
    var path = string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, "msud.avi");
    if (path == null || !File.Exists(path))
      Assert.Inconclusive("Set MSUD_SAMPLES to a directory holding msud.avi.");

    var file = File.ReadAllBytes(path!);
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    var packets = VideoFormatRegistry.ReadPackets(file, stream.Index).ToArray();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(_Tag));
      Assert.That((stream.Width, stream.Height), Is.EqualTo((480, 256)));
      Assert.That(packets, Has.Length.EqualTo(274));
      Assert.That(Convert.ToHexString(MD5.HashData(packets[0].Data.Span)), Is.EqualTo("1EB6023989F7CB5523A13DD0902217AB"));
      Assert.That(packets[0].Data.Length, Is.EqualTo(27865));
      Assert.That(packets.Select(static (p, i) => (p.IsKeyFrame, i)).Where(static t => t.IsKeyFrame).Select(static t => t.i), Is.EqualTo(new[] { 0, 85, 86 }));
    });
    Assert.That(stream.CodecPrivateData.Span[40], Is.EqualTo(12), "the 4:2:0 mode");
    Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<FileFormat.Codecs.MsudVideoDecoder>());
  }

  private static void _AssertModeRefused(MediaStreamInfo stream) {
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
    Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream))!.Message, Does.Contain("MSUD").And.Contain("mode"));
  }
}
