using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Cfo.Tests;

[TestFixture]
public sealed class CfoReaderTests {

  [Test]
  [Category("Unit")]
  public void SignatureAndMetadataIdentifyCfo() {
    var file = _File(_Slot(0xF1FA, _Chunk(16, [1, 2, 3, 4])));
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Cfo));
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    Assert.That(stream.Codec.ToString(), Is.EqualTo("FLIC"));
    Assert.That(stream.Width, Is.EqualTo(2));
    Assert.That(stream.Height, Is.EqualTo(2));
    Assert.That(stream.BitsPerPixel, Is.EqualTo(8));
    Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 1000)));
    Assert.That(stream.FrameRate, Is.EqualTo(new Rational(1000, 40)));
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Cfo)!.Mux, Is.Null);
    file[0] ^= 1;
    Assert.That(VideoFormatRegistry.Detect(file), Is.Not.EqualTo(VideoFormat.Cfo));
  }

  [Test]
  [Category("Unit")]
  public void CommandSlotsAreSkippedButConsumeTime() {
    var first = _Chunk(16, [1, 2, 3, 4]);
    var second = _Chunk(16, [4, 3, 2, 1]);
    var file = _File(_Slot(0xF1FA, first), _Slot(0xFAF1, _Chunk(10, [63, 0], true)), _Slot(0xF1FA, second));
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.That(packets, Has.Length.EqualTo(2));
    Assert.That(packets[0].Data.ToArray(), Is.EqualTo(first));
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(second));
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 80 }));
    Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 80 }));
    Assert.That(packets.Select(p => p.Duration), Is.All.EqualTo(40L));
    Assert.That(packets[0].IsKeyFrame, Is.False, "a full image alone does not reset the palette");
    Assert.That(VideoFormatRegistry.ReadPackets(file, 1), Is.Empty);
  }

  [Test]
  [Category("Unit")]
  public void PaletteUpdateUsesExistingFlicDecoder() {
    var palette = _Chunk(4, [1, 0, 0, 1, 255, 0, 0]);
    var update = _Chunk(4, [1, 0, 0, 1, 0, 255, 0]);
    var file = _File(_Slot(0xF1FA, palette, _Chunk(16, [0, 0, 0, 0])), _Slot(0xF1FA, update));
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    var frames = VideoIO.Decode(VideoFormatRegistry.ReadPackets(file), stream, VideoFormatRegistry.CreateDecoder)
      .Select(f => f.Image).ToArray();
    Assert.That(frames, Has.Length.EqualTo(2));
    Assert.That(frames[0].Palette!.Take(3), Is.EqualTo(new byte[] { 255, 0, 0 }));
    Assert.That(frames[1].Palette!.Take(3), Is.EqualTo(new byte[] { 0, 255, 0 }));
    Assert.That(frames[1].PixelData, Is.All.EqualTo((byte)0));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedSubchunkDoesNotLoseEarlierCompletePacket() {
    var file = _File(_Slot(0xF1FA, _Chunk(16, [1, 2, 3, 4])), _Slot(0xF1FA, _Chunk(16, [4, 3, 2, 1])));
    using var packets = VideoFormatRegistry.ReadPackets(file[..^1]).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void InvalidFirstOffsetAndUnknownSlotAreRefused() {
    var file = _File(_Slot(0x1234));
    Assert.Throws<InvalidDataException>(() => CfoContainer.ReadPackets(CfoContainer.FromBytes(file)).ToArray());
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(18), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => CfoContainer.FromBytes(file));
  }

  private static byte[] _File(params byte[][] slots) {
    var header = new byte[24];
    "CFO\0"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), (ushort)slots.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(14), 40);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(18), 24);
    return [.. header, .. slots.SelectMany(s => s)];
  }

  private static byte[] _Slot(ushort type, params byte[][] chunks) {
    var header = new byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)(8 + chunks.Sum(c => c.Length)));
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), type);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), (ushort)chunks.Length);
    return [.. header, .. chunks.SelectMany(c => c)];
  }

  private static byte[] _Chunk(ushort type, byte[] payload, bool command = false) {
    var header = new byte[6];
    BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)(payload.Length + (command ? 0 : 6)));
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), type);
    return [.. header, .. payload];
  }
}
