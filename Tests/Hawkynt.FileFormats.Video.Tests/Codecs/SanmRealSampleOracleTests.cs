using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares every emitted native picture, including its palette, with FFmpeg.</summary>
/// <remarks>
/// Point SANM_SAMPLES at a local tree of la-san, la-snm and FATE smush samples.
/// Gzip-wrapped ZNM/SNM files are read through the production registry; only the oracle receives
/// an unpacked temporary file because FFmpeg's SMUSH demuxer expects the inner movie.
/// This test needs the native container support tracked in #1313.
/// </remarks>
[TestFixture]
[Category("Conformance")]
public sealed class SanmRealSampleOracleTests {

  [Test]
  [Explicit("Requires the SMUSH container and a local SANM_SAMPLES corpus.")]
  public void EveryNativePictureMatchesFFmpeg() {
    var directory = Environment.GetEnvironmentVariable("SANM_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set SANM_SAMPLES to the directory holding la-san, la-snm and FATE movies.");
    FFmpegOracle.RequireAvailable();

    var films = Directory.EnumerateFiles(directory!, "*", SearchOption.AllDirectories)
      .Where(static path => Path.GetExtension(path).ToLowerInvariant() is ".san" or ".snm" or ".znm" or ".anm")
      .OrderBy(static path => path, StringComparer.Ordinal).ToArray();
    Assert.That(films, Is.Not.Empty);

    foreach (var film in films) {
      var bytes = File.ReadAllBytes(film);
      var stream = VideoFormatRegistry.ReadStreams(bytes).First(static s => s.Kind == MediaStreamKind.Video);
      Assert.That(SanmVideoDecoder.Accepts(stream), Is.True, film);
      var decoder = SanmVideoDecoder.Create(stream);
      var indexed = !stream.CodecPrivateData.IsEmpty;
      var gzip = bytes.Length >= 3 && bytes[0] == 0x1F && bytes[1] == 0x8B && bytes[2] == 8;
      var oraclePath = gzip ? Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".snm") : film;
      try {
        if (gzip) {
          using var source = new MemoryStream(bytes, writable: false);
          using var input = new GZipStream(source, CompressionMode.Decompress);
          using var output = File.Create(oraclePath);
          var buffer = new byte[8192];
          int read;
          while ((read = input.Read(buffer, 0, buffer.Length)) != 0) {
            if (output.Length + read > 512L * 1024 * 1024)
              throw new InvalidDataException("Inflated SMUSH fixture exceeds the test's size limit.");
            output.Write(buffer, 0, read);
          }
        }

        var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(oraclePath, indexed ? "pal8" : "rgb565le");
        Assert.That(decoded, Is.True, $"{film}: {detail}");
        var at = 0;
        var count = 0;
        foreach (var packet in VideoFormatRegistry.ReadPackets(bytes, stream.Index)) {
          if (packet.Data.IsEmpty || !decoder.TryDecode(packet, out var picture))
            continue;

          var pixelBytes = picture.Width * picture.Height * (indexed ? 1 : 2);
          var frameBytes = pixelBytes + (indexed ? 1024 : 0);
          Assert.That(samples.Length - at, Is.GreaterThanOrEqualTo(frameBytes), $"{film}: missing oracle picture {count}");
          Assert.That(picture.Format, Is.EqualTo(indexed ? PixelFormat.Indexed8 : PixelFormat.Rgb565));
          Assert.That(picture.PixelData.AsSpan().SequenceEqual(samples.AsSpan(at, pixelBytes)), Is.True,
            $"{film}: native pixels differ in picture {count}");
          if (indexed) {
            var palette = picture.Palette!;
            Assert.That(picture.PaletteCount, Is.EqualTo(256));
            for (var entry = 0; entry < 256; ++entry) {
              var offset = at + pixelBytes + entry * 4;
              Assert.That(samples[offset], Is.EqualTo(palette[entry * 3 + 2]), $"{film}: picture {count}, palette {entry} blue");
              Assert.That(samples[offset + 1], Is.EqualTo(palette[entry * 3 + 1]), $"{film}: picture {count}, palette {entry} green");
              Assert.That(samples[offset + 2], Is.EqualTo(palette[entry * 3]), $"{film}: picture {count}, palette {entry} red");
              Assert.That(samples[offset + 3], Is.EqualTo(255), $"{film}: picture {count}, palette {entry} alpha");
            }
          }
          at += frameBytes;
          ++count;
        }
        Assert.That(count, Is.GreaterThan(0), film);
        Assert.That(at, Is.EqualTo(samples.Length), $"{film}: unequal decoded frame counts");
        TestContext.Out.WriteLine($"{film}: {count} native pictures identical");
      } finally {
        if (gzip)
          File.Delete(oraclePath);
      }
    }
  }
}
