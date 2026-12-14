using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class CreatureShockAvsVideoDecoderTests {
  internal static MediaStreamInfo Stream => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("avs "),
    Width = 318, Height = 198, BitsPerPixel = 8, FrameRate = new(15, 1), TimeBase = new(1, 15),
  };

  internal static byte[] Block(byte subtype, byte type, byte[] payload) {
    var result = new byte[4 + payload.Length];
    result[0] = subtype;
    result[1] = type;
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2), (ushort)result.Length);
    payload.CopyTo(result, 4);
    return result;
  }

  internal static byte[] Intra() {
    var data = new byte[2304 + 6996];
    for (var i = 0; i < 9; ++i)
      data[i] = (byte)(i % 2);
    return Block(0, 3, [0, 0, 2, 0, 0, 0, 0, 63, 16, 1])
      .Concat(Block(0, 1, data)).ToArray();
  }

  [Test]
  public void GivenIntraDictionaryWhenDecodedThenVectorsAndPaletteAreExpanded() {
    var decoder = CreatureShockAvsVideoDecoder.Create(Stream);
    Assert.That(decoder.TryDecode(new(0, Intra()), out var frame), Is.True);
    Assert.That(frame.PixelData.Take(6), Is.EqualTo(new byte[] { 0, 1, 0, 0, 1, 0 }));
    Assert.That(frame.Palette!.Skip(3).Take(3), Is.EqualTo(new byte[] { 255, 65, 4 }));
    Assert.That(frame.Width, Is.EqualTo(318));
    Assert.That(frame.Height, Is.EqualTo(198));
    Assert.That(VideoFormatRegistry.CanDecode(Stream), Is.True);
  }

  [TestCase(1, 3, 3)]
  [TestCase(2, 2, 2)]
  [TestCase(3, 2, 3)]
  public void GivenPredictionWhenRowPaddedMapChangesVectorsThenOtherPixelsPersist(int subtype, int width, int height) {
    var decoder = CreatureShockAvsVideoDecoder.Create(Stream);
    Assert.That(decoder.TryDecode(new(0, Intra()), out var before), Is.True);
    var dictionary = 256 * width * height;
    var rowBytes = (318 / width + 7) / 8;
    var map = rowBytes * (198 / height);
    var data = new byte[dictionary + map + 2];
    Array.Fill(data, (byte)7, 0, width * height);
    data[dictionary] = 0x80;
    data[dictionary + rowBytes] = 0x80;
    var packet = Block((byte)subtype, 1, data);
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData[0], Is.EqualTo(7));
    Assert.That(frame.PixelData[318 * height], Is.EqualTo(7));
    Assert.That(frame.PixelData[width], Is.EqualTo(before.PixelData[width]));
    Assert.That(before.PixelData[0], Is.Zero);
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out var repeated), Is.True);
    Assert.That(repeated.PixelData, Is.EqualTo(frame.PixelData));
  }

  [Test]
  public void GivenPartialPaletteWhenPredictedPictureIsUnchangedThenPreviousFrameKeepsItsPalette() {
    var decoder = CreatureShockAvsVideoDecoder.Create(Stream);
    decoder.TryDecode(new(0, Intra()), out var before);
    var update = Block(0, 3, [1, 0, 1, 0, 0, 63, 0]);
    var unchanged = Block(1, 1, new byte[2304 + 14 * 66]);
    decoder.TryDecode(new(0, update.Concat(unchanged).ToArray()), out var after);
    Assert.That(after.PixelData, Is.EqualTo(before.PixelData));
    Assert.That(after.Palette!.Skip(3).Take(3), Is.EqualTo(new byte[] { 0, 255, 0 }));
    Assert.That(before.Palette!.Skip(3).Take(3), Is.EqualTo(new byte[] { 255, 65, 4 }));
  }

  [Test]
  public void GivenTruncatedPacketWhenDecodedThenPreviousPictureIsNotModified() {
    var decoder = CreatureShockAvsVideoDecoder.Create(Stream);
    decoder.TryDecode(new(0, Intra()), out var before);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Block(1, 1, new byte[2304 + 14 * 66 - 1])), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Block(0, 3, [255, 0, 2, 0, 0, 0, 0, 0, 0, 0])), out _));
    decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out var after);
    Assert.That(after.PixelData, Is.EqualTo(before.PixelData));
    Assert.That(after.Palette, Is.EqualTo(before.Palette));
  }

  [Test]
  public void GivenUnsupportedSubtypeWhenDecodedThenItIsRefused() {
    var decoder = CreatureShockAvsVideoDecoder.Create(Stream);
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, Block(4, 1, [])), out _));
  }
}
