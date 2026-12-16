using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class LegendQVideoDecoderTests {

  [Test]
  [Category("Unit")]
  public void PaletteUpdatesAndSkippedTilesRetainIndependentFrameSnapshots() {
    var decoder = _Decoder(3, 8);
    var palette = _Chunk(1, [0, 0, 0, 63, 0, 0]);
    var first = _Chunk(2, [1, 1, 0xf9, 1]);
    Assert.That(decoder.TryDecode(new(0, palette.Concat(first).ToArray()), out var a), Is.True);
    var update = _Chunk(1, [0, 0, 0, 0, 63, 0]);
    var second = _Chunk(2, [0xff, 0xf9, 1]);
    Assert.That(decoder.TryDecode(new(0, update.Concat(second).ToArray()), out var b), Is.True);
    Assert.That(a.PixelData, Is.EqualTo(Enumerable.Repeat((byte)1, 32).ToArray()));
    Assert.That(b.PixelData, Is.EqualTo(a.PixelData));
    Assert.That(a.Palette![3], Is.EqualTo(255));
    Assert.That(b.Palette![3], Is.Zero);
    Assert.That(b.Palette![4], Is.EqualTo(255));
  }

  [TestCase(3)]
  [TestCase(4)]
  [Category("Unit")]
  public void TwoColourMasksAreMostSignificantBitFirst(int version) {
    var decoder = _Decoder(version, 4);
    var pattern = version == 3 ? _Chunk(2, [1, 2, 0, 0x80])
      : _Chunk(5, [0, 0x80]).Concat(_Chunk(2, [1, 2, 0])).ToArray();
    Assert.That(decoder.TryDecode(new(0, pattern), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 }));
  }

  [Test]
  [Category("Unit")]
  public void ModeSixFillRunsReadOneNewColourPerTile() {
    var decoder = _Decoder(4, 12);
    Assert.That(decoder.TryDecode(new(0, _Chunk(2, [1, 1, 0xfb, 2, 2, 3])), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(Enumerable.Range(0, 48).Select(i => (byte)(i % 12 / 4 + 1)).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void ModeSevenRawTilesAndPackedColourIndices() {
    var decoder = _Decoder(4, 8);
    var raw = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
    var packet = _Chunk(7, []).Concat(_Chunk(2, new byte[] { 0xfb, 2 }.Concat(raw)
      .Concat(new byte[] { 0xf9, 0x24, 0, 0, 0, 10, 11, 12 }).ToArray())).ToArray();
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData.Take(8), Is.EqualTo(new byte[] { 0, 1, 2, 3, 10, 11, 12, 10 }));
  }

  [Test]
  [Category("Unit")]
  public void RelativeMotionCopiesThePreviouslyDecodedTile() {
    var decoder = _Decoder(3, 8);
    Assert.That(decoder.TryDecode(new(0, _Chunk(2, [5, 5, 0xfe, 0])), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(Enumerable.Repeat((byte)5, 32).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void CompactColoursUseNibbleIndices() {
    var decoder = _Decoder(7, 4);
    Assert.That(decoder.TryDecode(new(0, _Chunk(2, [0xf8, 2, 4, 9, 0x11])), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(Enumerable.Repeat((byte)9, 16).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void InvalidRunDoesNotCommitPixelsAndUnsupportedPartialPictureIsNamed() {
    var decoder = _Decoder(3, 8);
    Assert.That(decoder.TryDecode(new(0, _Chunk(2, [1, 1, 2, 2])), out _), Is.True);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Chunk(2, [9, 9, 0xf9, 2])), out _));
    Assert.That(decoder.TryDecode(new(0, _Chunk(2, [0xff, 0xff])), out var frame), Is.True);
    Assert.That(frame.PixelData.Take(8), Is.EqualTo(new byte[] { 1, 1, 1, 1, 2, 2, 2, 2 }));
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, _Chunk(3, [])), out _));
  }

  private static IVideoFrameDecoder _Decoder(int version, int width) {
    var header = new byte[22];
    header[0] = 0x39;
    header[1] = 0x68;
    header[2] = (byte)version;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)(version == 3 ? width : width / 4));
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), (ushort)(version == 3 ? 4 : 1));
    header[8] = header[9] = 4;
    return VideoFormatRegistry.CreateDecoder(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("QVID"),
      Width = width, Height = 4, CodecPrivateData = header,
    });
  }

  private static byte[] _Chunk(ushort kind, byte[] payload) {
    var bytes = new byte[6 + payload.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(bytes, kind);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2), (uint)payload.Length);
    payload.CopyTo(bytes, 6);
    return bytes;
  }
}
