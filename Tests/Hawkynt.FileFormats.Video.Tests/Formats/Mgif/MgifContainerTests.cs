using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mgif;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mgif;

[TestFixture]
[Category("Unit")]
public sealed class MgifContainerTests {

  private static byte[] _Chunk(byte type, byte[] data) {
    var result = new byte[4 + data.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(result, ((uint)data.Length << 8) | type);
    data.CopyTo(result, 4);
    return result;
  }

  private static byte[] _Block(params byte[][] chunks) => _Chunk((byte)chunks.Length, chunks.SelectMany(c => c).ToArray());

  private static byte[] _File(params byte[][] blocks) {
    var header = new byte[595];
    "MGIF97"u8.CopyTo(header);
    header[6] = 26;
    header[8] = 1;
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(9), blocks.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(13), 2);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(15), 22050);
    header[594] = 123;
    return header.Concat(blocks.SelectMany(b => b)).ToArray();
  }

  private static byte[] _Palette() {
    var palette = new byte[512];
    BinaryPrimitives.WriteUInt16LittleEndian(palette.AsSpan(2), 0x7C00);
    return palette;
  }

  private static byte[] _Lzw(params int[] codes) {
    var bytes = new byte[(codes.Length * 9 + 7) / 8];
    for (var i = 0; i < codes.Length; ++i)
      for (var bit = 0; bit < 9; ++bit)
        if ((codes[i] & (1 << bit)) != 0)
          bytes[(i * 9 + bit) / 8] |= (byte)(1 << ((i * 9 + bit) % 8));
    return bytes;
  }

  [Test]
  public void RawPaletteAndOpaqueChunks_AreDecodedAndRemuxed() {
    var pixels = new byte[57600];
    Array.Fill(pixels, (byte)1);
    var file = _File(_Block(_Chunk(3, _Palette()), _Chunk(6, pixels), _Chunk(4, [1, 2, 3, 4]), _Chunk(5, [1, 0, 65, 0]), _Chunk(99, [42])),
      _Block());
    Assert.That(MgifContainer.MatchesSignature(file), Is.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Mgif));
    var container = MgifContainer.FromBytes(file);
    var streams = MgifContainer.Streams(container);
    var packets = MgifContainer.ReadPackets(container).ToArray();
    Assert.That(streams, Has.Count.EqualTo(2));
    Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0 }));
    Assert.That(packets[0].IsKeyFrame, Is.True);
    Assert.That(packets[2].IsKeyFrame, Is.False);
    Assert.That(packets[2].PresentationTimestamp, Is.EqualTo(1));
    Assert.That(VideoIO.Mux<MgifWriter>(streams, packets), Is.EqualTo(file));
    var decoder = FileFormat.Codecs.MgifVideoDecoder.Create(streams[0]);
    Assert.That(decoder.TryDecode(packets[0], out var frame), Is.True);
    Assert.That(frame.ToRgb24().Take(3), Is.EqualTo(new byte[] { 255, 0, 0 }));
    file[0] ^= 1;
    Assert.That(MgifContainer.MatchesSignature(file), Is.Null);
  }

  [Test]
  public void LzwFullPicture_HandlesDictionaryCodesAndClear() {
    // Each run expands to 200 indices of value 1: the first literal is 1,
    // a literal 0 follows, and dictionary code 259 expands to two zero deltas.
    var codes = Enumerable.Range(0, 288)
      .SelectMany(i => (i == 0 ? Array.Empty<int>() : new[] { 256 })
        .Concat(new[] { 1, 0, 259 }).Concat(Enumerable.Repeat(0, 196)))
      .Append(257).ToArray();
    var container = MgifContainer.FromBytes(_File(_Block(_Chunk(3, _Palette()), _Chunk(1, _Lzw(codes)))));
    var decoder = FileFormat.Codecs.MgifVideoDecoder.Create(MgifContainer.Streams(container)[0]);
    Assert.That(decoder.TryDecode(MgifContainer.ReadPackets(container).Single(), out var frame), Is.True);
    Assert.That(frame.ToRgb24(), Is.EqualTo(Enumerable.Range(0, 57600 * 3).Select(i => (byte)(i % 3 == 0 ? 255 : 0)).ToArray()));
  }

  [Test]
  public void LzwFullPicture_CrossesEveryCodeWidthAndResetsAtFourteenBits() {
    // Independent wire schedule: the first 254 literals use 9 bits, then 512 use
    // 10 bits, 1024 use 11, 2048 use 12 and 4096 use 13. Each group stops
    // below dictionary capacity, with a 14-bit clear (or end) code.
    var bytes = new List<byte>();
    uint pending = 0;
    var bits = 0;
    void Write(int code, int width) {
      pending |= (uint)code << bits;
      bits += width;
      while (bits >= 8) {
        bytes.Add((byte)pending);
        pending >>= 8;
        bits -= 8;
      }
    }

    for (var group = 0; group < 4; ++group) {
      Write(1, 9);
      for (var i = 1; i < 254; ++i)
        Write(0, 9);
      for (var width = 10; width <= 13; ++width)
        for (var i = 0; i < (1 << (width - 1)); ++i)
          Write(0, width);
      for (var i = 7934; i < 14400; ++i)
        Write(0, 14);
      Write(group == 3 ? 257 : 256, 14);
    }
    if (bits != 0)
      bytes.Add((byte)pending);

    var container = MgifContainer.FromBytes(_File(_Block(_Chunk(3, _Palette()), _Chunk(1, bytes.ToArray()))));
    var decoder = FileFormat.Codecs.MgifVideoDecoder.Create(MgifContainer.Streams(container)[0]);
    Assert.That(decoder.TryDecode(MgifContainer.ReadPackets(container).Single(), out var frame), Is.True);
    Assert.That(frame.ToRgb24(), Is.EqualTo(Enumerable.Range(0, 57600 * 3).Select(i => (byte)(i % 3 == 0 ? 255 : 0)).ToArray()));
  }

  [Test]
  public void InvalidLzwCodesAndTruncatedCodeStream_AreRefused() {
    foreach (var data in new[] { _Lzw(300, 257), _Lzw(1, 300, 257), _Lzw(1) }) {
      var container = MgifContainer.FromBytes(_File(_Block(_Chunk(1, data))));
      var decoder = FileFormat.Codecs.MgifVideoDecoder.Create(MgifContainer.Streams(container)[0]);
      Assert.That(() => decoder.TryDecode(MgifContainer.ReadPackets(container).Single(), out _),
        Throws.TypeOf<InvalidDataException>());
    }
  }

  [Test]
  public void RejectedBlock_DoesNotLeavePendingAudioInWriter() {
    var valid = _Block(_Chunk(4, [1, 2]));
    var file = _File(valid);
    var container = MgifContainer.FromBytes(file);
    var packets = MgifContainer.ReadPackets(container).ToArray();
    var writer = MgifWriter.Create(MgifContainer.Streams(container), VideoMetadata.Empty);

    var bad = _Block(_Chunk(4, [1, 2]), _Chunk(99, [3]));
    // Last chunk declares two bytes while only one is present.
    bad[11] = 2;
    Assert.That(() => writer.WritePacket(new CodedPacket(0, bad)), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => writer.WritePacket(new CodedPacket(0, _Block(_Chunk(4, [1])))), Throws.TypeOf<InvalidDataException>());
    writer.WritePacket(packets[0]);
    writer.WritePacket(packets[1]);
    Assert.That(writer.Finish(), Is.EqualTo(file));
  }

  [Test]
  public void DifferentialAudio_AccumulatesPerChannelAcrossPacketsWithWraparound() {
    var file = _File(_Block(_Chunk(4, [1, 2, 1, 2])), _Block(_Chunk(4, [1, 2])));
    BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(21), 20000);
    BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(23), -100);
    var container = MgifContainer.FromBytes(file);
    var stream = MgifContainer.Streams(container)[1];
    var decoder = FileFormat.Codecs.MgifAudioDecoder.Create(stream);
    var packets = MgifContainer.ReadPackets(container).Where(p => p.StreamIndex == 1).ToArray();
    Assert.That(packets[0].PresentationTimestamp, Is.Zero);
    Assert.That(packets[0].Duration, Is.EqualTo(2));
    Assert.That(packets[1].PresentationTimestamp, Is.EqualTo(2));
    Assert.That(decoder.Decode(packets[0]), Is.EqualTo(new short[] { 20000, -100, -25536, -200 }));
    Assert.That(decoder.Decode(packets[1]), Is.EqualTo(new short[] { -5536, -300 }));
  }

  [Test]
  public void MismatchedAudio_IsRefusedRatherThanDropped() {
    var container = MgifContainer.FromBytes(_File(_Block(_Chunk(4, [1, 2]))));
    var streams = MgifContainer.Streams(container);
    var packets = MgifContainer.ReadPackets(container).ToArray();
    var writer = MgifWriter.Create(streams, VideoMetadata.Empty);
    writer.WritePacket(packets[0]);
    Assert.That(() => writer.WritePacket(packets[1] with { Data = new byte[] { 2, 1 } }), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => writer.Finish(), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  public void TruncatedBlock_LeavesEarlierPacketsAvailable() {
    var file = _File(_Block(), _Block(_Chunk(6, new byte[57600])));
    var container = MgifContainer.FromBytes(file[..^1]);
    using var packets = MgifContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(() => packets.MoveNext(), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  public void DeltaLzw_UsesCurrentPaletteWithoutRecoloringOldPixels() {
    var pixels = new byte[57600];
    Array.Fill(pixels, (byte)1);
    var palette = _Palette();
    BinaryPrimitives.WriteUInt16LittleEndian(palette.AsSpan(2), 0x03E0);
    // Expanded delta: offset 5, skip 0, copy 1, end row + 63, +63, +51, pixels 1,1.
    byte[] delta = [5, 0, 0, 0, 0, 1, 255, 255, 243, 1, 1];
    var codes = delta.Select((v, i) => (int)(byte)(v - (i == 0 ? 0 : delta[i - 1]))).Append(257).ToArray();
    var container = MgifContainer.FromBytes(_File(_Block(_Chunk(3, _Palette()), _Chunk(6, pixels)),
      _Block(_Chunk(3, palette), _Chunk(2, _Lzw(codes)))));
    var decoder = FileFormat.Codecs.MgifVideoDecoder.Create(MgifContainer.Streams(container)[0]);
    var packets = MgifContainer.ReadPackets(container).ToArray();
    Assert.That(decoder.TryDecode(packets[0], out _), Is.True);
    Assert.That(decoder.TryDecode(packets[1], out var frame), Is.True);
    Assert.That(frame.ToRgb24().Take(9), Is.EqualTo(new byte[] { 0, 255, 0, 0, 255, 0, 255, 0, 0 }));
  }
}
