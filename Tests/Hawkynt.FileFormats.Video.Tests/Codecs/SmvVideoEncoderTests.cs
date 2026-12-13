using System;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class SmvVideoEncoderTests {

  private static MediaStreamInfo _Stream(int width, int height, byte[] extra) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = SmvVideoEncoder.Codec, Width = width, Height = height,
    TimeBase = new Rational(1, 15), FrameRate = new Rational(15, 1), CodecPrivateData = extra,
  };

  [Test]
  [Category("Unit")]
  public void PartialGroup_FlushesOnlyVisiblePicturesAndRejectsTimestampGaps() {
    var encoder = SmvVideoEncoder.Create(_Stream(8, 8, [3, 0, 0, 0]));
    var frame = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] };
    Assert.That(encoder.TryEncode(frame, 0, out _), Is.False);
    Assert.That(() => encoder.TryEncode(frame, 2, out _), Throws.TypeOf<InvalidDataException>());
    Assert.That(encoder.TryEncode(frame, 1, out _), Is.False);
    var packets = encoder.Flush().ToArray();
    Assert.That(packets.Length, Is.EqualTo(2));
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
    Assert.That(packets[0].Data.Equals(packets[1].Data), Is.True);
    Assert.That(encoder.Flush(), Is.Empty);
  }

  [Test]
  [Category("Unit")]
  public void FullHdFrame_RoundTripsWithinLossyTolerance() {
    const int width = 1920, height = 1080;
    var encoder = SmvVideoEncoder.Create(_Stream(width, height, [1, 0, 0, 0]));
    var pixels = new byte[width * height * 3];
    pixels.AsSpan().Fill(96);
    var frame = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
    Assert.That(encoder.TryEncode(frame, 0, out var packet), Is.True);
    var decoder = SmvVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That((decoded.Width, decoded.Height), Is.EqualTo((width, height)));
    var rgb = decoded.ToRgb24();
    Assert.That(rgb.Length, Is.EqualTo(pixels.Length));
    Assert.That(rgb.All(static value => value is >= 88 and <= 104), Is.True);
  }
}
