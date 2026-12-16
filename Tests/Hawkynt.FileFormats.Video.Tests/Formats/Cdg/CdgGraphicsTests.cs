using System;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Cdg;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Cdg;

[TestFixture]
public sealed class CdgGraphicsTests {

  private static MediaStreamInfo _Stream() => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("CDG "),
    Width = 300, Height = 216, FrameRate = new(25, 1), TimeBase = new(1, 25),
  };

  private static CodedPacket _Command(byte instruction, params byte[] operands) {
    var data = new byte[24];
    data[0] = 9;
    data[1] = instruction;
    operands.CopyTo(data, 4);
    return new(0, data);
  }

  private static byte[] _Pixel(RawImage image, int x, int y)
    => image.ToRgba32().AsSpan((y * 300 + x) * 4, 4).ToArray();

  [Test]
  public void CommandsPreservePaletteAndCanvasAcrossPackets() {
    var decoder = CdgVideoDecoder.Create(_Stream());
    var palette = new byte[16];
    palette[2] = 60; // red
    palette[6] = 3;
    palette[7] = 48; // green
    Assert.That(decoder.TryDecode(_Command(30, palette), out _), Is.True);
    Assert.That(decoder.TryDecode(_Command(1, 0), out var black), Is.True);
    Assert.That(decoder.TryDecode(_Command(6, 1, 1, 2, 49), out var red), Is.True);
    Assert.That(_Pixel(red, 294, 24), Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
    Assert.That(decoder.TryDecode(_Command(38, 2, 2, 2, 49), out var green), Is.True);
    Assert.That(_Pixel(green, 294, 24), Is.EqualTo(new byte[] { 0, 255, 0, 255 }));
    Assert.That(decoder.TryDecode(_Command(24, 0, 16, 0), out var wrapped), Is.True);
    Assert.That(_Pixel(wrapped, 0, 24), Is.EqualTo(new byte[] { 0, 255, 0, 255 }));
    Assert.That(decoder.TryDecode(_Command(20, 1, 16, 0), out var filled), Is.True);
    Assert.That(_Pixel(filled, 0, 24), Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
    Assert.That(_Pixel(black, 294, 24), Is.EqualTo(new byte[] { 0, 0, 0, 255 }));
    Assert.That(decoder.TryDecode(new(0, new byte[24]), out _), Is.False);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(_Command(6, 0, 0, 31, 63), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[23]), out _));
  }

  [Test]
  public void BorderTransparencyAndHighPaletteUseTheirOwnState() {
    var decoder = CdgVideoDecoder.Create(_Stream());
    var alpha = new byte[16];
    alpha[9] = 63;
    decoder.TryDecode(_Command(28, alpha), out _);
    var palette = new byte[16];
    palette[3] = 15; // blue at index nine
    decoder.TryDecode(_Command(31, palette), out _);
    decoder.TryDecode(_Command(2, 9), out var border);
    Assert.That(_Pixel(border, 0, 0), Is.EqualTo(new byte[] { 0, 0, 255, 3 }));
    Assert.That(_Pixel(border, 6, 12), Is.EqualTo(new byte[] { 0, 0, 0, 0 }));
  }

  [Test]
  public void EncodedMulticolourTileReconstructsAtLastCommand() {
    var pixels = new byte[300 * 216 * 3];
    for (var y = 12; y < 24; ++y)
      for (var x = 6; x < 12; ++x)
        pixels[(y * 300 + x) * 3 + (x % 3)] = 255;
    var picture = new RawImage { Width = 300, Height = 216, Format = PixelFormat.Rgb24, PixelData = pixels };
    var encoder = CdgVideoEncoder.Create(_Stream());
    Assert.That(encoder.TryEncode(picture, 0, out var first), Is.True);
    var packets = new[] { first }.Concat(encoder.Flush()).ToArray();
    Assert.That(packets.Length, Is.GreaterThan(3));
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(Enumerable.Range(0, packets.Length).Select(i => (long?)i)));
    var bytes = VideoIO.Mux<CdgWriter>([encoder.DescribeStream()], packets);
    var decoded = VideoFormatRegistry.DecodeFrames(bytes).Last().Image.ToRgb24();
    Assert.That(decoded, Is.EqualTo(pixels));
  }
}
