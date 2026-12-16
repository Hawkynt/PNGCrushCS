using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class VideoXLVideoDecoderTests {

  [TestCase("VIXL")]
  [TestCase("vixl")]
  [TestCase("PIXL")]
  [Category("Unit")]
  public void GivenVideoXLTag_RegistryCreatesDecoder(string tag) {
    var stream = Stream(8, 2, tag);
    Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.TypeOf<VideoXLVideoDecoder>());
  }

  [Test]
  [Category("Unit")]
  public void GivenTwoRows_DecodesReversedGroupsAndResetsSeeds() {
    var decoder = VideoXLVideoDecoder.Create(Stream(8, 2));
    // Display groups are stored right-to-left. First row wraps from 127 to zero.
    byte[] coded = [255, 15, 31, 64, 2, 138, 127, 132, 0, 0, 0, 0, 96, 16, 1, 0];
    Assert.That(decoder.TryDecode(new(0, coded), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv411P8));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] {
      248, 254, 0, 4, 2, 2, 130, 128, 8, 8, 8, 8, 8, 8, 8, 8,
      128, 126, 24, 24, 16, 22, 32, 32,
    }));
  }

  [Test]
  [Category("Unit")]
  public void GivenPinnacleTrailingBytes_DecodesOnlyPicture() {
    var decoder = VideoXLVideoDecoder.Create(Stream(4, 1, "PIXL"));
    Assert.That(decoder.TryDecode(new(0, new byte[12]), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[6]));
  }

  [TestCase(0)]
  [TestCase(3)]
  [Category("Unit")]
  public void GivenShortPacket_Refuses(int length) {
    var decoder = VideoXLVideoDecoder.Create(Stream(4, 1));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[length]), out _));
  }

  [TestCase(1)]
  [TestCase(5)]
  [Category("Unit")]
  public void GivenUnalignedWidth_Refuses(int width)
    => Assert.Throws<NotSupportedException>(() => VideoXLVideoDecoder.Create(Stream(width, 1)));

  internal static MediaStreamInfo Stream(int width, int height, string tag = "VIXL") => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
    Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };
}
