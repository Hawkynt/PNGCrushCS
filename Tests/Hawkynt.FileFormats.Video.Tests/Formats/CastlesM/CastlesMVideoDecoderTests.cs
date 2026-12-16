using System;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.CastlesM;

[TestFixture]
[Category("Unit")]
public sealed class CastlesMVideoDecoderTests {

  private static MediaStreamInfo _Stream(int width = 4, int height = 2) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("BYON"), CodecId = "byon-m",
    Width = width, Height = height, BitsPerPixel = 6,
  };

  [Test]
  public void DecoderIsRegisteredForTheTextCodecId() {
    var stream = _Stream();
    Assert.Multiple(() => {
      Assert.That(CastlesMVideoDecoder.Accepts(stream), Is.True);
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
      Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<CastlesMVideoDecoder>());
    });
  }

  [Test]
  public void LiteralAndFillOpcodesProduceRasterOrderedGray8Tiles() {
    var decoder = CastlesMVideoDecoder.Create(_Stream());
    var packet = new CodedPacket(0, new byte[] { 0, 1, 2, 63, 0x40 }, IsKeyFrame: true);

    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Gray8));
      Assert.That(frame.Width, Is.EqualTo(4));
      Assert.That(frame.Height, Is.EqualTo(2));
      Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 255, 251, 255, 255, 247, 0, 255, 255 }));
    });
  }

  [Test]
  public void TilesAreTraversedLeftToRightThenTopToBottom() {
    var decoder = CastlesMVideoDecoder.Create(_Stream(4, 4));
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0x40, 0x55, 0x6a, 0x7f }), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] {
      255, 255, 170, 170,
      255, 255, 170, 170,
      85, 85, 0, 0,
      85, 85, 0, 0,
    }));
  }

  [Test]
  public void SkipCannotAdvanceBeyondThePreviousPicture() {
    var decoder = CastlesMVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, new byte[] { 0x40, 0x40 }), out _);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0x83 }), out _));
  }

  [Test]
  public void PositiveSkipCarriesTheSameTileFromThePreviousPicture() {
    var decoder = CastlesMVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, new byte[] { 0x40, 0x7f }), out _);

    Assert.That(decoder.TryDecode(new(0, new byte[] { 0x81, 0x7f }), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 255, 255, 0, 0, 255, 255, 0, 0 }));
  }

  [Test]
  public void FirstFrameCannotSkipAndMalformedFramesDoNotReplaceTheReferencePicture() {
    var first = CastlesMVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => first.TryDecode(new(0, new byte[] { 0x81, 0x7f }), out _));

    var decoder = CastlesMVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, new byte[] { 0x40, 0x7f }), out _);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0x81 }), out _));
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0x81, 0x40 }), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 255, 255, 255, 255, 255, 255, 255, 255 }));
  }

  [TestCase(new byte[] { 0, 1, 2 })]
  [TestCase(new byte[] { 0, 1, 2, 64 })]
  [TestCase(new byte[] { 0x81, 0x40 })]
  [TestCase(new byte[] { 0x40, 0x40, 0x40 })]
  public void TruncatedInvalidOrOverlongTileCommandsAreRefused(byte[] payload) {
    var decoder = CastlesMVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, payload), out _));
  }

  [Test]
  public void ImpossibleFirstFrameGeometryAndOversizedPacketsAreRefused() {
    var large = CastlesMVideoDecoder.Create(_Stream(32768, 32768));
    Assert.Throws<InvalidDataException>(() => large.TryDecode(new(0, new byte[] { 0x40 }), out _));
    var normal = CastlesMVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => normal.TryDecode(new(0, new byte[65536]), out _));
  }

  [Test]
  public void DecoderRefusesOddDimensionsAndTheWrongStream() {
    Assert.Throws<NotSupportedException>(() => CastlesMVideoDecoder.Create(_Stream(3, 2)));
    var decoder = CastlesMVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(1, new byte[] { 0x40, 0x40 }), out _));
  }
}
