using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class CpiaVideoCodecTests {

  [TestCase(false, false)]
  [TestCase(false, true)]
  [TestCase(true, false)]
  [TestCase(true, true)]
  [Category("Unit")]
  public void LiteralRowsProduceNativePlanes(bool is422, bool uyvy) {
    var decoder = CpiaVideoDecoder.Create(_Stream(2, 2));
    byte[] first = uyvy ? [90, 20, 140, 21] : [20, 90, 21, 140];
    byte[] second = is422
      ? uyvy ? [91, 22, 141, 23] : [22, 91, 23, 141]
      : [22, 23];
    Assert.That(decoder.TryDecode(new(0, _Packet(is422, uyvy, false, false, first, second)), out var image), Is.True);
    Assert.That(image.Format, Is.EqualTo(is422 ? PixelFormat.Yuv422P8 : PixelFormat.Yuv420P8));
    Assert.That(image.PixelData, Is.EqualTo(is422
      ? new byte[] { 20, 21, 22, 23, 90, 91, 140, 141 }
      : new byte[] { 20, 21, 22, 23, 90, 140 }));
  }

  [Test]
  [Category("Unit")]
  public void DeltaSkipsAndEmptyPacketsPreserveReferenceWithoutMutatingReturnedPictures() {
    var decoder = CpiaVideoDecoder.Create(_Stream(4, 2));
    var key = _Packet(false, false, false, false, [20, 90, 21, 140, 24, 92, 25, 142], [22, 23, 26, 27]);
    Assert.That(decoder.TryDecode(new(0, key), out var first), Is.True);
    var delta = _Packet(false, false, true, false, [5, 40, 100, 42, 150], [5, 44, 46]);
    Assert.That(decoder.TryDecode(new(0, delta), out var second), Is.True);
    Assert.That(second.PixelData, Is.EqualTo(new byte[] { 20, 21, 40, 42, 22, 23, 44, 46, 90, 100, 140, 150 }));
    Assert.That(first.PixelData, Is.EqualTo(new byte[] { 20, 21, 24, 25, 22, 23, 26, 27, 90, 92, 140, 142 }));
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out var repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(second.PixelData));
    Assert.Throws<InvalidDataException>(() => CpiaVideoDecoder.Create(_Stream(4, 2)).TryDecode(new(0, delta), out _));
    Assert.That(CpiaVideoDecoder.Create(_Stream(4, 2)).TryDecode(new(0, key), out var seek), Is.True);
    Assert.That(seek.PixelData, Is.EqualTo(first.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void CompressedLumaOnlyRowsUsePairsAndPermitOddSecondSamples() {
    var decoder = CpiaVideoDecoder.Create(_Stream(4, 2));
    var key = _Packet(false, false, false, false, [20, 90, 21, 140, 24, 92, 25, 142], [22, 23, 26, 27]);
    Assert.That(decoder.TryDecode(new(0, key), out _), Is.True);

    var delta = _Packet(false, false, true, false, [9], [40, 43, 5]);
    Assert.That(decoder.TryDecode(new(0, delta), out var image), Is.True);
    Assert.That(image.PixelData, Is.EqualTo(new byte[] { 20, 21, 24, 25, 40, 43, 26, 27, 90, 92, 140, 142 }));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0,
      _Packet(false, false, true, false, [9], [3, 7])), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0,
      _Packet(false, false, true, false, [9], [5, 40])), out _));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void FourTwoTwoDeltaCanEndWithASkip(bool uyvy) {
    var decoder = CpiaVideoDecoder.Create(_Stream(4, 2));
    byte[] row = uyvy ? [90, 20, 140, 21, 92, 24, 142, 25] : [20, 90, 21, 140, 24, 92, 25, 142];
    Assert.That(decoder.TryDecode(new(0, _Packet(true, uyvy, false, false, row, row)), out _), Is.True);
    byte[] changed = uyvy ? [100, 40, 150, 43, 5] : [40, 100, 43, 150, 5];
    Assert.That(decoder.TryDecode(new(0, _Packet(true, uyvy, true, false, changed, [9])), out var image), Is.True);
    Assert.That(image.PixelData, Is.EqualTo(new byte[] { 40, 43, 24, 25, 20, 21, 24, 25, 100, 92, 90, 92, 150, 142, 140, 142 }));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void DecimatedRowsAreInterpolated(bool is422) {
    var decoder = CpiaVideoDecoder.Create(_Stream(2, 4));
    var packet = _Packet(is422, false, false, true, [20, 80, 40, 140], [60, 100, 80, 160]);
    Assert.That(decoder.TryDecode(new(0, packet), out var image), Is.True);
    Assert.That(image.PixelData, Is.EqualTo(is422
      ? new byte[] { 20, 40, 40, 60, 60, 80, 60, 80, 80, 90, 100, 100, 140, 150, 160, 160 }
      : new byte[] { 20, 40, 40, 60, 60, 80, 60, 80, 80, 100, 140, 160 }));
  }

  [Test]
  [Category("Unit")]
  public void CorruptPacketsAreRejectedWithoutChangingTheReference() {
    var decoder = CpiaVideoDecoder.Create(_Stream(2, 2));
    var key = _Packet(false, false, false, false, [20, 90, 21, 140], [22, 23]);
    Assert.That(decoder.TryDecode(new(0, key), out var first), Is.True);
    foreach (var bad in new[] {
      key[..65],
      _Packet(false, false, true, false, [40, 90, 42, 140], [7]),
      _Packet(false, false, true, false, [1], [5]),
      _Packet(false, false, true, false, [3], [5]),
      _Packet(false, false, false, false, [20, 90, 21], [22, 23]),
    })
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, bad), out _));
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out var repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(first.PixelData));
  }

  [TestCase(8, 4)]
  [TestCase(24, 12)]
  [TestCase(352, 288)]
  [Category("Unit")]
  public void WriterRoundTripsNativeSamplesAndAvi(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    Assert.That(encoder, Is.InstanceOf<CpiaVideoEncoder>());
    var pixels = new byte[width * height * 3 / 2];
    new Random(1430).NextBytes(pixels);
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [packet]);
    var decoded = VideoFormatRegistry.DecodeFrames(avi).Single().Image;
    Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    Assert.That(decoded.PixelData, Is.EqualTo(pixels));
  }

  [TestCase(3, 4)]
  [TestCase(8, 3)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void InvalidGeometryIsRefused(int width, int height) {
    Assert.Throws<NotSupportedException>(() => CpiaVideoDecoder.Create(_Stream(width, height)));
    Assert.Throws<NotSupportedException>(() => CpiaVideoEncoder.Create(_Stream(width, height)));
  }

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("CPIA"),
    Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };

  private static byte[] _Packet(bool is422, bool uyvy, bool delta, bool decimation, params byte[][] rows) {
    var header = new byte[64];
    header[0] = 0x19;
    header[1] = 0x68;
    header[17] = (byte)(is422 ? 1 : 0);
    header[18] = (byte)(uyvy ? 1 : 0);
    header[28] = (byte)(delta ? 1 : 0);
    header[29] = (byte)(decimation ? 1 : 0);
    var data = new List<byte>(header);
    foreach (var row in rows) {
      var length = new byte[2];
      BinaryPrimitives.WriteUInt16LittleEndian(length, (ushort)(row.Length + 1));
      data.AddRange(length);
      data.AddRange(row);
      data.Add(0xfd);
    }
    data.AddRange(new byte[] { 0xff, 0xff, 0xff, 0xff });
    return data.ToArray();
  }
}
