using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.H263.Tests;

[TestFixture]
[Category("Unit")]
public sealed class IntelH263VideoCodecTests {

  [TestCase(128, 96)]
  [TestCase(68, 52)]
  [TestCase(4, 4)]
  public void GivenI263_WhenEncodingAndDecoding_ThenTheTagAndGeometrySurvive(int width, int height) {
    var stream = _Stream(width, height);
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
    Assert.That(VideoFormatRegistry.CanEncode(stream), Is.True);
    var encoder = IntelH263VideoEncoder.Create(stream);
    var described = encoder.DescribeStream();
    Assert.That(described.Codec, Is.EqualTo(stream.Codec));
    Assert.That(described.Handler, Is.EqualTo(stream.Codec));
    var decoder = IntelH263VideoDecoder.Create(described);
    var pixels = new byte[width * height * 3 / 2];
    pixels.AsSpan().Fill(128);
    var source = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels };
    for (var index = 0; index < 2; ++index) {
      Assert.That(encoder.TryEncode(source, index, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.EqualTo(index == 0));
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      Assert.That(picture.Width, Is.EqualTo(width));
      Assert.That(picture.Height, Is.EqualTo(height));
      Assert.That(picture.PixelData, Is.All.InRange((byte)127, (byte)129));
    }
    Assert.That(encoder.Flush(), Is.Empty);
  }

