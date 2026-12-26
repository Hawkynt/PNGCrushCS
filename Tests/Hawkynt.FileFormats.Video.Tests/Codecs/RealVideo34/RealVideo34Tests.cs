using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.RealMedia;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.RealVideo34.Tests;

[TestFixture]
public sealed class RealVideo34Tests {

  private static MediaStreamInfo _Stream(string code, int width, int height, byte[]? privateData = null) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(code),
    Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    CodecPrivateData = privateData ?? (code == "RV30"
      ? new byte[] { 0x01, 0x08, 0x90, 0x30, 0x30, 0x20, 0x20, 0x02 }
      : new byte[] { 0x01, 0x08, 0x10, 0x20, 0x40, 0x00, 0x20, 0x00 }),
  };

  private static IVideoFrameDecoder _Decoder(MediaStreamInfo stream) => stream.Codec == CodecTag.FromCharacters("RV30")
    ? RealVideo30VideoDecoder.Create(stream)
    : RealVideo40VideoDecoder.Create(stream);

  private static IVideoCodecEncoderInstance _Encoder(string code, int width, int height) => code == "RV30"
    ? new IVideoCodecEncoderInstance(RealVideo30VideoEncoder.Create(_Stream(code, width, height)))
    : new IVideoCodecEncoderInstance(RealVideo40VideoEncoder.Create(_Stream(code, width, height)));

  /// <summary>Both public encoders behind one shape, for parameterised tests.</summary>
  private sealed class IVideoCodecEncoderInstance {
    private readonly Func<RawImage, long?, CodedPacket> _encode;
    internal MediaStreamInfo Stream { get; }

    internal IVideoCodecEncoderInstance(RealVideo30VideoEncoder encoder) {
      this._encode = (image, pts) => encoder.TryEncode(image, pts, out var packet) ? packet : throw new InvalidOperationException();
      this.Stream = encoder.DescribeStream();
    }

    internal IVideoCodecEncoderInstance(RealVideo40VideoEncoder encoder) {
      this._encode = (image, pts) => encoder.TryEncode(image, pts, out var packet) ? packet : throw new InvalidOperationException();
      this.Stream = encoder.DescribeStream();
    }

    internal CodedPacket Encode(RawImage image, long pts) => this._encode(image, pts);
  }

  private static RawImage _Picture(int width, int height, int index) {
    var chromaWidth = (width + 1) / 2;
    var chromaHeight = (height + 1) / 2;
    var data = new byte[width * height + 2 * chromaWidth * chromaHeight];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var inSquare = x >= 8 + index * 3 && x < 30 + index * 3 && y >= 10 + index && y < 34 + index;
        data[y * width + x] = (byte)(inSquare ? 220 : 40 + (x * 3 + y * 2) % 120);
      }
    for (var i = 0; i < chromaWidth * chromaHeight; ++i) {
      data[width * height + i] = (byte)(100 + i % 40);
      data[width * height + chromaWidth * chromaHeight + i] = (byte)(150 - i % 30);
    }
    return new() { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = data };
  }

  // ---------------------------------------------------------------- recognition

  [TestCase("RV30")]
  [TestCase("RV40")]
  [Category("Unit")]
  public void EachGenerationIsTakenByItsOwnDecoder(string code) {
    var stream = _Stream(code, 64, 48);
    Assert.Multiple(() => {
      Assert.That(RealVideo30VideoDecoder.Accepts(stream), Is.EqualTo(code == "RV30"));
      Assert.That(RealVideo40VideoDecoder.Accepts(stream), Is.EqualTo(code == "RV40"));
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
      Assert.That(VideoFormatRegistry.CanEncode(stream), Is.True);
    });
  }

  [TestCase("RV10")]
  [TestCase("RV20")]
  [TestCase("RV60")]
  [Category("Unit")]
  public void OtherGenerationsAreNotTaken(string code) {
    var stream = _Stream(code, 64, 48);
    Assert.That(RealVideo30VideoDecoder.Accepts(stream) || RealVideo40VideoDecoder.Accepts(stream), Is.False);
  }

  [TestCase("RV30", 100000, 100000)]
  [TestCase("RV40", 100000, 100000)]
  [TestCase("RV40", 0, 48)]
  [TestCase("RV40", 4097, 48)]
  [Category("Unit")]
  public void AbsurdContainerSizesAreRefusedBeforeAnythingIsAllocated(string code, int width, int height)
    => Assert.Throws<NotSupportedException>(() => _Decoder(_Stream(code, width, height)));

  [Test]
  [Category("Unit")]
  public void RealVideo3WithoutPrivateDataIsRefused()
    => Assert.Throws<NotSupportedException>(() => RealVideo30VideoDecoder.Create(_Stream("RV30", 64, 48, [])));

  // ---------------------------------------------------------------- slice headers

  [Test]
  [Category("Unit")]
  public void ARealVideo4SliceHeaderIsRead() {
    // 0 | type 0 (intra) | quant 10 | 00 | vlc set 1 | 0 | pts 5 | width index 3 (320) | height index 3 (240) | start (9 bits) 0
    var writer = new Rv34BitWriter();
    writer.Write(0, 1); writer.Write(0, 2); writer.Write(10, 5); writer.Write(0, 2); writer.Write(1, 2); writer.Write(0, 1);
    writer.Write(5, 13); writer.Write(3, 3); writer.Write(3, 3); writer.Write(0, Rv34SliceHeader.StartBits(20 * 15));
    var bytes = writer.Finish();
    var reader = new Rv34BitReader(bytes);
    var header = Rv34SliceHeader.ReadRv40(ref reader, 0, 0);

    Assert.That(header, Is.EqualTo(new Rv34SliceHeader(Rv34PictureType.Intra, 10, 1, 5, 320, 240, 0)));
  }

  [Test]
  [Category("Unit")]
  public void ARealVideo4SizeEscapeGrowingPastTheLimitIsRefused() {
    var writer = new Rv34BitWriter();
    writer.Write(0, 1); writer.Write(0, 2); writer.Write(10, 5); writer.Write(0, 4); writer.Write(0, 1); writer.Write(0, 13);
    writer.Write(7, 3);
    for (var i = 0; i < 40; ++i)
      writer.Write(0xFF, 8); // 40 escapes of 1020 samples each
    writer.Write(1, 8);
    writer.Write(3, 3);
    var bytes = writer.Finish();
    var reader = new Rv34BitReader(bytes);
    Assert.That(Rv34SliceHeader.ReadRv40(ref reader, 0, 0), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void ARealVideo3SliceHeaderTakesItsSizeFromThePrivateData() {
    // RV30 private data: max size index 2, sizes 256x176 and 128x96 in units of four.
    byte[] privateData = [0x01, 0x0A, 0x90, 0x30, 0x30, 0x20, 0x20, 0x02, 0x40, 0x2C, 0x20, 0x18];
    var writer = new Rv34BitWriter();
    writer.Write(0, 3); writer.Write(2, 2); writer.Write(0, 1); writer.Write(7, 5); writer.Write(0, 1); writer.Write(9, 13);
    writer.Write(1, Rv34SliceHeader.RprBits(2));
    writer.Write(0, Rv34SliceHeader.StartBits(16 * 11)); writer.Write(0, 1);
    var reader = new Rv34BitReader(writer.Finish());
    var header = Rv34SliceHeader.ReadRv30(ref reader, 2, privateData, 352, 240);

    Assert.That(header, Is.EqualTo(new Rv34SliceHeader(Rv34PictureType.Predicted, 7, 0, 9, 256, 176, 0)));
  }

  [Test]
  [Category("Unit")]
  public void ARealVideo3SizeIndexBeyondThePrivateDataIsRefused() {
    var writer = new Rv34BitWriter();
    writer.Write(0, 3); writer.Write(0, 2); writer.Write(0, 1); writer.Write(7, 5); writer.Write(0, 1); writer.Write(9, 13);
    writer.Write(3, Rv34SliceHeader.RprBits(2));
    var reader = new Rv34BitReader(writer.Finish());
    Assert.That(Rv34SliceHeader.ReadRv30(ref reader, 2, [0x01, 0x0A, 0, 0, 0, 0, 0, 0], 352, 240), Is.Null);
  }

  // ---------------------------------------------------------------- damaged input

  [TestCase("RV30")]
  [TestCase("RV40")]
  [Category("Unit")]
  public void ForeignBytesAreRefused(string code) {
    var decoder = _Decoder(_Stream(code, 64, 48));
    var packet = new CodedPacket(0, Enumerable.Repeat((byte)0xFF, 64).ToArray(), 0, 0, 1, true);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(packet, out _));
  }

  [TestCase("RV30")]
  [TestCase("RV40")]
  [Category("Unit")]
  public void ATruncatedPictureIsRefused(string code) {
    var encoder = _Encoder(code, 64, 48);
    var packet = encoder.Encode(_Picture(64, 48, 0), 0);
    var decoder = _Decoder(encoder.Stream);
    var cut = new CodedPacket(0, packet.Data[..(packet.Data.Length / 3)], 0, 0, 1, true);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(cut, out _));
  }

  // ---------------------------------------------------------------- round trip

  [TestCase("RV30", 64, 48)]
  [TestCase("RV40", 64, 48)]
  [TestCase("RV40", 72, 36)]
  [TestCase("RV30", 72, 36)]
  [Category("RoundTrip")]
  public void AGroupOfPicturesComesBackCloseAndInOrder(string code, int width, int height) {
    var encoder = _Encoder(code, width, height);
    var decoder = _Decoder(encoder.Stream);
    var sources = new List<RawImage>();
    var decoded = new List<RawImage>();
    for (var i = 0; i < 14; ++i) {
      sources.Add(_Picture(width, height, i % 6));
      var packet = encoder.Encode(sources[^1], i);
      Assert.That(packet.IsKeyFrame, Is.EqualTo(i % 12 == 0));
      if (decoder.TryDecode(packet, out var picture))
        decoded.Add(picture);
    }
    decoded.AddRange(decoder.Flush());

    Assert.That(decoded, Has.Count.EqualTo(sources.Count));
    for (var i = 0; i < sources.Count; ++i) {
      var luma = width * height;
      double error = 0;
      for (var s = 0; s < luma; ++s)
        error += Math.Abs(sources[i].PixelData[s] - decoded[i].PixelData[s]);
      Assert.That(error / luma, Is.LessThan(6.0), $"picture {i}");
    }
  }

  // ---------------------------------------------------------------- the oracle

  [TestCase("RV30", 64, 48)]
  [TestCase("RV40", 64, 48)]
  [TestCase("RV40", 72, 36)]
  [TestCase("RV30", 176, 144)]
  [Category("ExternalTool")]
  public void FFmpegDecodesTheEncodersOutputExactlyAsThisDecoderDoes(string code, int width, int height) {
    FFmpegOracle.RequireAvailable();
    var encoder = _Encoder(code, width, height);
    var decoder = _Decoder(encoder.Stream);
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    for (var i = 0; i < 14; ++i) {
      var packet = encoder.Encode(_Picture(width, height, i % 6), i);
      packets.Add(packet);
      if (decoder.TryDecode(packet, out var picture))
        expected.AddRange(picture.PixelData);
    }
    foreach (var picture in decoder.Flush())
      expected.AddRange(picture.PixelData);

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".rm");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<RealMediaWriter>([encoder.Stream], packets));
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodeUnscaled(path, "yuv420p");
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures.Length, Is.EqualTo(expected.Count));
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }
}
