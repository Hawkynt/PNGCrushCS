using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.CreatureShockAvs;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class CreatureShockAvsVideoEncoderTests {
  internal static RawImage Picture(byte red = 255) {
    var pixels = new byte[318 * 198 * 3];
    for (var y = 0; y < 198; ++y)
      for (var x = 0; x < 318; ++x)
        pixels[(y * 318 + x) * 3] = x % 3 == 1 ? red : (byte)0;
    return new() { Width = 318, Height = 198, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  [Test]
  public void GivenRepresentablePicturesWhenEncodedThenEachIsIndependentlyDecodable() {
    var encoder = CreatureShockAvsVideoEncoder.Create(CreatureShockAvsVideoDecoderTests.Stream);
    foreach (var source in new[] { Picture(), Picture(65) }) {
      Assert.That(encoder.TryEncode(source, 0, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.True);
      var decoder = CreatureShockAvsVideoDecoder.Create(encoder.DescribeStream());
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      Assert.That(frame.ToRgb24(), Is.EqualTo(source.PixelData));
    }
  }

  [Test]
  public void GivenUnrepresentableColourWhenEncodedThenItIsRefused() {
    var encoder = CreatureShockAvsVideoEncoder.Create(CreatureShockAvsVideoDecoderTests.Stream);
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(Picture(1), 0, out _));
  }

  [Test]
  public void GivenEncodedPacketWhenMuxedThenNativeReaderAndRegistryRecognizeIt() {
    var encoder = CreatureShockAvsVideoEncoder.Create(CreatureShockAvsVideoDecoderTests.Stream);
    var writer = CreatureShockAvsWriter.Create([encoder.DescribeStream()], VideoMetadata.Empty);
    encoder.TryEncode(Picture(), 0, out var packet);
    writer.WritePacket(packet);
    var bytes = writer.Finish();
    Assert.That(CreatureShockAvsContainer.MatchesSignature(bytes), Is.True);
    Assert.That(CreatureShockAvsContainer.MatchesSignature("AVX "u8), Is.Not.True);
    Assert.That(CreatureShockAvsContainer.MatchesSignature("AVS "u8), Is.Not.True);
    Assert.That(CreatureShockAvsContainer.MatchesSignature("AviSource"u8), Is.Not.True);
    Assert.That(VideoFormatRegistry.Detect(bytes).ToString(), Is.EqualTo("CreatureShockAvs"));
    var container = CreatureShockAvsContainer.FromBytes(bytes);
    var stream = CreatureShockAvsContainer.Streams(container).Single();
    Assert.That(stream.DeclaredFrameCount, Is.EqualTo(1));
    var read = CreatureShockAvsContainer.ReadPackets(container).Single();
    Assert.That(read.Data.ToArray(), Is.EqualTo(packet.Data.ToArray()));
    Assert.That(CreatureShockAvsVideoDecoder.Create(stream).TryDecode(read, out var decoded), Is.True);
    Assert.That(decoded.ToRgb24(), Is.EqualTo(Picture().PixelData));
  }
}
