using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Avi;
using FileFormat.Avi.Tests;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
[Category("Unit")]
public sealed class KmvcVideoCodecTests {
  private static MediaStreamInfo _Stream(int width = 8, int height = 8) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("KMVC"),
    Width = width, Height = height, BitsPerPixel = 8,
    FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
  };

  [Test]
  public void GivenSolidIntraBlock_WhenDecoded_ThenEveryIndexMatches() {
    var decoder = KmvcVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0x83, 8, 0, 42 }), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Indexed8));
    Assert.That(frame.PixelData, Is.All.EqualTo(42));
    Assert.That(frame.Palette![42 * 3], Is.EqualTo(42));
  }

  [Test]
  public void GivenIntraFrame_WhenInterCopies_ThenPreviousIndicesSurvive() {
    var decoder = KmvcVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, new byte[] { 0x83, 8, 0, 42 }), out _);
    Assert.That(decoder.TryDecode(new(0, new byte[] { 4, 8, 0x40 }), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo(42));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo(42));
  }

  [Test]
  public void GivenSplitIntra_WhenSubblocksFillAndCopy_ThenPredictionMatches() {
    var decoder = KmvcVideoDecoder.Create(_Stream());
    // Root split, first child fill, second child copy left four, third and fourth fill.
    var packet = new byte[] { 0x83, 8, 0x88, 7, 4, 9, 0, 11 };
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData[..32], Is.All.EqualTo(7));
    Assert.That(frame.PixelData[32..36], Is.All.EqualTo(9));
    Assert.That(frame.PixelData[36..40], Is.All.EqualTo(11));
  }

  [Test]
  public void GivenPaletteEvent_WhenDecoded_ThenIndicesRemainAndPaletteChanges() {
    var decoder = KmvcVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, new byte[] { 0x83, 8, 0, 1 }), out var before);
    var palette = new byte[512];
    palette[0] = 1;
    palette[1] = 127;
    palette[4] = 200;
    palette[5] = 100;
    palette[6] = 50;
    Assert.That(decoder.TryDecode(new(0, palette), out var after), Is.True);
    Assert.That(after.PixelData, Is.EqualTo(before.PixelData));
    Assert.That(after.Palette![3..6], Is.EqualTo(new byte[] { 200, 100, 50 }));
    Assert.That(before.Palette![3..6], Is.EqualTo(new byte[] { 1, 1, 1 }));
  }

  [Test]
  public void GivenTruncatedPacket_WhenRejected_ThenPreviousFrameSurvives() {
    var decoder = KmvcVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, new byte[] { 0x83, 8, 0, 42 }), out _);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0x83, 8, 0 }), out _));
    decoder.TryDecode(new(0, new byte[] { 4, 8, 0x40 }), out var frame);
    Assert.That(frame.PixelData, Is.All.EqualTo(42));
  }

  [TestCase(1, 1)]
  [TestCase(9, 11)]
  [TestCase(320, 200)]
  public void GivenRgbPicture_WhenEncoded_ThenFreshDecoderRestoresColors(int width, int height) {
    var encoder = KmvcVideoEncoder.Create(_Stream(width, height));
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)(i % 51);
    var source = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
    Assert.That(encoder.TryEncode(source, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    var decoder = KmvcVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.ToRgb24(), Is.EqualTo(pixels));
  }

  [Test]
  public void GivenOversizedGeometry_WhenCreatingCodec_ThenItIsRefused() {
    Assert.Throws<NotSupportedException>(() => KmvcVideoDecoder.Create(_Stream(1920, 1080)));
    Assert.Throws<NotSupportedException>(() => KmvcVideoEncoder.Create(_Stream(1920, 1080)));
  }

  [Test]
  public void GivenLegacyKeyAndDelta_WhenDecoded_ThenFillAndSkipWork() {
    var decoder = KmvcVideoDecoder.Create(_Stream());
    // Old intra: palette starts at 1, one RGB triplet, then an unsplit 8x8 block.
    decoder.TryDecode(new(0, new byte[] { 0x81, 1, 1, 23, 45, 67, 8, 0, 1 }), out var frame);
    Assert.That(frame.PixelData, Is.All.EqualTo(1));
    Assert.That(frame.Palette![3..6], Is.EqualTo(new byte[] { 23, 45, 67 }));
    decoder.TryDecode(new(0, new byte[] { 2, 8, 0 }), out frame);
    Assert.That(frame.PixelData, Is.All.EqualTo(1));
    decoder.TryDecode(new(0, new byte[] { 2, 8, 0x40, 2 }), out frame);
    Assert.That(frame.PixelData, Is.All.EqualTo(2));
  }

  [Test]
  public void GivenSixteenPixelRoot_WhenDecoded_ThenWholeBlockIsFilled() {
    var decoder = KmvcVideoDecoder.Create(_Stream(16, 16));
    decoder.TryDecode(new(0, new byte[] { 0x83, 16, 0, 42 }), out var frame);
    Assert.That(frame.PixelData, Is.All.EqualTo(42));
  }

  [Test]
  public void Given255ColorsWithRed127_WhenEncoded_ThenNoPaletteEntryIsLost() {
    var encoder = KmvcVideoEncoder.Create(_Stream(255, 1));
    var pixels = new byte[255 * 3];
    for (var i = 0; i < 255; ++i) {
      pixels[i * 3] = 127;
      pixels[i * 3 + 1] = (byte)i;
    }
    var source = new RawImage { Width = 255, Height = 1, Format = PixelFormat.Rgb24, PixelData = pixels };
    encoder.TryEncode(source, 0, out var packet);
    var decoder = KmvcVideoDecoder.Create(encoder.DescribeStream());
    decoder.TryDecode(packet, out var frame);
    Assert.That(frame.ToRgb24(), Is.EqualTo(pixels));
  }

  [Test]
  public void GivenAviPaletteChange_WhenDemuxedAndRemuxed_ThenItChangesOnlyTheNextPicture() {
    var bytes = AviTestContainer.Build("KMVC", 8, 8, 8, [
      [0x83, 8, 0, 1],
      [1, 1, 0, 0, 200, 100, 50, 0],
      [4, 8, 0x40],
    ]);
    var first = bytes.AsSpan().IndexOf("00dc"u8);
    var second = first + 4 + bytes.AsSpan(first + 4).IndexOf("00dc"u8);
    bytes[second + 2] = (byte)'p';
    bytes[second + 3] = (byte)'c';

    var container = AviContainer.FromBytes(bytes);
    var streams = AviContainer.Streams(container);
    var packets = AviContainer.ReadPackets(container).ToArray();
    Assert.That(packets.Length, Is.EqualTo(2));
    Assert.That(packets[1].PresentationTimestamp, Is.EqualTo(1));
    var decoder = KmvcVideoDecoder.Create(streams[0]);
    decoder.TryDecode(packets[0], out var before);
    decoder.TryDecode(packets[1], out var after);
    Assert.That(before.Palette![3..6], Is.EqualTo(new byte[] { 1, 1, 1 }));
    Assert.That(after.Palette![3..6], Is.EqualTo(new byte[] { 200, 100, 50 }));
    Assert.That(after.PixelData, Is.EqualTo(before.PixelData));

    var remux = AviContainer.FromBytes(VideoIO.Mux<AviWriter>(streams, packets));
    var repeated = AviContainer.ReadPackets(remux).ToArray();
    Assert.That(repeated.Length, Is.EqualTo(2));
    Assert.That(repeated[1].ContainerPrivateData.ToArray(), Is.EqualTo(packets[1].ContainerPrivateData.ToArray()));
  }

  [Test]
  public void GivenFourInterCopyBlocks_WhenFlagByteEndsExactly_ThenNoUnusedRefillIsRequired() {
    var decoder = KmvcVideoDecoder.Create(_Stream(32, 8));
    decoder.TryDecode(new(0, new byte[] { 0x83, 8, 0, 7, 8, 9, 10 }), out var before);
    decoder.TryDecode(new(0, new byte[] { 4, 8, 0x55 }), out var after);
    Assert.That(after.PixelData, Is.EqualTo(before.PixelData));
  }

  [Test]
  public void GivenInterMotionVector_WhenDecoded_ThenSourceIsPreviousCanvas() {
    var decoder = KmvcVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, new byte[] { 0x83, 8, 0x80, 1, 2, 3, 0, 4 }), out _);
    // Split root, first child copy +4 horizontally, second child copy -4,
    // third/fourth children fill. Eager refill follows the third child's literal.
    decoder.TryDecode(new(0, new byte[] { 4, 8, 0xA8, 0x8C, 0x84, 5, 0, 6 }), out var frame);
    Assert.That(frame.PixelData[..4], Is.All.EqualTo(2));
    Assert.That(frame.PixelData[4..8], Is.All.EqualTo(1));
    Assert.That(frame.PixelData[32..36], Is.All.EqualTo(5));
    Assert.That(frame.PixelData[36..40], Is.All.EqualTo(6));
  }

  [Test]
  public void RegistryRecognizesTheCodec() {
    Assert.That(VideoFormatRegistry.AllCodecs.Select(c => c.CodecName), Does.Contain(KmvcVideoDecoder.CodecName));
    Assert.That(VideoFormatRegistry.CanDecode(_Stream()), Is.True);
  }
}
