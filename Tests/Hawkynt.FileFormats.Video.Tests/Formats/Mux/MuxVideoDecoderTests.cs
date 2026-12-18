using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mux;

[TestFixture]
public sealed class MuxVideoDecoderTests {

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(3)]
  [TestCase(4)]
  [TestCase(6)]
  [Category("Unit")]
  public void DocumentedModesExpandLiteralAndOverlappingRuns(int mode) {
    var decoder = _Decoder();
    _Palette(decoder, 10);
    // Four literal control codes. The LZ variants produce the same four colour bytes.
    var uncompressed = new byte[] { 0, 0, 0, 0, 7, 7, 7, 7 };
    var input = mode switch {
      1 or 3 => new byte[] { 7, 0xFF, 0x10, 0, 0, 0, 0 },
      4 or 6 => new byte[] { 1, 0, 0, 0x80, 0x41, 0, 0, 0, 0, 7, 1 },
      _ => uncompressed,
    };

    if ((mode & 2) != 0) {
      Assert.That(decoder.TryDecode(_Video(0, 4, 4, uncompressed), out _), Is.False);
      Assert.That(decoder.TryDecode(_Chunk(5, [0, 0]), out _), Is.True);
    }
    Assert.That(decoder.TryDecode(_Video((byte)mode, 4, 4, input), out _), Is.False);
    Assert.That(decoder.TryDecode(_Chunk(5, [1, 0]), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 7, 7, 7, 7 }));
    Assert.That(frame.Palette![21], Is.EqualTo(10));
  }

  [Test]
  [Category("Unit")]
  public void PaletteAndInterSkipApplyAtSyncWithoutMutatingPriorFrame() {
    var decoder = _Decoder();
    _Palette(decoder, 10);
    Assert.That(decoder.TryDecode(_Video(0, 4, 4, [0, 0, 0, 0, 7, 7, 7, 7]), out _), Is.False);
    Assert.That(decoder.TryDecode(_Chunk(5, [0, 0]), out var first), Is.True);

    // Inter prefix 11111 skips three pixels, then prefix 0 replaces the fourth.
    Assert.That(decoder.TryDecode(_Video(2, 5, 1, [0, 0, 0, 0xF8, 3, 8]), out _), Is.False);
    _Palette(decoder, 20);
    Assert.That(decoder.TryDecode(_Chunk(5, [1, 0]), out var second), Is.True);
    Assert.Multiple(() => {
      Assert.That(first.PixelData, Is.EqualTo(new byte[] { 7, 7, 7, 7 }));
      Assert.That(second.PixelData, Is.EqualTo(new byte[] { 7, 7, 7, 8 }));
      Assert.That(first.Palette![21], Is.EqualTo(10));
      Assert.That(second.Palette![21], Is.EqualTo(20));
    });
    Assert.That(decoder.TryDecode(_Chunk(4, []), out _), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void OutputStartKeepsEarlierPixelsAndZeroSkipsAreAllowedLikeNaGameTool() {
    var decoder = _Decoder();
    _Palette(decoder, 10);
    Assert.That(decoder.TryDecode(_Video(0, 4, 4, [0, 0, 0, 0, 7, 7, 7, 7]), out _), Is.False);
    // Intra from pixel 2: two literals; pixels 0 and 1 keep the canvas.
    var started = _Video(0, 4, 2, [0, 0, 0, 0, 5, 6], start: 2);
    Assert.That(decoder.TryDecode(started, out _), Is.False);
    Assert.That(decoder.TryDecode(_Chunk(5, [0, 0]), out var first), Is.True);
    // A start at the end of the picture changes nothing.
    var nothing = _Video(2, 0, 0, [], start: 4);
    Assert.That(decoder.TryDecode(nothing, out _), Is.False);
    // A zero skip, a literal, then a skip past the end.
    Assert.That(decoder.TryDecode(_Video(2, 6, 1, [0, 0, 0xE0, 0xFB, 0, 9, 9]), out _), Is.False);
    Assert.That(decoder.TryDecode(_Chunk(5, [1, 0]), out var second), Is.True);
    Assert.Multiple(() => {
      Assert.That(first.PixelData, Is.EqualTo(new byte[] { 7, 7, 5, 6 }));
      Assert.That(second.PixelData, Is.EqualTo(new byte[] { 9, 7, 5, 6 }));
    });
    var outside = _Video(0, 0, 0, [], start: 5);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(outside, out _));
  }

  [Test]
  [Category("Unit")]
  public void InvalidCompressionAndUndocumentedModeAreRefused() {
    var decoder = _Decoder();
    _Palette(decoder, 10);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(_Video(0, 4, 4, [0]), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(_Video(1, 4, 4, [0xFF, 0, 0, 0, 0, 0]), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(_Video(4, 4, 4, [1, 0, 0, 0, 1, 0]), out _));
    Assert.That(Assert.Throws<NotSupportedException>(() => decoder.TryDecode(_Video(8, 0, 0, []), out _))!.Message,
      Does.Contain("8"));
  }

  private static MuxVideoDecoder _Decoder() => MuxVideoDecoder.Create(new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MUX "), Width = 2, Height = 2,
  });

  private static void _Palette(MuxVideoDecoder decoder, byte value) {
    var palette = new byte[768];
    palette[21] = value;
    Assert.That(decoder.TryDecode(_Chunk(0x70, palette), out _), Is.False);
  }

  private static CodedPacket _Video(byte mode, uint controlLength, uint colourLength, byte[] input, uint start = 0) {
    var payload = new byte[13 + input.Length];
    payload[0] = mode;
    BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(1), start);
    BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(5), controlLength);
    BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(9), colourLength);
    input.CopyTo(payload, 13);
    return _Chunk(0x6F, payload);
  }

  private static CodedPacket _Chunk(byte type, byte[] payload) {
    var chunk = new byte[6 + payload.Length];
    chunk[0] = type;
    BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(2), (uint)payload.Length);
    payload.CopyTo(chunk, 6);
    return new(0, chunk);
  }
}
