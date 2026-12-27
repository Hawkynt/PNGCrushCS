using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.Hnm;

[TestFixture]
public sealed class HnmVideoCodecTests {

  private static IVideoFrameDecoder _Decoder(string tag, byte[] palette)
    => VideoFormatRegistry.CreateDecoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
      Width = 320, Height = 200, BitsPerPixel = 8, CodecPrivateData = palette,
    });

  [Test]
  [Category("Unit")]
  public void Hnm0RawTransparencyAndRleRetainThePreviousCanvas() {
    var decoder = _Decoder("hnm0", [1, 2, 1, 2, 3, 5, 6, 7, 255]);
    Assert.That(decoder.TryDecode(new(0, new byte[] { 3, 0, 1, 0xFE, 1, 0, 0, 0, 1, 2, 1 }), out var first), Is.True);
    Assert.That(first.PixelData[..5], Is.EqualTo(new byte[] { 0, 1, 2, 1, 0 }));
    Assert.That(first.Palette![3..9], Is.EqualTo(new byte[] { 4, 8, 12, 20, 24, 28 }));
    Assert.That(decoder.TryDecode(new(0, new byte[] { 3, 0, 1, 0xFF, 1, 0, 0, 0, 0, 1, 0 }), out var second), Is.True);
    Assert.That(second.PixelData[..5], Is.EqualTo(new byte[] { 0, 1, 1, 1, 0 }));
    Assert.That(decoder.TryDecode(new(0, new byte[] { 3, 0x80, 1, 0xFE, 1, 0, 0, 0, 0xFE, 2 }), out var third), Is.True);
    Assert.That(third.PixelData[..5], Is.EqualTo(new byte[] { 0, 2, 2, 2, 0 }));
    Assert.That(first.PixelData[..5], Is.EqualTo(new byte[] { 0, 1, 2, 1, 0 }));
  }

  [TestCase("hnm0", new byte[] { 1, 2, 63, 32, 16, 0, 0, 0, 255 }, new byte[] { 3, 0, 1, 0xFE, 1, 0, 0, 0, 1, 2, 1 })]
  [TestCase("hnm1", new byte[] { 1, 2, 63, 32, 16, 0, 0, 0, 255, 255 }, new byte[] { 2, 0, 1, 0xFE, 1, 0, 1, 0, 2, 2 })]
  [Category("Unit")]
  public void SixBitPaletteLevelsAreWidenedByBitReplication(string tag, byte[] palette, byte[] picture) {
    var decoder = _Decoder(tag, palette);
    Assert.That(decoder.TryDecode(new(0, picture), out var frame), Is.True);
    Assert.That(frame.Palette![3..9], Is.EqualTo(new byte[] { 255, 130, 65, 0, 0, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void Hnm0AuxiliaryLzUsesInterleavedBitsAndCoordinates() {
    var decoder = _Decoder("hnm0", [255]);
    // Six literal bytes: x=2, y=1, indices 7,8; then explicit long end marker.
    byte[] packet = [2, 2, 1, 0xFE, 0, 0, 0, 0, 0, 0, 0xBF, 0, 2, 0, 1, 0, 7, 8, 0, 0, 0];
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData[322..324], Is.EqualTo(new byte[] { 7, 8 }));
  }

  [Test]
  [Category("Unit")]
  public void Hnm1PaletteOnlyAndRawRleFramesComposeAndDoNotMutateEarlierPictures() {
    var decoder = _Decoder("hnm1", [2, 1, 1, 2, 3, 255, 255]);
    byte[] raw = [2, 0, 1, 0xFE, 1, 0, 1, 0, 2, 2];
    Assert.That(decoder.TryDecode(new(0, raw), out var first), Is.True);
    byte[] palette = [(byte)'p', (byte)'l', 11, 0, 2, 1, 4, 5, 6, 255, 255];
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty, ContainerPrivateData: palette), out var changed), Is.True);
    Assert.Multiple(() => {
      Assert.That(changed.PixelData, Is.EqualTo(first.PixelData));
      Assert.That(changed.Palette![6..9], Is.EqualTo(new byte[] { 16, 20, 24 }));
      Assert.That(first.Palette![6..9], Is.EqualTo(new byte[] { 4, 8, 12 }));
    });
    byte[] rle = [2, 0x80, 1, 0xFF, 1, 0, 1, 0, 1, 0, 9];
    Assert.That(decoder.TryDecode(new(0, rle), out var last), Is.True);
    Assert.That(last.PixelData[321..323], Is.EqualTo(new byte[] { 2, 9 }));
  }

  [Test]
  [Category("Unit")]
  public void Hnm1HsqDirectCopyAndOverlappingBackreference() {
    var decoder = _Decoder("hnm1", [255, 255]);
    // Literal 19, distance-one short copy of 3 pixels, end marker.
    byte[] body = [0x51, 0, 19, 255, 0, 0, 0];
    var hsq = new byte[6 + body.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(hsq, 4);
    BinaryPrimitives.WriteUInt16LittleEndian(hsq.AsSpan(3), (ushort)hsq.Length);
    hsq[5] = unchecked((byte)(171 - hsq.Take(5).Sum(x => x)));
    body.CopyTo(hsq, 6);
    byte[] packet = [4, 6, 1, 0xFF, .. hsq];
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData[..5], Is.EqualTo(new byte[] { 19, 19, 19, 19, 0 }));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, packet[..^1]), out _));
  }

  [TestCase(0, 0x80)]
  [TestCase(0x80, 0xC0)]
  [Category("Unit")]
  public void Hnm1SplitRasterControlOrdersProduceTwoRepeatedPixels(int flags, int highByte) {
    var decoder = _Decoder("hnm1", [255, 255]);
    // One literal sample, two raster pixels; short-first 10 or long-first 110.
    byte[] block = [2, 0, 1, 0, (byte)(flags | 4), 0, 27, 0, (byte)highByte];
    block[5] = unchecked((byte)(173 - block.Take(5).Sum(x => x)));
    byte[] packet = [2, 6, 1, 0xFE, .. block];
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData[..3], Is.EqualTo(new byte[] { 27, 27, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void Hnm1UndocumentedChecksumIsRefusedByName() {
    var decoder = _Decoder("hnm1", [255, 255]);
    byte[] packet = [1, 6, 1, 0xFE, 1, 0, 0, 0, 0, 171];
    Assert.That(Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, packet), out _))!.Message, Does.Contain("172"));
  }
}
