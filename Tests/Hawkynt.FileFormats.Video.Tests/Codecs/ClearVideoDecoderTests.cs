using System;
using System.IO;
using System.Linq;
using System.Buffers.Binary;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class ClearVideoDecoderTests {

  private static MediaStreamInfo _Stream(string tag = "UCOD", int width = 16, int height = 16, byte[]? extra = null) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
    Width = width, Height = height, CodecPrivateData = extra ?? [],
  };

  // Six zero AC flags followed by six DC-zero codes (each a single one bit).
  private static readonly byte[] _Intra = [2, 0, 0, 0, 8, 1, 3, 0xf0];

  [Test]
  [Category("Unit")]
  public void GivenDefaultTilesWhenNeutralIntraThenAllThreePlanesAre128() {
    var stream = _Stream();
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
    var decoder = ClearVideoDecoder.Create(stream);
    Assert.That(decoder.TryDecode(new(0, _Intra), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    Assert.That(frame.PixelData, Is.EqualTo(Enumerable.Repeat((byte)128, 384).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void GivenKeyFrameWhenCopyTileOrNoPictureThenReferenceIsPreserved() {
    var decoder = ClearVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Intra), out var first), Is.True);
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0x30 }), out _), Is.False);
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0, 0x80 }), out var next), Is.True);
    Assert.That(next.PixelData, Is.EqualTo(first.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void GivenClv1PrefixWhenIntraThenPrefixIsSkipped() {
    var packet = new byte[9 + _Intra.Length];
    _Intra.CopyTo(packet, 9);
    var decoder = ClearVideoDecoder.Create(_Stream("CLV1"));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(Enumerable.Repeat((byte)128, 384).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void GivenAviPrivateDataWhenTileSizeIsReadThenItIsLittleEndian() {
    var extra = new byte[150];
    BinaryPrimitives.WriteUInt32LittleEndian(extra, 40);
    BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(134), 16);
    var decoder = ClearVideoDecoder.Create(_Stream(extra: extra));
    Assert.That(decoder.TryDecode(new(0, _Intra), out _), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenBitmapHeaderSizedToTheWholeHeaderWhenTileSizeIsReadThenItIsLittleEndian() {
    // Iterated's encoder writes biSize as the full 150 bytes (funfair.avi, TalkingHead_352x288.avi).
    var extra = new byte[150];
    BinaryPrimitives.WriteUInt32LittleEndian(extra, 150);
    BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(134), 32);
    // Read big-endian, these bytes would be 0x20000000 and refused as a tile size.
    Assert.DoesNotThrow(() => ClearVideoDecoder.Create(_Stream(width: 64, height: 64, extra: extra)));
  }

  [Test]
  [Category("Unit")]
  public void GivenQuickTimeSampleEntryWithNestedAtomsWhenCreatingThenDefaultTilesAreUsed() {
    // CLV1_tony.mov's 170-byte entry: FFmpeg exposes no extradata and decodes with 16-pixel tiles.
    var extra = new byte[170];
    BinaryPrimitives.WriteUInt32BigEndian(extra, 170);
    "UCOD"u8.CopyTo(extra.AsSpan(4));
    var decoder = ClearVideoDecoder.Create(_Stream(extra: extra));
    Assert.That(decoder.TryDecode(new(0, _Intra), out _), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncationOrMissingReferenceThenReject() {
    var decoder = ClearVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 2, 0 }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0, 0x80 }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Intra[..^1]), out _));
  }
  [Test]
  [Category("Unit")]
  public void GivenThreeLevelsOfSubdivisionWhenLeafAddsBiasThenOnlyItsTwoByTwoAreaChanges() {
    var decoder = ClearVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Intra), out _), Is.True);
    // Y0/Y1/Y2 each split their top-left child, Y3 adds signed escape bias +5.
    byte[] packet = [0, 74, 140, 7, 255, 128, 0, 80];
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    var expected = Enumerable.Repeat((byte)128, 384).ToArray();
    expected[0] = expected[1] = expected[16] = expected[17] = 133;
    Assert.That(frame.PixelData, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void GivenAcCoefficientWhenDecodedThenOnlyItsLumaBlockVaries() {
    var decoder = ClearVideoDecoder.Create(_Stream());
    // First luma block has a final run-zero level-one AC symbol.
    byte[] packet = [2, 0, 0, 0, 9, 16, 130, 239, 128];
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData[0], Is.GreaterThan(128));
    Assert.That(frame.PixelData[7], Is.LessThan(128));
    Assert.That(frame.PixelData[8], Is.EqualTo(128));
    Assert.That(frame.PixelData[256..], Is.EqualTo(Enumerable.Repeat((byte)128, 128).ToArray()));
  }

  [TestCase(2, 2)]
  [TestCase(14, 10)]
  [Category("Unit")]
  public void GivenPartialMacroblockWhenDecodedThenOutputIsCropped(int width, int height) {
    var decoder = ClearVideoDecoder.Create(_Stream(width: width, height: height));
    Assert.That(decoder.TryDecode(new(0, _Intra), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(Enumerable.Repeat((byte)128, width * height * 3 / 2).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void GivenMalformedTileSizeWhenCreatingThenReject() {
    var extra = new byte[150];
    BinaryPrimitives.WriteUInt32LittleEndian(extra, 40);
    BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(134), 17);
    Assert.Throws<InvalidDataException>(() => ClearVideoDecoder.Create(_Stream(extra: extra)));
  }

  [Test]
  [Category("Unit")]
  public void GivenAviContainerWhenDemuxingThenRegisteredDecoderProducesPlanes() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("UCOD"),
      Width = 16, Height = 16, BitsPerPixel = 24,
      TimeBase = new Rational(1, 10), FrameRate = new Rational(10, 1),
    };
    var avi = VideoFormatRegistry.Mux(VideoFormat.Avi, [stream], [new(0, _Intra, 0, IsKeyFrame: true)]);
    var decoded = VideoFormatRegistry.DecodeFrames(avi).Single().Image;
    Assert.That(decoded.PixelData, Is.EqualTo(Enumerable.Repeat((byte)128, 384).ToArray()));
  }
}
