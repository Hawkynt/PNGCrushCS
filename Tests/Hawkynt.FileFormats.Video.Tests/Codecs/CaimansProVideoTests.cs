using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class CaimansProVideoTests {

  private static MediaStreamInfo _Stream(int width = 17, int height = 13, bool tables = true)
    => new() {
      Index = 0, Kind = MediaStreamKind.Video, CodecId = "caimanspro",
      Width = width, Height = height, CodecPrivateData = tables ? _Tables() : ReadOnlyMemory<byte>.Empty,
    };

  // Construct an artificial complete one-bit root-mode table (mode zero)
  // and three eight-bit literal codes. No proprietary ROM data is needed.
  private static byte[] _Tables() {
    var data = new byte[0x7051];
    data.AsSpan(0x12c0 + 5 * 128, 128).Fill(1);
    data[0x11e0 + 0x80 - 0x25] = 77;
    data[0x11e0 + 0x81 - 0x25] = 128;
    data[0x11e0 + 0x82 - 0x25] = 190;
    data.AsSpan(0x1100 + 0x80 - 0x25, 3).Fill(8);
    for (var i = 0; i < 8; ++i) {
      data[0x1d00 + 4 * i] = i < 4 ? (byte)0 : (byte)3;
      data[0x1d00 + 4 * i + 2] = 1;
    }
    return data;
  }

  [Test]
  [Category("Unit")]
  public void FlatIntraPictureCropsPaddedPlanes() {
    var stream = _Stream();
    Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<CaimansProVideoDecoder>());
    var decoder = CaimansProVideoDecoder.Create(stream);
    var packet = _Intra();
    Assert.That(decoder.TryDecode(new(0, packet, IsKeyFrame: true), out var frame), Is.True);
    Assert.That(frame.Width, Is.EqualTo(17));
    Assert.That(frame.Height, Is.EqualTo(13));
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv410P8));
    Assert.That(frame.PixelData, Is.EqualTo(_Expected()));
  }

  [Test]
  [Category("Unit")]
  public void InterSkipAndTruncationDoNotReplaceReference() {
    var decoder = CaimansProVideoDecoder.Create(_Stream());
    var bits = new Bits();
    bits.Put(0x20, 22); bits.Put(0, 8); bits.Put(1, 2);
    bits.Put(0, 2); bits.Put(0, 4); // two luma macroblocks, one each chroma
    var inter = bits.Finish();
    Assert.That(() => decoder.TryDecode(new(0, inter), out _), Throws.TypeOf<InvalidDataException>());
    Assert.That(decoder.TryDecode(new(0, _Intra(), IsKeyFrame: true), out _), Is.True);
    Assert.That(() => decoder.TryDecode(new(0, new byte[3]), out _), Throws.TypeOf<InvalidDataException>());
    Assert.That(decoder.TryDecode(new(0, inter), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(_Expected()));
  }

  [Test]
  [Category("Unit")]
  public void FlatEncoderUsesSuppliedCodeTablesAndPreservesUniformPlanes() {
    var encoder = VideoFormatRegistry.CreateEncoder(_Stream());
    var frame = new RawImage { Width = 17, Height = 13, Format = PixelFormat.Yuv410P8, PixelData = _Expected() };
    Assert.That(encoder.TryEncode(frame, 42, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(42));
    var decoder = CaimansProVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var actual), Is.True);
    Assert.That(actual.PixelData, Is.EqualTo(frame.PixelData));
  }

  [TestCase(20)]
  [TestCase(24)]
  [TestCase(64)]
  [TestCase(1024)]
  [Category("Unit")]
  public void TemplateEncoderPadsIntraAndInterPicturesWithoutChangingTheirExtents(int extent) {
    var stream = _Stream();
    var encoder = CaimansProVideoEncoder.Create(stream);
    var decoder = CaimansProVideoDecoder.Create(stream);
    var pixels = _Expected();
    var frame = new RawImage { Width = 17, Height = 13, Format = PixelFormat.Yuv410P8, PixelData = pixels };
    var template = new CodedPacket(0, new byte[extent], PresentationTimestamp: 12, DecodeTimestamp: 12,
      Duration: 3, IsKeyFrame: true, ContainerPrivateData: new byte[] { 1, 2, 3, 4 });
    Assert.That(encoder.TryEncodeToExtent(frame, template, out var key), Is.True);
    Assert.That(key.Data.Length, Is.EqualTo(extent));
    Assert.That(key.PresentationTimestamp, Is.EqualTo(template.PresentationTimestamp));
    Assert.That(key.Duration, Is.EqualTo(template.Duration));
    Assert.That(key.ContainerPrivateData, Is.EqualTo(template.ContainerPrivateData));
    Assert.That(key.IsKeyFrame, Is.True);
    Assert.That(decoder.MeasurePicture(key.Data.Span).Length, Is.EqualTo(extent));
    Assert.That(decoder.TryDecode(key, out var first), Is.True);
    Assert.That(first.PixelData, Is.EqualTo(pixels));

    var next = new byte[pixels.Length];
    next.AsSpan().Fill(190);
    var second = new RawImage { Width = 17, Height = 13, Format = PixelFormat.Yuv410P8, PixelData = next };
    var interTemplate = template with { IsKeyFrame = false, PresentationTimestamp = 15, DecodeTimestamp = 15 };
    Assert.That(encoder.TryEncodeToExtent(second, interTemplate, out var inter), Is.True);
    Assert.That(inter.Data.Length, Is.EqualTo(extent));
    Assert.That(inter.IsKeyFrame, Is.False);
    Assert.That(decoder.MeasurePicture(inter.Data.Span).Length, Is.EqualTo(extent));
    Assert.That(decoder.TryDecode(inter, out var actual), Is.True);
    Assert.That(actual.PixelData, Is.EqualTo(next));
    Assert.That(encoder.TryEncodeToExtent(frame, template with { Data = new byte[4] }, out _), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void MissingTablesAndUnsupportedGeometryAreRefused() {
    Assert.That(() => CaimansProVideoDecoder.Create(_Stream(tables: false)), Throws.TypeOf<NotSupportedException>());
    Assert.That(() => CaimansProVideoEncoder.Create(_Stream(width: 241)), Throws.TypeOf<NotSupportedException>());
    Assert.That(CaimansProVideoDecoder.Accepts(new() {
      Index = 0, Kind = MediaStreamKind.Video, CodecId = "caimans22"
    }), Is.False);
  }

  private static byte[] _Expected() {
    var result = new byte[17 * 13 + 2 * 5 * 4];
    result.AsSpan(0, 17 * 13).Fill(77);
    result.AsSpan(17 * 13, 20).Fill(128);
    result.AsSpan(17 * 13 + 20).Fill(190);
    return result;
  }

  private static byte[] _Intra() {
    var bits = new Bits();
    bits.Put(0x20, 22); bits.Put(0, 8); bits.Put(0, 2);
    bits.Put(7, 8); bits.Put(17, 12); bits.Put(13, 12); bits.Put(0, 2);
    foreach (var code in new[] { 0x80, 0x80, 0x81, 0x82 }) {
      bits.Put(0, 1); // unsplit
      bits.Put(0, 1); // mode 0
      bits.Put(code, 8);
    }
    return bits.Finish();
  }

  private sealed class Bits {
    private readonly List<byte> _bytes = [];
    private int _count;

    public void Put(int value, int width) {
      for (var i = width - 1; i >= 0; --i) {
        if ((this._count & 7) == 0)
          this._bytes.Add(0);
        this._bytes[^1] |= (byte)(((value >> i) & 1) << (7 - (this._count++ & 7)));
      }
    }

    public byte[] Finish() {
      var length = 4 * ((this._count + 24 + 31) / 32);
      while (this._bytes.Count < length)
        this._bytes.Add(0);
      return this._bytes.ToArray();
    }
  }
}
