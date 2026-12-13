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
    BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(134), 16);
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
}
