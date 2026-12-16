using System;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class MxpegVideoCodecTests {

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MXPG"), CodecId = "mxpeg",
    Width = width, Height = height, TimeBase = new Rational(1, 25),
  };

  private static RawImage _Picture(int width, int height, bool changed = false) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        pixels.AsSpan((y * width + x) * 3, 3).Fill(changed && x < 16 ? (byte)192 : (byte)64);
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  [TestCase(1, 1)]
  [TestCase(33, 17)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void GivenAnIntraPicture_WhenDecoded_ThenDimensionsAndGreyArePreserved(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = MxpegVideoEncoder.Create(stream);
    var decoder = MxpegVideoDecoder.Create(stream);
    Assert.That(encoder.TryEncode(_Picture(width, height), 0, out var key), Is.True);
    Assert.That(key.IsKeyFrame, Is.True);
    Assert.That(decoder.TryDecode(key, out var picture), Is.True);
    Assert.That(picture.Width, Is.EqualTo(width));
    Assert.That(picture.Height, Is.EqualTo(height));
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    Assert.That(picture.ColorInfo?.Range, Is.EqualTo(RawColorRange.Full));
    Assert.That(picture.PixelData.Length, Is.EqualTo(width * height + 2 * ((width + 1) / 2) * ((height + 1) / 2)));
    Assert.That(picture.ToRgb24().All(value => value is >= 61 and <= 67), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenAReference_WhenOnlyOneTileColumnChanges_ThenTheOtherTilesAndRepeatArePreserved() {
    var stream = _Stream(33, 17);
    var encoder = MxpegVideoEncoder.Create(stream);
    var decoder = MxpegVideoDecoder.Create(stream);
    encoder.TryEncode(_Picture(33, 17), 0, out var key);
    encoder.TryEncode(_Picture(33, 17, true), 1, out var delta);
    encoder.TryEncode(_Picture(33, 17, true), 2, out var repeat);
    Assert.That(delta.IsKeyFrame, Is.False);
    Assert.That(repeat.IsKeyFrame, Is.False);
    Assert.That(delta.Data.Length, Is.LessThan(key.Data.Length));
    Assert.That(MxpegVideoDecoder.Create(stream).TryDecode(delta, out _), Is.False);
    Assert.That(decoder.TryDecode(key, out var before), Is.True);
    Assert.That(decoder.TryDecode(delta, out var after), Is.True);
    var a = after.ToRgb24();
    Assert.That(a[0], Is.InRange(189, 195));
    Assert.That(a[32 * 3], Is.EqualTo(before.ToRgb24()[32 * 3]));
    Assert.That(decoder.TryDecode(repeat, out var repeated), Is.True);
    Assert.That(repeated.ToRgb24(), Is.EqualTo(a));
  }

  [Test]
  [Category("Unit")]
  public void GivenAReference_WhenTruncatedPacketArrives_ThenReferenceSurvives() {
    var stream = _Stream(32, 16);
    var encoder = MxpegVideoEncoder.Create(stream);
    var decoder = MxpegVideoDecoder.Create(stream);
    encoder.TryEncode(_Picture(32, 16), 0, out var key);
    Assert.That(decoder.TryDecode(key, out var before), Is.True);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, new byte[] { 255, 216, 255, 254, 0, 20, 77 }), out _));
    Assert.That(decoder.TryDecode(new CodedPacket(0, Array.Empty<byte>()), out var repeated), Is.True);
    Assert.That(repeated.ToRgb24(), Is.EqualTo(before.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void GivenACompletePictureOfAnotherSize_WhenDecoded_ThenGeometryChanges() {
    var stream = _Stream(16, 16);
    var decoder = MxpegVideoDecoder.Create(stream);
    MxpegVideoEncoder.Create(stream).TryEncode(_Picture(16, 16), 0, out var first);
    MxpegVideoEncoder.Create(_Stream(17, 19)).TryEncode(_Picture(17, 19), 1, out var second);
    Assert.That(decoder.TryDecode(first, out _), Is.True);
    Assert.That(decoder.TryDecode(second, out var resized), Is.True);
    Assert.That(resized.Width, Is.EqualTo(17));
    Assert.That(resized.Height, Is.EqualTo(19));
  }
}
