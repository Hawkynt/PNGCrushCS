using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class SanmVideoDecoderTests {

  internal static MediaStreamInfo Stream(int width = 8, int height = 8, byte[]? extra = null) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("sanm"),
    Width = width,
    Height = height,
    BitsPerPixel = extra == null ? 16 : 8,
    CodecPrivateData = extra ?? [],
    TimeBase = new Rational(1, 15),
  };

  internal static byte[] Bl16(int width, int height, byte mode, byte[] payload, ushort sequence = 0, byte rotation = 0) {
    var data = new byte[560 + payload.Length];
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), width);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), height);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(16), sequence);
    data[18] = mode;
    data[19] = rotation;
    payload.CopyTo(data, 560);
    return data;
  }

  [TestCase(8, 8)]
  [TestCase(9, 11)]
  [TestCase(800, 600)]
  [Category("Unit")]
  public void RawBl16PreservesNativeWords(int width, int height) {
    var pixels = new byte[width * height * 2];
    new Random(1312).NextBytes(pixels);
    var decoder = SanmVideoDecoder.Create(Stream(width, height));
    Assert.That(decoder.TryDecode(new(0, Bl16(width, height, 0, pixels)), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgb565));
    Assert.That(frame.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void ReferenceRotationAndEmptyRepeatPreservePicture() {
    var pixels = new byte[128];
    Array.Fill(pixels, (byte)0xA5);
    var decoder = SanmVideoDecoder.Create(Stream());
    Assert.That(decoder.TryDecode(new(0, Bl16(8, 8, 0, pixels, rotation: 1)), out _), Is.True);
    Assert.That(decoder.TryDecode(new(0, Bl16(8, 8, 3, [], sequence: 1)), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(pixels));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void ByteRleAndCodebookDecodeNativeWords() {
    var decoder = SanmVideoDecoder.Create(Stream());
    var rle = Bl16(8, 8, 5, [255, 0xA5]);
    BinaryPrimitives.WriteInt32LittleEndian(rle.AsSpan(36), 128);
    Assert.That(decoder.TryDecode(new(0, rle), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo((byte)0xA5));

    var indexed = Bl16(8, 8, 8, [127, 7]);
    BinaryPrimitives.WriteUInt16LittleEndian(indexed.AsSpan(40 + 7 * 2), 0x1234);
    Assert.That(decoder.TryDecode(new(0, indexed), out frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 0x34, 0x12, 0x34, 0x12 }));
  }

  [Test]
  [Category("Unit")]
  public void FobjScanlineAndPalettePreserveIndices() {
    var extra = new byte[1026];
    extra[0] = 2;
    extra[2 + 5 * 4 + 2] = 0xAB;
    var decoder = SanmVideoDecoder.Create(Stream(2, 2, extra));
    // FOBJ 3, origin (0,0), size 2x2, literal row [5,0], repeated row [7,7].
    byte[] packet = [
      70, 79, 66, 74, 0, 0, 0, 23,
      3, 0, 0, 0, 0, 0, 2, 0, 2, 0, 0, 0, 0, 0,
      3, 0, 2, 5, 0, 2, 0, 3, 7,
    ];
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Indexed8));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 5, 0, 7, 7 }));
    Assert.That(frame.Palette![15], Is.EqualTo(0xAB));
  }

  [Test]
  [Category("Unit")]
  public void Bl16RecursiveBlocksAndMotionUseReferenceBuffers() {
    var decoder = SanmVideoDecoder.Create(Stream());
    byte[] code = [0xFF, 0xFE, 0x34, 0x12, 0xF9, 0xFA, 0xFB];
    var data = Bl16(8, 8, 2, code, rotation: 1);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(24), 0x1111);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26), 0x2222);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28), 0x3333);
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(0)), Is.EqualTo(0x1234));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(8)), Is.EqualTo(0x1111));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(64)), Is.EqualTo(0x2222));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(72)), Is.EqualTo(0x3333));
    Assert.That(decoder.TryDecode(new(0, Bl16(8, 8, 2, [0], sequence: 1)), out var next), Is.True);
    Assert.That(next.PixelData, Is.EqualTo(frame.PixelData));
  }

  [TestCase(1)]
  [TestCase(7)]
  [Category("Unit")]
  public void QuarterResolutionBl16InterpolatesHorizontalAndVerticalColors(int mode) {
    var payload = new byte[mode == 1 ? 32 : 16];
    for (var i = 0; i < 16; ++i) {
      if (mode == 1)
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(i * 2), 0xF800);
      else
        payload[i] = 4;
    }
    var data = Bl16(9, 8, (byte)mode, payload);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(48), 0xF800);
    var decoder = SanmVideoDecoder.Create(Stream(9, 8));
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(18)), Is.EqualTo(0xF800));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(36)), Is.EqualTo(0xF800));
  }

  internal static byte[] Chunk(ReadOnlySpan<byte> tag, byte[] payload) {
    var chunk = new byte[8 + payload.Length + (payload.Length & 1)];
    tag.CopyTo(chunk);
    BinaryPrimitives.WriteInt32BigEndian(chunk.AsSpan(4), payload.Length);
    payload.CopyTo(chunk, 8);
    return chunk;
  }

  internal static byte[] Fobj(byte mode, int width, int height, byte[] payload, byte parameter = 0, ushort parameter2 = 0) {
    var data = new byte[14 + payload.Length];
    data[0] = mode;
    data[1] = parameter;
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), (ushort)height);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), parameter2);
    payload.CopyTo(data, 14);
    return Chunk("FOBJ"u8, data);
  }

  private static SanmVideoDecoder _Indexed() {
    var extra = new byte[1026];
    extra[0] = 2;
    return SanmVideoDecoder.Create(Stream(8, 8, extra));
  }

  [TestCase(37)]
  [TestCase(47)]
  [TestCase(48)]
  [Category("Unit")]
  public void IndexedMotionCodecsDecodeRawKeyframes(int mode) {
    var headerLength = mode == 47 ? 26 : 16;
    var payload = new byte[headerLength + 64];
    if (mode == 48)
      payload[1] = 1;
    for (var i = 0; i < 64; ++i)
      payload[headerLength + i] = (byte)i;
    var decoder = _Indexed();
    Assert.That(decoder.TryDecode(new(0, Fobj((byte)mode, 8, 8, payload)), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(payload.AsSpan(headerLength).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void Codec47StoreFetchAndMotionUsePreviousFrame() {
    var key = new byte[26 + 64];
    key[3] = 1;
    key.AsSpan(26).Fill(17);
    var decoder = _Indexed();
    byte[] packet = [.. Chunk("STOR"u8, []), .. Fobj(47, 8, 8, key)];
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo((byte)17));
    var motion = new byte[27];
    motion[0] = 1;
    motion[2] = 2;
    Assert.That(decoder.TryDecode(new(0, Fobj(47, 8, 8, motion)), out frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo((byte)17));
    Assert.That(decoder.TryDecode(new(0, Chunk("FTCH"u8, [])), out frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo((byte)17));
  }

  [Test]
  [Category("Unit")]
  public void CustomTilesAndPaletteTransformComposeWithEarlierObjects() {
    var decoder = _Indexed();
    var tiles = new byte[8 + 4];
    tiles.AsSpan(0, 8).Fill(0x33);
    // Two tile columns, each with a mask and two indices.
    byte[] tilePayload = [.. tiles.AsSpan(0, 8).ToArray(), 0xC0, 0, 0, 0xC0, 0, 0];
    var transform = new byte[8 * 4];
    for (var i = 0; i < 8; ++i) {
      transform[i * 4] = 2;
      transform[i * 4 + 3] = 8;
    }
    byte[] packet = [.. Fobj(5, 8, 8, tilePayload, parameter2: 1), .. Fobj(23, 8, 8, transform, parameter2: 2)];
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo((byte)5));
  }

  [Test]
  [Category("Unit")]
  public void XpalDeltasUpdateNativePaletteWithoutChangingIndices() {
    var decoder = _Indexed();
    var init = new byte[4 + 1536 + 768];
    init[3] = 2;
    BinaryPrimitives.WriteInt16LittleEndian(init.AsSpan(4 + 3 * 2), 128);
    init[4 + 1536 + 3] = 10;
    var key = new byte[26 + 64];
    key.AsSpan(26).Fill(1);
    byte[] packet = [.. Chunk("XPAL"u8, init), .. Fobj(47, 8, 8, key)];
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.Palette![3], Is.EqualTo(10));
    packet = [.. Chunk("XPAL"u8, [0, 0, 0, 1]), .. Fobj(47, 8, 8, key)];
    Assert.That(decoder.TryDecode(new(0, packet), out frame), Is.True);
    Assert.That(frame.Palette![3], Is.EqualTo(11));
    Assert.That(frame.PixelData, Is.All.EqualTo((byte)1));
  }

  [TestCase(21)]
  [TestCase(44)]
  [Category("Unit")]
  public void SkipLiteralObjectsPreserveUntouchedPixels(int codec) {
    var decoder = _Indexed();
    // Two pixels at x=1 and x=2, all remaining pixels untouched.
    Assert.That(decoder.TryDecode(new(0, Fobj((byte)codec, 8, 1, [6, 0, 1, 0, 1, 0, 12, 34])), out var frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(0, 8).ToArray(), Is.EqualTo(new byte[] { 0, 12, 34, 0, 0, 0, 0, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void SparseObjectsUseCumulativeCoordinates() {
    var decoder = _Indexed();
    Assert.That(decoder.TryDecode(new(0, Fobj(2, 8, 8, [1, 0, 1, 17, 2, 0, 1, 23])), out var frame), Is.True);
    Assert.That(frame.PixelData[9], Is.EqualTo(17));
    Assert.That(frame.PixelData[19], Is.EqualTo(23));
  }

  [Test]
  [Category("Unit")]
  public void Bl16CodebookAndSecondReferencePreserveNativeWords() {
    var decoder = SanmVideoDecoder.Create(Stream());
    var indices = new byte[64];
    Array.Fill(indices, (byte)7);
    var packet = Bl16(8, 8, 6, indices, rotation: 1);
    BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(54), 0x1234);
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    var expected = frame.PixelData;
    Assert.That(decoder.TryDecode(new(0, Bl16(8, 8, 3, [], sequence: 1, rotation: 2)), out frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(expected));
    Assert.That(decoder.TryDecode(new(0, Bl16(8, 8, 4, [], sequence: 2)), out frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void AnimWithUnstatedDimensionsInfersCanvasFromFirstObject() {
    var extra = new byte[1026];
    extra[0] = 2;
    var decoder = SanmVideoDecoder.Create(Stream(0, 0, extra));
    Assert.That(decoder.TryDecode(new(0, Chunk("NPAL"u8, new byte[768])), out _), Is.False);
    Assert.That(decoder.TryDecode(new(0, Fobj(3, 2, 2, [2, 0, 3, 7, 2, 0, 3, 9])), out var frame), Is.True);
    Assert.That((frame.Width, frame.Height), Is.EqualTo((2, 2)));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 7, 7, 9, 9 }));
    Assert.That(decoder.TryDecode(new(0, Fobj(3, 3, 2, [2, 0, 5, 1, 2, 0, 5, 2])), out frame), Is.True);
    Assert.That((frame.Width, frame.Height), Is.EqualTo((3, 2)));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 1, 1, 1, 2, 2, 2 }));
  }

  [Test]
  [Category("Unit")]
  public void RebelAssaultUsesItsImplicitFullCanvas() {
    var extra = new byte[1026];
    extra[0] = 1;
    var decoder = SanmVideoDecoder.Create(Stream(0, 0, extra));
    Assert.That(decoder.TryDecode(new(0, Fobj(3, 2, 2, [2, 0, 3, 7, 2, 0, 3, 9])), out var frame), Is.True);
    Assert.That((frame.Width, frame.Height), Is.EqualTo((384, 242)));
    Assert.That(frame.PixelData.AsSpan(384, 2).ToArray(), Is.EqualTo(new byte[] { 9, 9 }));
  }

  [Test]
  [Category("Unit")]
  public void AnimStandardCanvasLocksAfterDiscovery() {
    var extra = new byte[1026];
    extra[0] = 2;
    var decoder = SanmVideoDecoder.Create(Stream(0, 0, extra));
    var payload = new byte[26 + 320 * 200];
    payload.AsSpan(26).Fill(17);
    Assert.That(decoder.TryDecode(new(0, Fobj(47, 320, 200, payload)), out var frame), Is.True);
    Assert.That((frame.Width, frame.Height), Is.EqualTo((320, 200)));
    Assert.That(frame.PixelData, Is.All.EqualTo((byte)17));
    Assert.That(decoder.TryDecode(new(0, Fobj(3, 2, 2, [2, 0, 3, 7, 2, 0, 3, 9])), out frame), Is.True);
    Assert.That((frame.Width, frame.Height), Is.EqualTo((320, 200)));
  }

  [Test]
  [Category("Unit")]
  public void ZfobInflatesTheSameObjectAsFobj() {
    var fobj = Fobj(3, 2, 2, [2, 0, 3, 7, 2, 0, 3, 9]);
    var size = BinaryPrimitives.ReadInt32BigEndian(fobj.AsSpan(4));
    using var compressed = new MemoryStream();
    compressed.Write(fobj.AsSpan(4, 4));
    using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
      zlib.Write(fobj.AsSpan(8, size));
    var payload = compressed.ToArray();
    var decoder = _Indexed();
    Assert.That(decoder.TryDecode(new(0, Chunk("ZFOB"u8, payload)), out var picture), Is.True);
    Assert.That(picture.PixelData.AsSpan(0, 2).ToArray(), Is.EqualTo(new byte[] { 7, 7 }));
    Assert.That(picture.PixelData.AsSpan(8, 2).ToArray(), Is.EqualTo(new byte[] { 9, 9 }));

    BinaryPrimitives.WriteInt32BigEndian(payload, size - 1);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Chunk("ZFOB"u8, payload)), out _));
    BinaryPrimitives.WriteInt32BigEndian(payload, size + 1);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Chunk("ZFOB"u8, payload)), out _));
    BinaryPrimitives.WriteUInt32BigEndian(payload, uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Chunk("ZFOB"u8, payload)), out _));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedDataAndOversizedRunsAreRejected() {
    var decoder = SanmVideoDecoder.Create(Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[559]), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Bl16(8, 8, 0, new byte[127])), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Bl16(8, 8, 8, [255, 0])), out _));
  }
}
