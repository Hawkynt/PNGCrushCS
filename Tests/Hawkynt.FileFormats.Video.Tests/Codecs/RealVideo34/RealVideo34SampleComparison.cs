using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.RealMedia;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.RealVideo34.Tests;

/// <summary>
/// Compares this decoder with FFmpeg on local RealVideo 3/4 files named by <c>RV34_SAMPLES</c>. The files are
/// commercial and stay outside the repository; without the variable the comparison is skipped.
/// </summary>
[TestFixture]
[Explicit("Needs local sample files named by RV34_SAMPLES and an FFmpeg build.")]
public sealed class RealVideo34SampleComparison {

  [Test]
  public void LocalSamples_DecodeAsFFmpegDoes() {
    var directory = Environment.GetEnvironmentVariable("RV34_SAMPLES");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("RV34_SAMPLES names no directory.");
    if (!FFmpegOracle.IsAvailable)
      Assert.Ignore("FFmpeg is not available.");

    var maxFrames = int.TryParse(Environment.GetEnvironmentVariable("RV34_FRAMES"), out var n) ? n : 60;
    var failures = new List<string>();
    foreach (var path in Directory.GetFiles(directory).Order()) {
      var line = Compare(path, maxFrames);
      TestContext.Out.WriteLine(line);
      if (!line.Contains(": identical"))
        failures.Add(line);
    }

    Assert.That(failures, Is.Empty);
  }

  internal static string Compare(string path, int maxFrames) {
    var name = Path.GetFileName(path);
    RealMediaContainer container;
    try {
      container = RealMediaContainer.FromBytes(File.ReadAllBytes(path));
    } catch (Exception e) {
      return $"{name}: container {e.GetType().Name} {e.Message}";
    }

    var streams = RealMediaContainer.Streams(container);
    var index = -1;
    for (var i = 0; i < streams.Count; ++i)
      if (RealVideo30VideoDecoder.Accepts(streams[i]) || RealVideo40VideoDecoder.Accepts(streams[i])) {
        index = i;
        break;
      }

    if (index < 0)
      return $"{name}: no RV30/RV40 stream";

    var stream = streams[index];
    IVideoFrameDecoder decoder = RealVideo30VideoDecoder.Accepts(stream)
      ? RealVideo30VideoDecoder.Create(stream)
      : RealVideo40VideoDecoder.Create(stream);

    var ours = new List<RawImage>();
    string? error = null;
    var packets = 0;
    try {
      foreach (var packet in RealMediaContainer.ReadPackets(container, index)) {
        ++packets;
        if (decoder.TryDecode(packet, out var image))
          ours.Add(image);
        if (ours.Count >= maxFrames)
          break;
      }

      if (ours.Count < maxFrames)
        ours.AddRange(decoder.Flush());
    } catch (Exception e) {
      error = $"{e.GetType().Name} at packet {packets}: {e.Message}";
    }

    var (decoded, output, pictures) = FFmpegOracle.TryDecodeUnscaled(path, "yuv420p", ours.Count == 0 ? 1 : ours.Count, tolerateDiagnostics: true);
    if (!decoded)
      return $"{name}: ffmpeg failed {output}";

    var offset = 0;
    for (var f = 0; f < ours.Count; ++f) {
      var image = ours[f];
      var size = image.PixelData.Length;
      if (offset + size > pictures.Length)
        return $"{name}: ffmpeg has only {f} frames, we {ours.Count}{(error == null ? "" : "; " + error)}";
      var expected = pictures.AsSpan(offset, size);
      var actual = image.PixelData.AsSpan();
      var mismatch = expected.CommonPrefixLength(actual);
      if (mismatch < size) {
        var lumaSize = image.Width * image.Height;
        var where = mismatch < lumaSize
          ? $"luma x{mismatch % image.Width} y{mismatch / image.Width} (mb {mismatch % image.Width / 16},{mismatch / image.Width / 16})"
          : $"chroma byte {mismatch - lumaSize}";
        var diffs = 0;
        for (var i = 0; i < size; ++i)
          if (expected[i] != actual[i])
            ++diffs;
        return $"{name} {stream.Codec} {image.Width}x{image.Height}: frame {f} differs first at {where}, {diffs} samples differ"
               + (error == null ? "" : "; " + error);
      }

      offset += size;
    }

    return $"{name} {stream.Codec}: {(error == null ? "identical" : "partial")} over {ours.Count} frames" + (error == null ? "" : "; " + error);
  }
}
