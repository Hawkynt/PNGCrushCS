using System;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.CastlesM;

namespace Hawkynt.FileFormats.Video.Tests.Formats.CastlesM;

[TestFixture]
[Category("Unit")]
public sealed class CastlesMVideoEncoderTests {

  private static MediaStreamInfo _Stream(int width = 4, int height = 2) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("BYON"), CodecId = "byon-m",
    Width = width, Height = height, BitsPerPixel = 6,
  };

  [Test]
  public void EncoderIsRegisteredAndWritesOnlyIndependentIntraFrames() {
    var requested = _Stream();
    Assert.Multiple(() => {
      Assert.That(CastlesMVideoEncoder.Accepts(requested), Is.True);
      Assert.That(VideoFormatRegistry.CanEncode(requested), Is.True);
      Assert.That(VideoFormatRegistry.CreateEncoder(requested), Is.InstanceOf<CastlesMVideoEncoder>());
    });

    var encoder = CastlesMVideoEncoder.Create(requested);
    var picture = new RawImage {
      Width = 4, Height = 2, Format = PixelFormat.Gray8,
      PixelData = [255, 251, 255, 255, 247, 0, 255, 255],
    };
    Assert.That(encoder.TryEncode(picture, null, out var packet), Is.True);
    Assert.Multiple(() => {
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(packet.PresentationTimestamp, Is.Null);
      Assert.That(packet.DecodeTimestamp, Is.Null);
      Assert.That(packet.Data.ToArray(), Is.EqualTo(new byte[] { 0, 1, 2, 63, 0x40 }));
    });

    var file = VideoIO.Mux<CastlesMWriter>([encoder.DescribeStream()], [packet]);
    var container = CastlesMContainer.FromBytes(file);
    var stream = CastlesMContainer.Streams(container)[0];
    var decoder = CastlesMVideoDecoder.Create(stream);
    Assert.That(decoder.TryDecode(CastlesMContainer.ReadPackets(container).Single(), out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(picture.PixelData));
    Assert.That(file[14..16], Is.EqualTo(new byte[] { 0, 0 }));
  }

  [Test]
  public void EncoderRefusesGrayLevelsTheSixBitFormatCannotRepresent() {
    var encoder = CastlesMVideoEncoder.Create(_Stream());
    var picture = new RawImage {
      Width = 4, Height = 2, Format = PixelFormat.Gray8,
      PixelData = [254, 255, 255, 255, 255, 255, 255, 255],
    };
    Assert.Throws<InvalidDataException>(() => encoder.TryEncode(picture, null, out _));
  }

  [Test]
  public void EncoderDropsTimestampsAndConvertsOnlyRepresentableGrayPixels() {
    Assert.Throws<NotSupportedException>(() => CastlesMVideoEncoder.Create(_Stream(3, 2)));
    var encoder = CastlesMVideoEncoder.Create(_Stream());
    var picture = new RawImage {
      Width = 4, Height = 2, Format = PixelFormat.Gray8, PixelData = new byte[8],
    };
    Assert.That(encoder.TryEncode(picture, 1, out var timed), Is.True);
    Assert.That(timed.PresentationTimestamp, Is.Null, "The container has no timestamp field.");
    Assert.Throws<InvalidDataException>(() => encoder.TryEncode(new RawImage {
      Width = 2, Height = 4, Format = PixelFormat.Gray8, PixelData = new byte[8],
    }, null, out _));

    Assert.That(encoder.TryEncode(new RawImage {
      Width = 4, Height = 2, Format = PixelFormat.Rgb24, PixelData = new byte[24],
    }, null, out _), Is.True, "An RGB picture whose grayscale conversion is exactly black is representable.");
    var blue = new byte[24];
    for (var i = 0; i < blue.Length; i += 3)
      blue[i + 2] = byte.MaxValue;
    Assert.Throws<InvalidDataException>(() => encoder.TryEncode(new RawImage {
      Width = 4, Height = 2, Format = PixelFormat.Rgb24, PixelData = blue,
    }, null, out _));
  }
}
