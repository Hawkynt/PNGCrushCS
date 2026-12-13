using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Dpg;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Dpg;

[TestFixture]
public sealed class DpgContainerTests {

  private static readonly byte[] _video = [
    0, 0, 1, 0xB3, 0x10, 0x00, 0xC0, 0x13, 0, 0, 0x20, 0,
    0, 0, 1, 0xB8, 0, 8, 0, 0,
    0, 0, 1, 0, 0, 8, 0xFF, 0xFF,
    0, 0, 1, 1, 0x55,
    0, 0, 1, 0xB7,
  ];

  private static byte[] _Audio() {
    var audio = new byte[576];
    new byte[] { 0xFF, 0xFD, 0x88, 0 }.CopyTo(audio, 0);
    return audio;
  }

  private static void _Put(byte[] bytes, int offset, int value)
    => BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);

  private static int _Get(byte[] bytes, int offset)
    => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset));

  private static byte[] _File(int version, int audioSelector = 0) {
    var audio = _Audio();
    var start = version switch { 0 => 36, 1 => 40, 4 => 98356, _ => 48 };
    var videoAt = start + audio.Length;
    var indexAt = videoAt + _video.Length;
    var bytes = new byte[indexAt + (version >= 2 ? 8 : 0)];
    "DPG0"u8.CopyTo(bytes);
    bytes[3] += (byte)version;
    _Put(bytes, 4, 1);
    _Put(bytes, 8, 15 * 256 + 128);
    _Put(bytes, 12, 32000);
    _Put(bytes, 16, audioSelector);
    _Put(bytes, 20, start);
    _Put(bytes, 24, audio.Length);
    _Put(bytes, 28, videoAt);
    _Put(bytes, 32, _video.Length);
    if (version == 1)
      _Put(bytes, 36, 1);
    if (version >= 2) {
      _Put(bytes, 36, indexAt);
      _Put(bytes, 40, 8);
      _Put(bytes, 44, 1);
      _Put(bytes, indexAt + 4, 12);
    }
    if (version == 4) {
      "THM0"u8.CopyTo(bytes.AsSpan(48));
      bytes[52] = 31;
      bytes[53] = 128;
    }
    audio.CopyTo(bytes, start);
    _video.CopyTo(bytes, videoAt);
    return bytes;
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(3)]
  [TestCase(4)]
  [Category("Unit")]
  public void HeaderAndPacketCopyRoundTrip(int version) {
    var file = _File(version);
    var dpg = DpgContainer.FromBytes(file);
    var streams = DpgContainer.Streams(dpg);
    var packets = DpgContainer.ReadPackets(dpg).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Dpg));
      Assert.That(dpg.Version, Is.EqualTo(version));
      Assert.That(dpg.PixelFormat, Is.EqualTo(version == 0 ? 3 : 1));
      Assert.That(streams[0].FrameRate.ToDouble(), Is.EqualTo(15.5));
      Assert.That(streams[0].Width, Is.EqualTo(256));
      Assert.That(streams[0].Height, Is.EqualTo(192));
      Assert.That(streams[1].Codec, Is.EqualTo(CodecTag.FromCharacters("mpga")));
      Assert.That(packets.Single(p => p.StreamIndex == 1).Data.ToArray(), Is.EqualTo(_Audio()));
      Assert.That(packets.Single(p => p.StreamIndex == 0).IsKeyFrame, Is.True);
      Assert.That(dpg.GopIndex.Count, Is.EqualTo(version >= 2 ? 1 : 0));
    });

    var muxed = VideoFormatRegistry.Mux(VideoFormat.Dpg, streams, packets, DpgContainer.Metadata(dpg));
    var reopened = DpgContainer.FromBytes(muxed);
    Assert.Multiple(() => {
      Assert.That(reopened.Version, Is.EqualTo(version));
      Assert.That(reopened.PixelFormat, Is.EqualTo(dpg.PixelFormat));
      Assert.That(muxed.AsSpan(_Get(muxed, 28), _Get(muxed, 32)).ToArray(), Is.EqualTo(_video));
      Assert.That(muxed.AsSpan(_Get(muxed, 20), _Get(muxed, 24)).ToArray(), Is.EqualTo(_Audio()));
      Assert.That(reopened.Thumbnail.ToArray(), Is.EqualTo(dpg.Thumbnail.ToArray()));
      Assert.That(DpgContainer.ReadPackets(reopened).Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
    });
  }

  [Test]
  [Category("Unit")]
  public void ThumbnailUsesRedInLowFiveBits() {
    var dpg = DpgContainer.FromBytes(_File(4));
    Assert.That(dpg.DecodeThumbnailRgb24().AsSpan(0, 3).ToArray(), Is.EqualTo(new byte[] { 255, 0, 0 }));
  }

  [TestCase(1, "GSM ")]
  [TestCase(2, "GSM ")]
  [TestCase(3, "vrbs")]
  [Category("Unit")]
  public void LegacyAudioIsRetained(int selector, string tag) {
    var dpg = DpgContainer.FromBytes(_File(2, selector));
    Assert.That(DpgContainer.Streams(dpg)[1].Codec, Is.EqualTo(CodecTag.FromCharacters(tag)));
    Assert.That(DpgContainer.ReadPackets(dpg, 1).Single().Data.ToArray(), Is.EqualTo(_Audio()));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedOverlappingAndDamagedIndexAreRejected() {
    var file = _File(2);
    Assert.Throws<InvalidDataException>(() => DpgContainer.FromBytes(file[..^1]));
    _Put(file, 36, _Get(file, 28));
    Assert.Throws<InvalidDataException>(() => DpgContainer.FromBytes(file));
    file = _File(2);
    _Put(file, _Get(file, 36) + 4, int.MaxValue);
    Assert.Throws<InvalidDataException>(() => DpgContainer.FromBytes(file));
  }
}
