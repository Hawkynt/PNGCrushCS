using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

/// <summary>Compare real AVI frames with the raw matte BMPs produced by Marschall's independent extractor.</summary>
[TestFixture]
[Category("Conformance")]
public sealed class IpmaRealSampleOracleTests {
  [TestCase("LB05M03.AVI")]
  [TestCase("lripa07.avi")]
  [TestCase("27mwza00.avi")]
  [TestCase("AVI_TEST.AVI")]
  [Explicit("Requires the published sample AVIs and their extracted BMPs; set IPMA_SAMPLES.")]
  public void PublishedFrameIndicesProduceTheSameCompositedPictures(string name) {
    var root = Environment.GetEnvironmentVariable("IPMA_SAMPLES");
    if (string.IsNullOrWhiteSpace(root))
      Assert.Inconclusive("Set IPMA_SAMPLES to the directory containing sample AVIs and extracted frames.");
    var file = Path.Combine(root!, name);
    var folder = Path.Combine(root!, Path.GetFileNameWithoutExtension(name));
    if (!File.Exists(file) || !Directory.Exists(folder))
      Assert.Inconclusive($"Missing {name} or its extracted BMP directory.");

    var avi = AviContainer.FromFile(new FileInfo(file));
    var stream = AviContainer.Streams(avi).Single(IpmaVideoDecoder.Accepts);
    var decoder = IpmaVideoDecoder.Create(stream);
    var packets = AviContainer.ReadPackets(avi, stream.Index).ToArray();
    var bmps = Directory.GetFiles(folder, "frame_*.bmp").OrderBy(static p => Path.GetFileName(p), StringComparer.Ordinal).ToArray();
    Assert.That(bmps.Length, Is.EqualTo(packets.Length));
    var width = stream.Width;
    var height = stream.Height;
    var canvas = new byte[width * height * 4];
    var background = new byte[canvas.Length];
    var ip20 = stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("Ip20"));

    for (var n = 0; n < bmps.Length; ++n) {
      var bitmap = File.ReadAllBytes(bmps[n]);
      var pixelOffset = BinaryPrimitives.ReadInt32LittleEndian(bitmap.AsSpan(10));
      var paletteOffset = 14 + BinaryPrimitives.ReadInt32LittleEndian(bitmap.AsSpan(14));
      var stride = (width + 3) & ~3;
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(bitmap.AsSpan(18)), Is.EqualTo(width));
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(bitmap.AsSpan(22)), Is.EqualTo(height));
      for (var row = 0; row < height; ++row)
        for (var column = 0; column < width; ++column) {
          var index = bitmap[pixelOffset + (height - 1 - row) * stride + column];
          var at = (row * width + column) * 4;
          if (!ip20 && n == 0 || index >= 2) {
            bitmap.AsSpan(paletteOffset + index * 4, 3).CopyTo(canvas.AsSpan(at, 3));
            canvas[at + 3] = 255;
          } else if (index == 1)
            background.AsSpan(at, 4).CopyTo(canvas.AsSpan(at, 4));
        }
      if (!ip20 && n == 0)
        canvas.CopyTo(background, 0);
      Assert.That(decoder.TryDecode(packets[n], out var image), Is.True);
      Assert.That(image.PixelData, Is.EqualTo(canvas), $"{name}, frame {n}");
    }
  }
}
