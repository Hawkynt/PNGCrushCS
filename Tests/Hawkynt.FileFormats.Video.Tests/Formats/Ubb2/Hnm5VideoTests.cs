using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Codecs;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ubb2;

[TestFixture]
public sealed class Hnm5VideoTests {

  private static Hnm5VideoDecoder _Decoder(int width = 4, int height = 2)
    => Hnm5VideoDecoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("hnm5"),
      Width = width, Height = height, BitsPerPixel = 8,
    });

  private static CodedPacket _Picture(params byte[] data)
    => new(0, data, ContainerPrivateData: new byte[] { 0, 73, 86, 0, 0 });

  private static CodedPacket _Palette(params byte[] data)
    => new(0, data, ContainerPrivateData: new byte[] { 0, 80, 76, 0, 0 });

  [Test]
  public void GivenPaletteChange_WhenCopyingPreviousPixels_ThenOldFrameRetainsItsPalette() {
    var decoder = _Decoder();
    Assert.That(decoder.TryDecode(_Palette(1, 1, 63, 0, 0, 255, 255), out _), Is.False);
    Assert.That(decoder.TryDecode(_Picture(0xe0, 2, 0xe0, 0, 3, 1, 0xe0, 1), out var first), Is.True);
    Assert.That(decoder.TryDecode(_Palette(1, 1, 0, 63, 0, 255, 255), out _), Is.False);
    Assert.That(decoder.TryDecode(_Picture(0xe0, 2, 0x20, 3, 0xe0, 1), out var second), Is.True);
    Assert.Multiple(() => {
      Assert.That(first.PixelData, Is.EqualTo(new byte[] { 1, 1, 1, 1, 1, 1, 1, 1 }));
      Assert.That(second.PixelData, Is.EqualTo(first.PixelData));
      Assert.That(first.Palette!.Skip(3).Take(3), Is.EqualTo(new byte[] { 252, 0, 0 }));
      Assert.That(second.Palette!.Skip(3).Take(3), Is.EqualTo(new byte[] { 0, 252, 0 }));
    });
  }

  [Test]
  public void GivenLiteralColumns_WhenDecoded_ThenRowsAreInRasterOrder() {
    var decoder = _Decoder();
    Assert.That(decoder.TryDecode(_Picture(0xe0, 2, 0x60, 1, 5, 0xa0, 1, 2, 6, 3, 7, 4, 8, 0xe0, 1), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
  }

  [Test]
  public void GivenPreviousFrame_WhenCopyingMirroredColumns_ThenTransformIsApplied() {
    var decoder = _Decoder();
    Assert.That(decoder.TryDecode(_Picture(0xe0, 2, 0xa0, 2, 1, 5, 2, 6, 3, 7, 4, 8, 0xe0, 1), out _), Is.True);
    Assert.That(decoder.TryDecode(_Picture(0xe0, 2, 0x23, 3, 128, 0xe0, 1), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 4, 3, 2, 1, 8, 7, 6, 5 }));
  }

  [TestCase(new byte[] { 0xe0 })]
  [TestCase(new byte[] { 0xe0, 48 })]
  [TestCase(new byte[] { 0xe0, 2, 0xe0, 0, 4, 1, 0xe0, 1 })]
  [TestCase(new byte[] { 0xe0, 2, 1, 0, 0, 0xe0, 1 })]
  public void GivenMalformedPicture_WhenDecoded_ThenRefused(byte[] data)
    => Assert.Throws<InvalidDataException>(() => _Decoder().TryDecode(_Picture(data), out _));

  [Test]
  public void GivenMuxedBlackClip_WhenDecodedViaRegistry_ThenBothPicturesAreExposed() {
    var frames = VideoFormatRegistry.DecodeFrames(Ubb2ContainerTests.BlackClip()).ToArray();
    Assert.That(frames, Has.Length.EqualTo(2));
    Assert.That(frames.All(f => f.Image.PixelData.All(p => p == 0)), Is.True);
  }
}
