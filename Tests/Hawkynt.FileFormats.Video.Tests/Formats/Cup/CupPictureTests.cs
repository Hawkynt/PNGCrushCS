using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Codecs;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Cup;

[TestFixture]
public sealed class CupPictureTests {

  private static CupVideoDecoder _Decoder() => CupVideoDecoder.Create(new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("CUP "),
    Width = 4, Height = 1, BitsPerPixel = 8,
  });

  private static byte[] _Fram(params byte[] row) =>
    CupContainerTests.Chunk("FRAM", [0x82, 0, 0, 0, 0, 3, 0, 0, 0, (byte)row.Length, 0], row);

  [Test]
  public void GivenDeltaRowsAndPalette_WhenDecoded_ThenEarlierSnapshotsRemainUnchanged() {
    var decoder = _Decoder();
    Assert.That(decoder.TryDecode(new(0, _Fram(14, 7)), out var first), Is.True);
    var palette = new byte[768];
    palette[21] = 123;
    Assert.That(decoder.TryDecode(new(0, CupContainerTests.Chunk("RGBS", palette).Concat(_Fram(3, 8, 1, 2, 3)).ToArray()), out var second), Is.True);
    Assert.Multiple(() => {
      Assert.That(first.PixelData, Is.EqualTo(new byte[] { 7, 7, 7, 7 }));
      Assert.That(second.PixelData, Is.EqualTo(new byte[] { 7, 1, 2, 3 }));
      Assert.That(first.Palette![21], Is.Zero);
      Assert.That(second.Palette![21], Is.EqualTo(123));
    });
  }

  [Test]
  public void GivenSrleLookupRepeatAndSkip_WhenDecoded_ThenCanvasUpdates() {
    var decoder = _Decoder();
    decoder.TryDecode(new(0, _Fram(14, 7)), out _);
    var header = new byte[44];
    header[4] = 3;
    header[8 + 1] = 42;
    header[40] = 4;
    var packet = CupContainerTests.Chunk("SRLE", header, [10, 22, 8, 3]);
    Assert.That(decoder.TryDecode(new(0, packet), out var image), Is.True);
    Assert.That(image.PixelData, Is.EqualTo(new byte[] { 42, 8, 8, 7 }));
  }

  internal static byte[] LiteralLz(byte[] raw) {
    var flags = new byte[raw.Length / 8 + 1];
    for (var i = 0; i < raw.Length; ++i)
      flags[i / 8] |= (byte)(1 << (i % 8));
    var offsets = new byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(offsets, (uint)(8 + flags.Length));
    BinaryPrimitives.WriteUInt32LittleEndian(offsets.AsSpan(4), (uint)(8 + flags.Length + raw.Length));
    var header = new byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(header, 0x2000);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)raw.Length);
    return CupContainerTests.Chunk("LZSS", CupContainerTests.Chunk("LZHD", header), CupContainerTests.Chunk("DATA", offsets, flags, raw, [0, 0]));
  }

  [Test]
  public void GivenCompressedPicture_WhenDecoded_ThenMatchesDirectPicture() {
    var raw = _Fram(14, 9);
    Assert.That(_Decoder().TryDecode(new(0, LiteralLz(raw)), out var image), Is.True);
    Assert.That(image.PixelData, Is.EqualTo(new byte[] { 9, 9, 9, 9 }));
    var rate = LiteralLz(CupContainerTests.Chunk("RATE", [100, 0]));
    var file = CupContainerTests.Chunk("BEAN", CupContainerTests.Chunk("HEAD", [66, 0, 4, 0, 1, 0]),
      CupContainerTests.Chunk("DATA", CupContainerTests.Chunk("BLOK", rate)));
    Assert.That(FileFormat.Cup.CupContainer.ReadPackets(FileFormat.Cup.CupContainer.FromBytes(file)).Single().Duration, Is.EqualTo(100));
  }

  [Test]
  public void GivenOverlappingTriLzReference_WhenDecoded_ThenRepeatedPixelsMatch() {
    var raw = _Fram(12, 9, 9, 9, 9);
    var header = new byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(header, 0x2000);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)raw.Length);
    // 21 literal bytes, then a length-three reference into the byte just emitted.
    var wrapper = CupContainerTests.Chunk("LZSS", CupContainerTests.Chunk("LZHD", header),
      CupContainerTests.Chunk("DATA", [11, 0, 0, 0, 32, 0, 0, 0], [255, 255, 31],
        raw[..21], [0x15, 0x10, 0, 0]));
    Assert.That(_Decoder().TryDecode(new(0, wrapper), out var image), Is.True);
    Assert.That(image.PixelData, Is.EqualTo(new byte[] { 9, 9, 9, 9 }));
  }

  [Test]
  public void GivenOfflineStopAndWait_WhenDecoded_ThenPictureIsUnchanged() {
    var decoder = _Decoder();
    decoder.TryDecode(new(0, _Fram(14, 7)), out _);
    var commands = CupContainerTests.Chunk("TOIL", [2, 0, 6, 7, 0, 0, 0, 0, 2, 1]);
    Assert.That(decoder.TryDecode(new(0, commands), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 7, 7, 7, 7 }));
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, CupContainerTests.Chunk("TOIL", [1, 0, 2, 4])), out _));
  }

  [Test]
  public void GivenRowOverrunOrTruncatedLz_WhenDecoded_ThenRejects() {
    Assert.Throws<InvalidDataException>(() => _Decoder().TryDecode(new(0, _Fram(18, 7)), out _));
    Assert.Throws<InvalidDataException>(() => _Decoder().TryDecode(new(0, LiteralLz(_Fram(14, 9))[..^1]), out _));
  }
}
