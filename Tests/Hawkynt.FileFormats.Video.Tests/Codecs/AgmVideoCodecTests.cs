using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class AgmVideoCodecTests {
  private static MediaStreamInfo _Stream(int variant, int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters($"AGM{variant}"),
    Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
  };

  private static byte[] _Raw(params byte[] payload) {
    var data = new byte[12 + payload.Length];
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), data.Length - 8);
    payload.CopyTo(data, 12);
    return data;
  }

  [Test]
  [Category("Unit")]
  public void GivenRgbDifferences_WhenDecoded_ThenRowsAndChannelsAreRestored() {
    var decoder = AgmVideoDecoder.Create(_Stream(4, 1, 2));
    Assert.That(decoder.TryDecode(new(0, _Raw(10, 20, 30, 250, 5, 226), IsKeyFrame: true), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Bgr24));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 4, 25, 0, 10, 20, 30 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenYuvDifferences_WhenDecoded_ThenPlanesAreRestored() {
    var decoder = AgmVideoDecoder.Create(_Stream(5, 2, 2));
    Assert.That(decoder.TryDecode(new(0, _Raw(10, 20, 30, 40, 50, 60), IsKeyFrame: true), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 30, 40, 10, 20, 50, 60 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenInterChain_WhenDecoded_ThenReferenceIsPreserved() {
    var decoder = AgmVideoDecoder.Create(_Stream(4, 1, 2));
    Assert.That(decoder.TryDecode(new(0, _Raw(1, 2, 3, 4, 5, 6), IsKeyFrame: true), out var first), Is.True);
    for (var i = 0; i < 32; ++i) {
      Assert.That(decoder.TryDecode(new(0, _Raw(2, 0, 0, 0x77, 0, 0, 0, 0)), out var next), Is.True);
      Assert.That(next.PixelData, Is.EqualTo(first.PixelData));
    }
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
  }

  [TestCase(0, 128)]
  [TestCase(1, 128)]
  [TestCase(2, 128)]
  [TestCase(3, 0)]
  [TestCase(6, 128)]
  [TestCase(7, 0)]
  [Category("Unit")]
  public void GivenZeroDct_WhenDecoded_ThenVariantBiasAndCropAreApplied(int variant, int expected) {
    var stream = _Stream(variant, 13, 11);
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
    var decoder = AgmVideoDecoder.Create(stream);
    // One 10-bit skip code (prefix 4/3), covers all coefficients of each plane.
    var data = new byte[38];
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), 30);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), 16);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), 16);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(16), 50);
    for (var i = 0; i < 3; ++i) {
      BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(20 + i * 4), 2);
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(32 + i * 2), 0x1FFC);
    }
    Assert.That(decoder.TryDecode(new(0, data, IsKeyFrame: true), out var frame), Is.True);
    Assert.That(frame.PixelData.Length, Is.EqualTo(13 * 11 + 2 * 7 * 6));
    Assert.That(frame.PixelData, Is.All.EqualTo((byte)expected));
  }

  [Test]
  [Category("Unit")]
  public void GivenMissingReferenceOrTruncatedKey_WhenDecoded_ThenRejected() {
    var decoder = AgmVideoDecoder.Create(_Stream(4, 1, 1));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Raw()), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Raw(1, 2), IsKeyFrame: true), out _));
  }

  [TestCase(1, 1)]
  [TestCase(7, 3)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void GivenBgrPictures_WhenEncodedAndMuxed_ThenRegistryDecodesExactly(int width, int height) {
    var encoder = AgmVideoEncoder.Create(_Stream(4, width, height));
    var pixels = new byte[width * height * 3];
    new Random(1511).NextBytes(pixels);
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [packet]);
    Assert.That(VideoFormatRegistry.DecodeFrames(avi).Single().Image.PixelData, Is.EqualTo(pixels));
  }
}
