using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class C93VideoTests {
  private static MediaStreamInfo _Stream() => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("C93 "),
    Width = 320, Height = 192, BitsPerPixel = 8,
  };

  private static byte[] _Packet(byte first, byte[] payload, byte flags = 0) {
    var bytes = new List<byte> { flags, (byte)(first | 0xE0) };
    bytes.AddRange(payload);
    bytes.AddRange(Enumerable.Repeat((byte)0xEE, 479));
    return bytes.ToArray();
  }

  [TestCase(8, 2, 10)]
  [TestCase(10, 2, 16)]
  [TestCase(11, 3, 24)]
  [TestCase(13, 4, 32)]
  [TestCase(15, 5, 64)]
  public void PatternAndLiteralBlocks(int opcode, int expected, int size) {
    var payload = new byte[size];
    switch (opcode) {
      case 8: payload[0] = 2; break;
      case 10: for (var i = 0; i < size; i += 4) payload[i] = 2; break;
      case 11: for (var i = 0; i < size; i += 6) { payload[i] = 3; payload[i + 3] = 3; } break;
      case 13: for (var i = 0; i < size; i += 8) payload[i] = 4; break;
      case 15: Array.Fill(payload, (byte)5); break;
    }
    var decoder = C93VideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Packet((byte)opcode, payload, 2)), out var frame), Is.True);
    for (var y = 0; y < 8; ++y)
      Assert.That(frame.PixelData.AsSpan(y * 320, 8).ToArray(), Is.All.EqualTo((byte)expected));
  }

  [Test]
  public void AlternatingBuffersAndPreviousCopies() {
    var decoder = C93VideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, _Packet(15, Enumerable.Repeat((byte)7, 64).ToArray(), 2)), out var first);
    decoder.TryDecode(new(0, _Packet(15, Enumerable.Repeat((byte)8, 64).ToArray())), out var second);
    Assert.That(second.PixelData[0], Is.EqualTo(8));
    decoder.TryDecode(new(0, _Packet(14, [])), out var third);
    Assert.That(third.PixelData[0], Is.EqualTo(7));
    Assert.That(first.PixelData[0], Is.EqualTo(7));
    decoder.TryDecode(new(0, _Packet(2, [0, 0])), out var fourth);
    Assert.That(fourth.PixelData[0], Is.EqualTo(7));
  }

  [Test]
  public void QuadrantCopiesUsePreviousOrCurrentPicture() {
    var decoder = C93VideoDecoder.Create(_Stream());
    var first = new List<byte> { 2, 0x7F };
    first.AddRange(Enumerable.Repeat((byte)9, 64));
    first.AddRange(new byte[8]);
    first.AddRange(Enumerable.Repeat((byte)0xEE, 479));
    decoder.TryDecode(new(0, first.ToArray()), out var frame);
    Assert.That(frame.PixelData[8], Is.EqualTo(9));
    decoder.TryDecode(new(0, _Packet(6, new byte[8])), out frame);
    Assert.That(frame.PixelData[7 + 7 * 320], Is.EqualTo(9));
  }

  [Test]
  public void TruncatedAndUnknownPacketsAreRefused() {
    var decoder = C93VideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 2, 0xFF }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 2, 0x00 }), out _));
  }

  [Test]
  public void PaletteRetentionRepeatAndFailedPacketDoNotAdvanceReferences() {
    var decoder = C93VideoDecoder.Create(_Stream());
    var first = _Packet(15, Enumerable.Repeat((byte)1, 64).ToArray(), 3);
    var palette = new byte[768];
    palette[3] = 123;
    decoder.TryDecode(new(0, first.Concat(palette).ToArray()), out var frame);
    Assert.That(frame.ToRgb24()[0], Is.EqualTo(123));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0, 0 }), out _));
    decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out var repeated);
    Assert.That(repeated.ToRgb24(), Is.EqualTo(frame.ToRgb24()));
    decoder.TryDecode(new(0, _Packet(2, [0, 0])), out var copied);
    Assert.That(copied.ToRgb24()[0], Is.EqualTo(123));
  }

  [Test]
  public void CopiesWrapOnTheSameSourceRow() {
    var decoder = C93VideoDecoder.Create(_Stream());
    var bytes = new List<byte> { 2 };
    for (var pair = 0; pair < 480; ++pair) {
      bytes.Add(0xFF);
      for (var block = 0; block < 2; ++block)
        for (var j = 0; j < 8; ++j)
          for (var x = 0; x < 8; ++x)
            bytes.Add((byte)(((pair * 2 + block) % 40) * 8 + x == 319 ? 9 : 1));
    }
    decoder.TryDecode(new(0, bytes.ToArray()), out _);
    decoder.TryDecode(new(0, _Packet(2, [0x3F, 0x01])), out var frame);
    Assert.That(frame.PixelData.AsSpan(0, 8).ToArray(), Is.EqualTo(new byte[] { 9, 1, 1, 1, 1, 1, 1, 1 }));
  }

  [Test]
  public void WriterPreservesRgbAndPaletteChanges() {
    var stream = _Stream();
    var encoder = C93VideoEncoder.Create(stream);
    var decoder = C93VideoDecoder.Create(stream);
    var pixels = new byte[320 * 192 * 3];
    for (var pass = 0; pass < 2; ++pass) {
      for (var i = 0; i < pixels.Length; i += 3) { pixels[i] = (byte)(i % 251); pixels[i + 1] = (byte)pass; }
      var image = new RawImage { Width = 320, Height = 192, Format = PixelFormat.Rgb24, PixelData = pixels };
      Assert.That(encoder.TryEncode(image, pass, out var packet), Is.True);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.ToRgb24(), Is.EqualTo(pixels));
    }
  }

  private static RawImage _Indexed(byte[] pixels) {
    var palette = new byte[768];
    for (var i = 0; i < palette.Length; ++i)
      palette[i] = (byte)(i * 7);
    return new() { Width = 320, Height = 192, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = 256 };
  }

  private static byte[] _Noise(int seed) {
    var pixels = new byte[320 * 192];
    new Random(seed).NextBytes(pixels);
    return pixels;
  }

  /// <summary>A noise picture whose top left tile is drawn by the given rule.</summary>
  private static byte[] _WithTile(byte[] pixels, Func<int, int, int> colour) {
    var result = (byte[])pixels.Clone();
    for (var y = 0; y < 8; ++y)
      for (var x = 0; x < 8; ++x)
        result[y * 320 + x] = (byte)colour(x, y);
    return result;
  }

  private static IEnumerable<TestCaseData> _Tiles() {
    byte[] noise = _Noise(1), other = _Noise(2);
    yield return new TestCaseData(new[] { noise, other, noise }, 0xE, 1).SetName("{m}(the picture before the last)");
    yield return new TestCaseData(new[] { noise, _WithTile(noise, (x, y) => noise[(y + 50) * 320 + x + 33]) }, 0x2, 3).SetName("{m}(moved from the last picture)");
    yield return new TestCaseData(new[] { noise, _WithTile(noise, (x, y) => noise[(y + 90 - (x & 4)) * 320 + x + 33]) }, 0x6, 9).SetName("{m}(quarters of the last picture)");
    yield return new TestCaseData(new[] { _WithTile(noise, static (x, y) => x * y % 3 == 0 ? 9 : 200) }, 0x8, 11).SetName("{m}(two colours)");
    yield return new TestCaseData(new[] { _WithTile(noise, static (x, y) => (x & y & 1) + (x >> 2) * 2 + (y >> 2) * 4) }, 0xA, 17).SetName("{m}(two colours a quarter)");
    yield return new TestCaseData(new[] { _WithTile(noise, static (x, y) => ((x ^ y) & 1) == 0 ? 3 * (y >> 1 & 1) : 1 + (x >> 1 & 1)) }, 0xB, 25).SetName("{m}(grouped colours)");
    yield return new TestCaseData(new[] { _WithTile(noise, static (x, y) => (x * 3 + y * y) & 3) }, 0xD, 33).SetName("{m}(four colours a quarter)");
    yield return new TestCaseData(new[] { noise }, 0xF, 65).SetName("{m}(anything)");
  }

  /// <summary>The first tile of the last picture gets the cheapest coding that is exact, and its data is that long.</summary>
  [TestCaseSource(nameof(_Tiles))]
  public void EveryTileTakesTheCheapestExactCoding(byte[][] pictures, int mode, int length) {
    var encoder = C93VideoEncoder.Create(_Stream());
    var decoder = C93VideoDecoder.Create(_Stream());
    var data = Array.Empty<byte>();
    foreach (var picture in pictures) {
      Assert.That(encoder.TryEncode(_Indexed(picture), 0, out var packet), Is.True);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.PixelData.AsSpan().SequenceEqual(picture), Is.True);
      data = packet.Data.ToArray();
    }
    Assert.That(data[1] & 15, Is.EqualTo(mode));
    if (pictures.Length == 1)
      Assert.That(data.AsSpan(1 + length, 64).SequenceEqual(_Tile(pictures[0], 8)), Is.True, "the next tile's 64 pixels follow");
  }

  private static byte[] _Tile(byte[] pixels, int x) => [.. Enumerable.Range(0, 8).SelectMany(y => pixels.AsSpan(y * 320 + x, 8).ToArray())];

  [Test]
  public void ATileRepeatedFurtherDownIsCopiedFromTheSamePicture() {
    var pixels = _Noise(3);
    for (var y = 0; y < 8; ++y)
      pixels.AsSpan(y * 320, 8).CopyTo(pixels.AsSpan((y + 8) * 320, 8));
    var encoder = C93VideoEncoder.Create(_Stream());
    Assert.That(encoder.TryEncode(_Indexed(pixels), 0, out var packet), Is.True);
    Assert.That(packet.Data.Span[1 + 20 * 129] & 15, Is.EqualTo(7));
    Assert.That(C93VideoDecoder.Create(_Stream()).TryDecode(packet, out var decoded) && decoded.PixelData.AsSpan().SequenceEqual(pixels), Is.True);
  }

  [Test]
  public void OnlyTheFirstPictureIsAKeyAndOnlyANewPaletteIsStored() {
    var encoder = C93VideoEncoder.Create(_Stream());
    Assert.That(encoder.TryEncode(_Indexed(_Noise(4)), 0, out var first), Is.True);
    Assert.That(encoder.TryEncode(_Indexed(_Noise(4)), 1, out var second), Is.True);
    Assert.That((first.IsKeyFrame, first.Data.Span[0], first.Data.Length), Is.EqualTo((true, (byte)3, 1 + 480 * 129 + 768)));
    Assert.That((second.IsKeyFrame, second.Data.Span[0], second.Data.Length), Is.EqualTo((false, (byte)0, 1 + 480 * 5)));
  }

  /// <summary>A palette stands after the coded pictures as the film delimits them, not after their last tile.</summary>
  [Test]
  public void BytesLeftOverBehindTheTilesAreNotThePalette() {
    var palette = new byte[768];
    palette[6] = 77;
    byte[] packet = [.. _Packet(15, [.. Enumerable.Repeat((byte)2, 64)], 3), 1, 2, 3, .. palette];
    Assert.That(C93VideoDecoder.Create(_Stream()).TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.ToRgb24()[0], Is.EqualTo(77));
  }
}