  [TestCase(true, false)]
  [TestCase(false, true)]
  [TestCase(true, true)]
  public void GivenOptionalMotionModes_WhenDecodingZeroVectorPrediction_ThenTheReferenceIsPreserved(bool unrestricted, bool advanced) {
    var decoder = IntelH263VideoDecoder.Create(_Stream(128, 96));
    var intra = new H263TestStream().PictureHeader(1).FlatIntraMacroblocks(48, 96).ToArray();
    Assert.That(decoder.TryDecode(new CodedPacket(0, intra), out var reference), Is.True);
    var predicted = new H263TestStream().PictureHeader(1, isIntra: false,
      unrestrictedMotionVectors: unrestricted, advancedPrediction: advanced);
    predicted.Coded().Code(advanced ? H263TestStream.InterMacroblockWithFourVectors : H263TestStream.InterMacroblock)
      .Code("11").Code(advanced ? "11111111" : "11").NotCodedMacroblocks(47);
    Assert.That(decoder.TryDecode(new CodedPacket(0, predicted.ToArray()), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(reference.PixelData));
  }

  [Test]
  public void GivenAnIndependentIntelExtendedHeader_WhenDecoding_ThenTheCustomSizeIsUsed() {
    var decoder = IntelH263VideoDecoder.Create(_Stream(20, 12));
    // Intel EPTYPE is after the baseline picture flags. Its width and height are both (n+1)*4.
    var data = new H263TestStream().Bits(0x20, 22).Bits(3, 8).Code("10000 111 00000")
      .Code("110 0000000000 00001").Bits(1, 4).Bits(4, 9).Bits(1, 1).Bits(2, 9)
      .Bits(8, 5).Code("00").FlatIntraMacroblocks(2, 96).ToArray();
    Assert.That(decoder.TryDecode(new CodedPacket(0, data), out var frame), Is.True);
    Assert.That((frame.Width, frame.Height), Is.EqualTo((20, 12)));
    Assert.That(frame.PixelData.Length, Is.EqualTo(20 * 12 * 3 / 2));
    Assert.That(frame.PixelData[0], Is.EqualTo(96));
  }

  [Test]
  public void GivenAReference_WhenDummyOrEmptyPacketArrives_ThenThePictureRepeats() {
    var decoder = IntelH263VideoDecoder.Create(_Stream(128, 96));
    var data = new H263TestStream().PictureHeader(1).FlatIntraMacroblocks(48, 255).ToArray();
    Assert.That(decoder.TryDecode(new CodedPacket(0, data), out var original), Is.True);
    foreach (var dummy in new[] { Array.Empty<byte>(), new byte[8] }) {
      Assert.That(decoder.TryDecode(new CodedPacket(0, dummy), out var repeated), Is.True);
      Assert.That(repeated.PixelData, Is.EqualTo(original.PixelData));
    }
  }

  [TestCase(0, 1, "SAC")]
  public void GivenUnsupportedPictureFlags_WhenDecoding_ThenTheModeIsNamed(int pb, int sac, string name) {
    var decoder = IntelH263VideoDecoder.Create(_Stream(128, 96));
    var bytes = new H263TestStream().PictureHeader(1, isIntra: false, pbFrames: pb != 0, arithmeticCoding: sac != 0)
      .Bits(0, 32).Bits(0, 32).ToArray();
    Assert.That(Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new CodedPacket(0, bytes), out _))!.Message,
      Does.Contain(name));
  }

  [TestCase(false)]
  [TestCase(true)]
  public void GivenPbMacroblocks_WhenDecoding_ThenThePReferenceSurvives(bool extended) {
    var decoder = IntelH263VideoDecoder.Create(_Stream(128, 96));
    var intra = new H263TestStream().PictureHeader(1).FlatIntraMacroblocks(48, 96).ToArray();
    Assert.That(decoder.TryDecode(new CodedPacket(0, intra), out var reference), Is.True);
    var pb = new H263TestStream().Bits(0x20, 22).Bits(2, 8).Code("10000")
      .Bits(extended ? 7 : 1, 3).Code("10001");
    if (extended)
      pb.Code("001 0000100000 00001");
    pb.Bits(8, 5).Bits(0, 1).Bits(1, 3).Bits(0, 2).Bits(0, 1);
    // Coded P macroblock with MODB: CBPB present, one B vector difference, one coded B block.
    pb.Coded().Code("1").Code(extended ? "110" : "11").Bits(32, 6)
      .Code("11").Code("11").Code("11").Code("01110").NotCodedMacroblocks(47);
    Assert.That(decoder.TryDecode(new CodedPacket(0, pb.ToArray()), out var frame), Is.True);
    Assert.That(frame.PixelData[0], Is.EqualTo(100), "BQUANT=10 gives a rounded DC residual of four");
    Assert.That(frame.PixelData[8], Is.EqualTo(96));
    Assert.That(decoder.TryDecode(new CodedPacket(0, Array.Empty<byte>()), out var dropped), Is.True);
    Assert.That(dropped.PixelData, Is.EqualTo(frame.PixelData), "drop repeats B, not the reference");
    Assert.That(decoder.TryDecode(new CodedPacket(0, new byte[8]), out var p), Is.True);
    Assert.That(p.PixelData, Is.EqualTo(reference.PixelData));
    var next = new H263TestStream().PictureHeader(1, isIntra: false).NotCodedMacroblocks(48).ToArray();
    Assert.That(decoder.TryDecode(new CodedPacket(0, next), out var after), Is.True);
    Assert.That(after.PixelData, Is.EqualTo(reference.PixelData));
  }

  [Test]
  public void GivenPbWithoutDummy_WhenFlushing_ThenTheFinalPIsReturned() {
    var decoder = IntelH263VideoDecoder.Create(_Stream(128, 96));
    var intra = new H263TestStream().PictureHeader(1).FlatIntraMacroblocks(48, 96).ToArray();
    Assert.That(decoder.TryDecode(new CodedPacket(0, intra), out _), Is.True);
    var pb = new H263TestStream().Bits(0x20, 22).Bits(2, 8).Code("10000 001 10001")
      .Bits(8, 5).Bits(0, 1).Bits(1, 3).Bits(0, 2).Bits(0, 1).NotCodedMacroblocks(48).ToArray();
    Assert.That(decoder.TryDecode(new CodedPacket(0, pb), out _), Is.True);
    var tail = System.Linq.Enumerable.ToArray(decoder.Flush());
    Assert.That(tail.Length, Is.EqualTo(1));
    Assert.That(tail[0].PixelData[0], Is.EqualTo(96));
    Assert.That(decoder.Flush(), Is.Empty);
  }

  [Test]
  public void GivenDeblocking_WhenDecodingAnIntraEdge_ThenTheFilteredPictureBecomesTheReference() {
    var decoder = IntelH263VideoDecoder.Create(_Stream(32, 16));
    var data = new H263TestStream().Bits(0x20, 22).Bits(0, 8).Code("10000 111 00000")
      .Code("110 0010000000 00001").Bits(1, 4).Bits(7, 9).Bits(1, 1).Bits(3, 9)
      .Bits(8, 5).Code("00").FlatIntraMacroblock(96).FlatIntraMacroblock(104).ToArray();
    Assert.That(decoder.TryDecode(new CodedPacket(0, data), out var frame), Is.True);
    Assert.That(frame.PixelData[15], Is.EqualTo(99));
    Assert.That(frame.PixelData[16], Is.EqualTo(101));
    var next = new H263TestStream().Bits(0x20, 22).Bits(1, 8).Code("10000 111 10000")
      .Code("110 0000000000 00001").Bits(1, 4).Bits(7, 9).Bits(1, 1).Bits(3, 9)
      .Bits(8, 5).Code("00").NotCodedMacroblocks(2).ToArray();
    Assert.That(decoder.TryDecode(new CodedPacket(0, next), out var predicted), Is.True);
    Assert.That(predicted.PixelData, Is.EqualTo(frame.PixelData));
  }

  [Test]
  public void GivenTruncatedPictureHeader_WhenDecoding_ThenInvalidDataIsReported() {
    var decoder = IntelH263VideoDecoder.Create(_Stream(128, 96));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, new byte[] { 0, 0, 128 }), out _));
  }

  [Test]
  public void GivenI263_WhenCreatingAFullHdEncoder_ThenTheSizeIsAccepted() {
    var stream = IntelH263VideoEncoder.Create(_Stream(1920, 1080)).DescribeStream();
    Assert.That((stream.Width, stream.Height), Is.EqualTo((1920, 1080)));
  }

  [TestCase(7, 4)]
  [TestCase(4, 5)]
  public void GivenAnUnrepresentableSize_WhenCreatingTheEncoder_ThenItIsRefused(int width, int height)
    => Assert.Throws<NotSupportedException>(() => IntelH263VideoEncoder.Create(_Stream(width, height)));

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("I263"),
    Width = width, Height = height,
  };
}
