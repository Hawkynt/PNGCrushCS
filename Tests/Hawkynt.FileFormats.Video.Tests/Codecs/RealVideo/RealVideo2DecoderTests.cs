using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.RealVideo.Tests;

[TestFixture]
public sealed class RealVideo2DecoderTests {

  /// <summary>Bitstream version 2.1 (micro 3), no size table, short vectors: what FFmpeg's muxer writes.</summary>
  private static readonly byte[] _Version21 = [0, 0, 0, 8, 0x20, 0x10, 0x30, 0x01];

  /// <summary>Bitstream version 2.2 (micro 1), a three-entry size table, as RealProducer writes.</summary>
  private static readonly byte[] _Version22 = [0x01, 0x01, 0x98, 0x38, 0x20, 0x20, 0x10, 0x02, 0x20, 0x18];

  internal static MediaStreamInfo Stream(string code = "RV20", int width = 64, int height = 48, byte[]? privateData = null)
    => new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters(code),
      Width = width,
      Height = height,
      TimeBase = new(1, 1000),
      CodecPrivateData = privateData ?? _Version21,
    };

  [TestCase("RV20")]
  [TestCase("RVTR")]
  [TestCase("rv20")]
  [Category("Unit")]
  public void ItTakesTheCodesRealVideoTwoIsNamedBy(string code) {
    Assert.That(RealVideo2Decoder.Accepts(Stream(code)), Is.True);
    Assert.That(VideoFormatRegistry.CanDecode(Stream(code)), Is.True);
  }

  [TestCase("RV10")]
  [TestCase("RV30")]
  [TestCase("RV40")]
  [Category("Unit")]
  public void OtherGenerationsAreNotTaken(string code)
    => Assert.That(RealVideo2Decoder.Accepts(Stream(code)), Is.False);

  [Test]
  [Category("Unit")]
  public void ASoundStreamIsNotTaken()
    => Assert.That(RealVideo2Decoder.Accepts(new() { Index = 0, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("RV20") }), Is.False);

  [Test]
  [Category("Unit")]
  public void PrivateDataTooShortForTheVersion_IsRefused()
    => Assert.Throws<NotSupportedException>(() => RealVideo2Decoder.Create(Stream(privateData: [0, 0, 0, 8])));

  [Test]
  [Category("Unit")]
  public void AVersionOfAnotherGeneration_IsRefused()
    => Assert.Throws<NotSupportedException>(
      () => RealVideo2Decoder.Create(Stream(privateData: [0, 0, 0, 8, 0x30, 0x20, 0, 0x01])));

  [TestCase(0, 48)]
  [TestCase(64, 0)]
  [TestCase(-16, 48)]
  [TestCase(65535, 65535)]
  [TestCase(int.MaxValue, int.MaxValue)]
  [Category("Unit")]
  public void AnAbsurdSize_IsRefusedBeforeAnythingIsAllocated(int width, int height) {
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<NotSupportedException>(() => RealVideo2Decoder.Create(Stream(width: width, height: height)));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void TheSizeTableIsAccepted() {
    var decoder = RealVideo2Decoder.Create(Stream(width: 320, height: 240, privateData: _Version22));
    Assert.That(decoder, Is.Not.Null);
  }

  [Test]
  [Category("Unit")]
  public void AnEmptyPacketGivesNoPicture() {
    var decoder = RealVideo2Decoder.Create(Stream());
    Assert.That(decoder.TryDecode(new CodedPacket(0, ReadOnlyMemory<byte>.Empty), out _), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void AFlatIntraPictureDecodesFlat() {
    var (stream, packets) = RealVideo2EncoderTests.Encode(64, 48, 1, static (_, _, _) => 90);
    var decoder = RealVideo2Decoder.Create(stream);

    Assert.That(decoder.TryDecode(packets[0], out var picture), Is.True);
    var luma = picture.PixelData.AsSpan(0, 64 * 48).ToArray();
    Assert.Multiple(() => {
      Assert.That(picture.Width, Is.EqualTo(64));
      Assert.That(picture.Height, Is.EqualTo(48));
      Assert.That(picture.Format, Is.EqualTo(PixelFormat.Yuv420P8));
      Assert.That(luma.Distinct().ToArray(), Is.EqualTo(new byte[] { 90 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void APredictedPictureWithoutAReference_IsRefused() {
    var (stream, packets) = RealVideo2EncoderTests.Encode(64, 48, 2, RealVideo2EncoderTests.Moving);
    var decoder = RealVideo2Decoder.Create(stream);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(packets[1], out _));
  }

  [Test]
  [Category("Unit")]
  public void ATruncatedPicture_IsRefused() {
    var (stream, packets) = RealVideo2EncoderTests.Encode(64, 48, 1, RealVideo2EncoderTests.Moving);
    var whole = packets[0].Data.ToArray();
    for (var length = 1; length < whole.Length; length += Math.Max(1, whole.Length / 16)) {
      var decoder = RealVideo2Decoder.Create(stream);
      var cut = whole.AsMemory(0, length);
      Assert.Throws<InvalidDataException>(
        () => decoder.TryDecode(new CodedPacket(0, cut, FragmentOffsets: [0]), out _), $"cut at {length}");
    }
  }

  [Test]
  [Category("Unit")]
  public void ForeignBytes_AreRefusedOrDecodeWithoutRunningAway() {
    var stream = Stream();
    var random = new Random(1125);
    for (var trial = 0; trial < 200; ++trial) {
      var bytes = new byte[random.Next(1, 400)];
      random.NextBytes(bytes);
      var decoder = RealVideo2Decoder.Create(stream);
      try {
        decoder.TryDecode(new CodedPacket(0, bytes, FragmentOffsets: [0]), out _);
      } catch (InvalidDataException) {
      }
    }
  }

  [Test]
  [Category("Unit")]
  public void ASliceTableThatPointsPastThePicture_IsRefused() {
    var (stream, packets) = RealVideo2EncoderTests.Encode(64, 48, 1, RealVideo2EncoderTests.Moving);
    var decoder = RealVideo2Decoder.Create(stream);
    var broken = packets[0] with { FragmentOffsets = [0, packets[0].Data.Length + 10] };
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(broken, out _));
  }
}
