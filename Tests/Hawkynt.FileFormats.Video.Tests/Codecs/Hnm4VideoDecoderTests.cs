using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class Hnm4VideoDecoderTests {

  private static MediaStreamInfo _Stream(byte version, int width = 4, int height = 2) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("HNM4"),
    Width = width, Height = height, BitsPerPixel = 8, CodecPrivateData = new byte[] { version },
  };

  private static CodedPacket _Chunk(string id, byte[] payload, byte flags = 0) {
    var bytes = new byte[8 + payload.Length];
    BinaryPrimitives.WriteInt32LittleEndian(bytes, bytes.Length);
    bytes[4] = (byte)id[0];
    bytes[5] = (byte)id[1];
    bytes[7] = flags;
    payload.CopyTo(bytes, 8);
    return new(0, bytes);
  }

  private static CodedPacket _Key() => _Chunk("IZ", [
    4, 0, 2, 0xfe,
    0, 0, 0x40, 0xff, // eight literals, then long-copy terminator (01)
    1, 2, 3, 4, 5, 6, 7, 8, 0, 0, 0,
  ]);

  [TestCase(0x40, new byte[] { 1, 3, 5, 7, 2, 4, 6, 8 })]
  [TestCase(0x4a, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 })]
  [Category("Unit")]
  public void KeyFrameUsesVariantDisplayOrder(int version, byte[] expected) {
    var decoder = Hnm4VideoDecoder.Create(_Stream((byte)version));
    Assert.That(decoder.TryDecode(_Key(), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Indexed8));
    Assert.That(frame.PixelData, Is.EqualTo(expected));
  }

  [TestCase(0x40, 0, 252)]
  [TestCase(0x4a, 128, 63)]
  [Category("Unit")]
  public void PaletteUpdatesDoNotEmitFrames(int version, int flags, int red) {
    var decoder = Hnm4VideoDecoder.Create(_Stream((byte)version));
    Assert.That(decoder.TryDecode(_Chunk("PL", [1, 1, 63, 2, 1, 255, 255], (byte)flags), out _), Is.False);
    Assert.That(decoder.TryDecode(_Key(), out var frame), Is.True);
    Assert.That(frame.Palette![3], Is.EqualTo(red));
  }

  [Test]
  [Category("Unit")]
  public void Hnm4DeltaUsesAlternatingBuffersAndRepeatDoesNotSwap() {
    var decoder = Hnm4VideoDecoder.Create(_Stream(0x40));
    decoder.TryDecode(_Key(), out _);
    decoder.TryDecode(_Chunk("IU", [0, 9, 10, 0x80]), out var first);
    Assert.That(first.PixelData, Is.EqualTo(new byte[] { 9, 3, 5, 7, 10, 4, 6, 8 }));
    decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out var repeat);
    Assert.That(repeat.PixelData, Is.EqualTo(first.PixelData));
    decoder.TryDecode(_Chunk("IU", [0x80]), out var second);
    Assert.That(second.PixelData, Is.EqualTo(new byte[] { 1, 3, 5, 7, 2, 4, 6, 8 }));
  }

  [Test]
  [Category("Unit")]
  public void Hnm4aCopiesVerticalPairsFromPreviousBuffer() {
    var decoder = Hnm4VideoDecoder.Create(_Stream(0x4a));
    decoder.TryDecode(_Key(), out _);
    decoder.TryDecode(_Chunk("IU", [0x40, 9, 10, 0xc0]), out _);
    decoder.TryDecode(_Chunk("IU", [0x41, 0, 0, 0xc0]), out var frame);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 9, 2, 3, 4, 10, 6, 7, 8 }));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndOutOfBoundsOperationsAreRefused() {
    var decoder = Hnm4VideoDecoder.Create(_Stream(0x40));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(_Chunk("IZ", [4, 0, 2, 0xfe, 0]), out _));
    decoder.TryDecode(_Key(), out _);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(_Chunk("IU", [0x20, 5]), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(_Chunk("IU", [0, 1]), out _));
  }

  [Test]
  [Category("Unit")]
  public void IntraOverlappingShortAndLongCopiesFillThePicture() {
    var decoder = Hnm4VideoDecoder.Create(_Stream(0x4a));
    // 1 (literal), 00 01 (short copy of 3), 01 (long copy of 4).
    // Both references start one index behind the write cursor.
    var packet = _Chunk("IZ", [4, 0, 2, 0xfe, 0, 0, 0, 0x8a, 17, 255, 0xfa, 0xff]);
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 17, 17, 17, 17, 17, 17, 17, 17 }));
  }

  [Test]
  [Category("Unit")]
  public void PairFillSkipAndReversedSwappedCopyReachTheLastPixel() {
    var decoder = Hnm4VideoDecoder.Create(_Stream(0x40));
    decoder.TryDecode(_Key(), out _);
    // Fill first pair, skip next pair, copy two pairs from the other buffer
    // backwards beginning at its last pair, then swap within each pair.
    var packet = _Chunk("IU", [0x60, 1, 9, 0x20, 1, 0xa2, 3, 0x80, 0x80]);
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 9, 3, 8, 6, 9, 4, 7, 5 }));
  }

  [Test]
  [Category("Unit")]
  public void WordSkipMayReachTheEndOfThePicture() {
    var decoder = Hnm4VideoDecoder.Create(_Stream(0x40));
    decoder.TryDecode(_Key(), out var key);
    Assert.That(decoder.TryDecode(_Chunk("IU", [0x40, 4, 0, 0x80]), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(key.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void IvIsRefusedByNameWithoutChangingReferences() {
    var decoder = Hnm4VideoDecoder.Create(_Stream(0x40));
    decoder.TryDecode(_Key(), out var key);
    Assert.That(Assert.Throws<NotSupportedException>(() => decoder.TryDecode(_Chunk("IV", [0]), out _))!.Message,
      Does.Contain("IV"));
    decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out var repeat);
    Assert.That(repeat.PixelData, Is.EqualTo(key.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void KeyFrameAfterDeltaReinitializesBothReferences() {
    var decoder = Hnm4VideoDecoder.Create(_Stream(0x40));
    decoder.TryDecode(_Key(), out var key);
    decoder.TryDecode(_Chunk("IU", [0, 9, 10, 0x80]), out _);
    decoder.TryDecode(_Key(), out _);
    decoder.TryDecode(_Chunk("IU", [0x80]), out var frame);
    Assert.That(frame.PixelData, Is.EqualTo(key.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void PaletteRangeWrapsAndPreviouslyReturnedFrameIsIndependent() {
    var decoder = Hnm4VideoDecoder.Create(_Stream(0x4a));
    decoder.TryDecode(_Chunk("PL", [255, 2, 1, 2, 3, 4, 5, 6, 255, 255], 128), out _);
    decoder.TryDecode(_Key(), out var frame);
    Assert.That(frame.Palette!.AsSpan(255 * 3, 3).ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
    Assert.That(frame.Palette.AsSpan(0, 3).ToArray(), Is.EqualTo(new byte[] { 4, 5, 6 }));
    decoder.TryDecode(_Chunk("PL", [0, 1, 9, 9, 9], 128), out _);
    Assert.That(frame.Palette.AsSpan(0, 3).ToArray(), Is.EqualTo(new byte[] { 4, 5, 6 }));
  }

  [Test]
  [Category("Unit")]
  public void InvalidDeltaDoesNotPartiallyMutateTheReferenceBuffers() {
    var decoder = Hnm4VideoDecoder.Create(_Stream(0x40));
    decoder.TryDecode(_Key(), out var key);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(_Chunk("IU", [0, 9, 10, 0x20, 10]), out _));
    decoder.TryDecode(_Chunk("IU", [0x80]), out var frame);
    Assert.That(frame.PixelData, Is.EqualTo(key.PixelData));
  }
  [Test]
  [Category("Unit")]
  public void CurrentBufferPairCopyMayOverlapTheDestination() {
    var decoder = Hnm4VideoDecoder.Create(_Stream(0x40));
    decoder.TryDecode(_Key(), out _);
    decoder.TryDecode(_Chunk("IU", [0, 9, 10, 3, 0xfe, 0x7f, 0x80]), out var frame);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 9, 9, 9, 9, 10, 10, 10, 10 }));
  }

  [Test]
  [Category("Unit")]
  public void BacklineUsesFirstIndexFromThePreviousPairOfRows() {
    var decoder = Hnm4VideoDecoder.Create(_Stream(0x40, 4, 4));
    decoder.TryDecode(_Chunk("IZ", [4, 0, 4, 0xfe, 0, 0x40, 0xff, 0xff,
      1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 0, 0, 0]), out _);
    decoder.TryDecode(_Chunk("IU", [0x61, 8, 0x80, 0x80]), out var frame);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] {
      2, 3, 5, 7, 9, 4, 6, 8, 9, 11, 13, 15, 10, 12, 14, 16,
    }));
  }

  [Test]
  [Category("Unit")]
  public void Hnm4aNegativeDisplacementMayCopyOverlappingColumns() {
    var decoder = Hnm4VideoDecoder.Create(_Stream(0x4a));
    decoder.TryDecode(_Key(), out _);
    decoder.TryDecode(_Chunk("IU", [0x40, 9, 10, 0x83, 0xff, 0xff, 0xc0]), out var frame);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 9, 9, 9, 9, 10, 10, 10, 10 }));
  }

  [Test]
  [Category("Unit")]
  public void SmallestPictureAndOddWidthHaveExactDisplayOrder() {
    var smallest = Hnm4VideoDecoder.Create(_Stream(0x40, 1, 2));
    smallest.TryDecode(_Chunk("IZ", [1, 0, 2, 0xfe, 0, 0, 0, 0xc0, 8, 9]), out var pair);
    Assert.That(pair.PixelData, Is.EqualTo(new byte[] { 8, 9 }));
    var odd = Hnm4VideoDecoder.Create(_Stream(0x40, 3, 2));
    odd.TryDecode(_Chunk("IZ", [3, 0, 2, 0xfe, 0, 0, 0, 0xfc, 1, 2, 3, 4, 5, 6]), out var frame);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 1, 3, 5, 2, 4, 6 }));
  }

  [TestCase(0, 2)]
  [TestCase(4, 3)]
  [TestCase(65535, 65534)]
  [Category("Unit")]
  public void InvalidGeometryIsRefusedBeforeAllocation(int width, int height) {
    Assert.Throws<NotSupportedException>(() => Hnm4VideoDecoder.Create(_Stream(0x40, width, height)));
  }
}
