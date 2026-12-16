using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
[Category("Unit")]
public sealed class ArbcVideoDecoderTests {
  [TestCase(1, 4)]
  [TestCase(2, 16)]
  [TestCase(4, 64)]
  [TestCase(8, 256)]
  [TestCase(16, 1024)]
  public void EachResolutionPaintsBottomLeftSubcellAndClips(int flag, int size) {
    var width = size / 4 + 1;
    var decoder = ArbcVideoDecoder.Create(_Stream(width, width));
    Assert.That(decoder.TryDecode(new(0, _Packet((byte)flag, 0x8000)), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgb24));
    var expected = new byte[width * width * 3];
    for (var y = 1; y < width; ++y)
    for (var x = 0; x < width - 1; ++x) {
      var i = (y * width + x) * 3;
      expected[i] = 17;
      expected[i + 1] = 34;
      expected[i + 2] = 51;
    }
    Assert.That(frame.PixelData, Is.EqualTo(expected));
  }

  [Test]
  public void DeltaAndRepeatPreserveReferenceAndReturnedPictures() {
    var decoder = ArbcVideoDecoder.Create(_Stream(4, 4));
    Assert.That(decoder.TryDecode(new(0, _Packet(1, 0xffff)), out var first), Is.True);
    Assert.That(decoder.TryDecode(new(0, new byte[10]), out _), Is.False);
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    var delta = _Packet(1, 0x0001);
    delta[10] = 99;
    Assert.That(decoder.TryDecode(new(0, delta), out var second), Is.True);
    var expected = first.PixelData.ToArray();
    expected[9] = 99;
    Assert.That(second.PixelData, Is.EqualTo(expected));
    Assert.That(first.PixelData[9], Is.EqualTo(17));
  }

  [Test]
  public void TruncatedPacketDoesNotChangeReference() {
    var decoder = ArbcVideoDecoder.Create(_Stream(4, 4));
    decoder.TryDecode(new(0, _Packet(1, 0xffff)), out var first);
    var bad = _Packet(1, 0xffff);
    bad[8] = 2;
    bad[10] = 99;
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, bad.Concat(new byte[6]).ToArray()), out _));
    Assert.That(decoder.TryDecode(new(0, _Packet(1, 0)), out var after), Is.True);
    Assert.That(after.PixelData, Is.EqualTo(first.PixelData));
  }

  [Test]
  public void MultipleResolutionsApplyCoarseBeforeFine() {
    var decoder = ArbcVideoDecoder.Create(_Stream(5, 5));
    byte[] packet = [0,0,0,0,0,0,0,0,2,0, 17,0,34,0,51,0,3,
      1,0,0,0,255,255, 1,0,0,0,255,255,
      99,0,34,0,51,0,1,1,0,0,0,0,128];
    Assert.That(decoder.TryDecode(new(0, packet), out var image), Is.True);
    Assert.That(image.PixelData[0], Is.EqualTo(17));
    Assert.That(image.PixelData[60], Is.EqualTo(99));
    Assert.That(image.PixelData[63], Is.EqualTo(17));
  }

  [Test]
  public void LargeImageCanUseCoarseTiles() {
    var decoder = ArbcVideoDecoder.Create(_Stream(1920, 1080));
    Assert.That(decoder.TryDecode(new(0, _Packet(16, 0xffff)), out var image), Is.True);
    Assert.That(image.PixelData.Length, Is.EqualTo(1920 * 1080 * 3));
    Assert.That(image.PixelData[(1079 * 1920 + 1023) * 3], Is.EqualTo(17));
    Assert.That(image.PixelData[(1079 * 1920 + 1024) * 3], Is.Zero);
  }

  [Test]
  public void RegistryRecognizesLowercaseFourCc() {
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream(1, 1)), Is.InstanceOf<ArbcVideoDecoder>());
  }

  private static byte[] _Packet(byte flag, ushort mask) =>
    [0,0,0,0,0,0,0,0,1,0,17,0,34,0,51,0,flag,1,0,0,0,(byte)mask,(byte)(mask >> 8)];

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("arbc"),
    Width = width, Height = height, BitsPerPixel = 24,
  };
}
