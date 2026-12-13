using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class ArrirawMxfCodecTests {
  [TestCase("AR12", "02010101", 12, 4)]
  [TestCase("AR1R", "02010102", 12, 4)]
  [TestCase("AR13", "02010103", 13, 16)]
  [Category("Unit")]
  public void PackedMxfUsesDeclaredCfaAndPacking(string tag, string suffix, int depth, int width) {
    var stream = _Stream(tag, suffix, depth, width, 2, "060E2B340401010D0E17010101040000");
    var data = new byte[width * 2 * depth / 8];
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.That(frame.CfaInfo, Is.EqualTo(new RawCfaInfo(RawCfaPattern.Rggb, depth)));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[width * 4]));
    Assert.That(ArrirawVideoEncoder.Accepts(stream), Is.False);
  }

  [TestCase("AR12", "02010101", 12)]
  [TestCase("AR1R", "02010102", 12)]
  [TestCase("AR13", "02010103", 13)]
  [Category("Unit")]
  public void PackedMxfWithoutCfaMetadataIsRefused(string tag, string suffix, int depth)
    => Assert.Throws<NotSupportedException>(() => ArrirawVideoDecoder.Create(_Stream(tag, suffix, depth, 16, 2, null)));

  [Test]
  [Category("Unit")]
  public void ContradictoryLabelsAreNotAccepted()
    => Assert.That(ArrirawVideoDecoder.Accepts(_Stream("AR12", "02010102", 12, 4, 2, null)), Is.False);

  [TestCase("AH12", "02010201", 12)]
  [TestCase("AH13", "02010202", 13)]
  [Category("Unit")]
  public void HdeMxfDispatchesToHdeHeaderValidation(string tag, string suffix, int depth) {
    var decoder = VideoFormatRegistry.CreateDecoder(_Stream(tag, suffix, depth, 4, 2, null));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[12]), out _));
  }

  private static MediaStreamInfo _Stream(string tag, string suffix, int depth, int width, int height, string? phase) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
    CodecId = "urn:smpte:ul:060e2b34.0401010d.04010201." + suffix,
    Width = width, Height = height, BitsPerPixel = depth,
    CodecPrivateData = phase is null ? Array.Empty<byte>() : Convert.FromHexString(phase),
  };
}
