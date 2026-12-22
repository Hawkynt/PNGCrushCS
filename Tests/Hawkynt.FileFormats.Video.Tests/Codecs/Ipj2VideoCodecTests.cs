extern alias Images;

using System;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Codecs;
using FileFormat.Core;
using Images::FileFormat.Jpeg2000;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
[Category("Unit")]
public sealed class Ipj2VideoCodecTests {

  private static MediaStreamInfo _Stream(int width = 7, int height = 5) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("IPJ2"),
    Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };

  [TestCase(1, 1, false)]
  [TestCase(7, 5, true)]
  [TestCase(7, 5, false)]
  public void IndependentPicturesRoundTripExactly(int width, int height, bool color) {
    var stream = _Stream(width, height);
    var encoder = Ipj2VideoEncoder.Create(stream);
    var decoder = Ipj2VideoDecoder.Create(stream);
    for (var n = 0; n < 2; ++n) {
      var pixels = Enumerable.Range(0, width * height * (color ? 3 : 1)).Select(i => (byte)(i * 13 + n * 79)).ToArray();
      var image = new RawImage { Width = width, Height = height, Format = color ? PixelFormat.Rgb24 : PixelFormat.Gray8, PixelData = pixels };
      Assert.That(encoder.TryEncode(image, n, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(n));
      Assert.That(packet.Data.Span[0], Is.EqualTo(0xff));
      Assert.That(packet.Data.Span[1], Is.EqualTo(0x4f));
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      Assert.That(frame.PixelData, Is.EqualTo(pixels));
      Assert.That(frame.Width, Is.EqualTo(width));
      Assert.That(frame.Height, Is.EqualTo(height));
      Assert.That(frame.Format, Is.EqualTo(image.Format));
      Assert.That(Ipj2VideoDecoder.Create(stream).TryDecode(packet, out var seek), Is.True);
      Assert.That(seek.PixelData, Is.EqualTo(pixels));
    }
  }

  [Test]
  public void NormativeT800AnnexJCodestreamDecodesExactly() {
    // ITU-T T.800 Annex J's 1x9 worked example; also used by the image codec's conformance tests.
    var bytes = Convert.FromHexString(
      "FF4FFF51002900000000000100000009"
      + "00000000000000000000000100000009"
      + "00000000000000000001070101FF5C00"
      + "074040484850FF52000C000000010001"
      + "04040001FF90000A00000000001E0001"
      + "FF93C7D40C018F0DC8755DC07C21800F"
      + "B176FFD9");
    var decoder = Ipj2VideoDecoder.Create(_Stream(1, 9));
    Assert.That(decoder.TryDecode(new CodedPacket(0, bytes), out var frame), Is.True);
    Assert.That((frame.Width, frame.Height), Is.EqualTo((1, 9)));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 101, 103, 104, 105, 96, 97, 96, 102, 109 }));
  }

  [Test]
  public void VendorEncodedPacketMatchesIndependentDecoders() {
    // Captured vector: jp2avi.dll (Image Power JPEG2000 Codec, MD5 d860a11766da0d0ea064672c6833768b) run under Wine
    // compressed a synthetic 32x16 RGB ramp (R = 8x, G = 16y, B = (7x + 11y) mod 256) to this lossy 5/3 packet. The hash
    // is the top-down RGB picture FFmpeg n9.1 and OpenJPEG both decode from it. The vendor's own decoder rounds the
    // truncated coefficients differently and lands up to 6 levels away on 539 of the 1536 samples.
    var bytes = Convert.FromHexString(
      "FF4FFF51002F0000000000200000001000000000000000000000002000000010"
      + "00000000000000000003070101070101070101FF52000C000000010104040400"
      + "01FF5C00100058585858585858585858585858FF90000A0000000000000001FF"
      + "93C7DA0607170FC7DA060B47B4C7DA0609F6B7C1F2028FA80A1F38300B8F0171"
      + "0BFF7FA3EA039F68180BDAF30C0053C7D4053ED0300B91091D67C1C1C3E40B0C"
      + "30159B7B0B2AA7980B147B8893EA07147B8837776F7FC3E00E3E708015867F0C"
      + "19BBD5A1D221F09029C98F88614CAE6B2D2B0C2FC70B401F00A1F00A00D4A0FF"
      + "7F00CF90A060A406F6142B9E6AB908F90273D84C01CB675F2F00FFD9");
    var decoder = Ipj2VideoDecoder.Create(_Stream(32, 16));
    Assert.That(decoder.TryDecode(new CodedPacket(0, bytes), out var frame), Is.True);
    Assert.That((frame.Width, frame.Height, frame.Format), Is.EqualTo((32, 16, PixelFormat.Rgb24)));
    Assert.That(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(frame.PixelData)),
      Is.EqualTo("35ef1da01fd47dec768333d189b4ca62eac2ddea0a02fb98f5f26d879c47cc07"));
  }

  [Test]
  public void BoxedImageAndEmptyPacket() {
    var image = new Jpeg2000File { Width = 1, Height = 1, ComponentCount = 1, BitsPerComponent = 8, PixelData = [127] };
    var decoder = Ipj2VideoDecoder.Create(_Stream(1, 1));
    Assert.That(decoder.TryDecode(new CodedPacket(StreamIndex: 0, Data: Jpeg2000Writer.ToBytes(image)), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 127 }));
    Assert.That(decoder.TryDecode(new CodedPacket(StreamIndex: 0, Data: Array.Empty<byte>()), out _), Is.False);
  }

  [Test]
  public void RefusesUnknownTagAndMalformedPacket() {
    Assert.That(Ipj2VideoDecoder.Accepts(_Stream()), Is.True);
    Assert.That(Ipj2VideoDecoder.Accepts(new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MJ2C") }), Is.False);
    var decoder = Ipj2VideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(StreamIndex: 0, Data: new byte[] { 0xff, 0x4f }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(StreamIndex: 0, Data: new byte[] { 1, 2, 3 }), out _));
  }

  [Test]
  public void RejectsGeometryChange() {
    var encoder = Ipj2VideoEncoder.Create(_Stream());
    var image = new RawImage { Width = 1, Height = 1, Format = PixelFormat.Gray8, PixelData = [42] };
    Assert.Throws<InvalidDataException>(() => encoder.TryEncode(image, 0, out _));
  }

  [Test]
  public void MissingEocAndExcessiveGeometryAreRefused() {
    var image = new Jpeg2000File { Width = 1, Height = 1, ComponentCount = 1, BitsPerComponent = 8, PixelData = [127] };
    var bytes = Jpeg2000Writer.ToCodestreamBytes(image);
    var decoder = Ipj2VideoDecoder.Create(_Stream(1, 1));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, bytes[..^2]), out _));
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), uint.MaxValue);
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new CodedPacket(0, bytes), out _));
  }

  [Test]
  public void IncompleteTileAndConcatenatedCodestreamAreRefused() {
    var image = new Jpeg2000File { Width = 1, Height = 1, ComponentCount = 1, BitsPerComponent = 8, PixelData = [127] };
    var bytes = Jpeg2000Writer.ToCodestreamBytes(image);
    var decoder = Ipj2VideoDecoder.Create(_Stream(1, 1));
    var sot = bytes.AsSpan().IndexOf(new byte[] { 0xff, 0x90 });
    Assert.That(sot, Is.GreaterThan(0));
    byte[] missingTile = [.. bytes[..sot], 0xff, 0xd9];
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, missingTile), out _));
    byte[] concatenated = [.. bytes, .. bytes];
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, concatenated), out _));
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(sot + 6), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, bytes), out _));
  }

  [Test]
  public void BoxedUnsupportedColourSpaceIsRefused() {
    var image = new Jpeg2000File { Width = 1, Height = 1, ComponentCount = 1, BitsPerComponent = 8, PixelData = [127] };
    var bytes = Jpeg2000Writer.ToBytes(image);
    var colr = bytes.AsSpan().IndexOf("colr"u8);
    Assert.That(colr, Is.GreaterThan(0));
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(colr + 7), 18);
    Assert.Throws<NotSupportedException>(() => Ipj2VideoDecoder.Create(_Stream()).TryDecode(new CodedPacket(0, bytes), out _));
  }

  [Test]
  [Category("Slow")]
  public void FullHdGrayscaleRoundTrip() {
    const int width = 1920, height = 1080;
    var stream = _Stream(width, height);
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = Enumerable.Repeat((byte)127, width * height).ToArray() };
    Assert.That(Ipj2VideoEncoder.Create(stream).TryEncode(image, 0, out var packet), Is.True);
    Assert.That(Ipj2VideoDecoder.Create(stream).TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(image.PixelData));
  }

  [Test]
  public void RefusesAlphaInsteadOfDroppingIt() {
    var encoder = Ipj2VideoEncoder.Create(_Stream(1, 1));
    var image = new RawImage { Width = 1, Height = 1, Format = PixelFormat.Rgba32, PixelData = [1, 2, 3, 4] };
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(image, 0, out _));
  }

  [Test]
  public void AviPreservesCodecTagAndPacket() {
    var encoder = Ipj2VideoEncoder.Create(_Stream());
    var image = new RawImage { Width = 7, Height = 5, Format = PixelFormat.Gray8, PixelData = new byte[35] };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    var avi = AviContainer.FromBytes(VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [packet]));
    var stream = AviContainer.Streams(avi).Single();
    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("IPJ2")));
    Assert.That(Ipj2VideoDecoder.Accepts(stream), Is.True);
    Assert.That(AviContainer.ReadPackets(avi).Single().Data.ToArray(), Is.EqualTo(packet.Data.ToArray()));
  }
}
