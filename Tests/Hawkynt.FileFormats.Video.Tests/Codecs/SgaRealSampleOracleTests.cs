using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Native indexed pictures and RGB palette entries against FFmpeg's PAL8 output.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class SgaRealSampleOracleTests {
  [TestCase("gameover.sga")]
  [TestCase("switcht.sga")]
  [Explicit("Point SGA_SAMPLES at the Double Switch sample directory; requires the SGA container (#1240).")]
  public void EveryPictureMatchesFFmpeg(string name) {
    var directory = Environment.GetEnvironmentVariable("SGA_SAMPLES");
    if (string.IsNullOrEmpty(directory))
      Assert.Inconclusive("Set SGA_SAMPLES to the Double Switch sample directory.");
    var path = Path.Combine(directory!, name);
    Assert.That(File.Exists(path), Is.True, path);
    if (!VideoFormatRegistry.AllFormats.Any(f => f.AllExtensions.Contains(".sga")))
      Assert.Inconclusive("SGA container registration (#1240) is not present.");
    FFmpegOracle.RequireAvailable();

    var bytes = File.ReadAllBytes(path);
    var stream = VideoFormatRegistry.ReadStreams(bytes).First(s => SgaVideoDecoder.Accepts(s));
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    var (ok, detail, reference) = FFmpegOracle.TryDecodeUnscaled(path, "pal8");
    Assert.That(ok, Is.True, detail);
    var at = 0;
    var count = 0;
    foreach (var packet in VideoFormatRegistry.ReadPackets(bytes, stream.Index)) {
      if (packet.Data.IsEmpty)
        continue;
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      var length = picture.PixelData.Length;
      Assert.That(reference.Length - at, Is.GreaterThanOrEqualTo(length + 1024), $"frame {count}");
      Assert.That(reference.AsSpan(at, length).ToArray(), Is.EqualTo(picture.PixelData), $"frame {count} indices");
      at += length;
      var palette = picture.Palette!;
      for (var i = 0; i < picture.PaletteCount; ++i) {
        Assert.That(reference[at + i * 4 + 2], Is.EqualTo(palette[i * 3]), $"frame {count}, palette {i} red");
        Assert.That(reference[at + i * 4 + 1], Is.EqualTo(palette[i * 3 + 1]), $"frame {count}, palette {i} green");
        Assert.That(reference[at + i * 4], Is.EqualTo(palette[i * 3 + 2]), $"frame {count}, palette {i} blue");
      }
      at += 1024;
      ++count;
    }
    Assert.That(count, Is.GreaterThan(0));
    Assert.That(at, Is.EqualTo(reference.Length), "every oracle frame must be compared");
    TestContext.Out.WriteLine($"{name}: {count} native PAL8 pictures and RGB palette entries identical");
  }
}
