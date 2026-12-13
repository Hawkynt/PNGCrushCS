using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mlv;

/// <summary>Opt-in camera corpus, including primary files of split recordings.</summary>
[TestFixture]
public sealed class MlvRealSampleTests {
  [Test]
  [Category("ExternalTool")]
  [Category("Slow")]
  public void CameraPackedFramesMatchIndependentBayerDecode() {
    var directory = Environment.GetEnvironmentVariable("MLV_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set MLV_SAMPLES to a directory of real MLV recordings (including their numbered siblings).");
    FFmpegOracle.RequireAvailable();

    var compared = 0;
    foreach (var path in Directory.GetFiles(directory!).Where(p => Path.GetExtension(p).Equals(".mlv", StringComparison.OrdinalIgnoreCase))) {
      var file = new FileInfo(path);
      var streams = VideoFormatRegistry.ReadStreams(file);
      var stream = streams.SingleOrDefault(s => s.Kind == MediaStreamKind.Video && s.Codec == CodecTag.FromCharacters("MLVR"));
      if (stream == null)
        continue;

      var frames = VideoFormatRegistry.DecodeFrames(file, stream.Index).Take(16).Select(f => f.Image).ToArray();
      Assert.That(frames, Is.Not.Empty, path);
      var format = frames[0].CfaInfo!.Value.Pattern switch {
        RawCfaPattern.Rggb => "bayer_rggb16le",
        RawCfaPattern.Bggr => "bayer_bggr16le",
        RawCfaPattern.Grbg => "bayer_grbg16le",
        RawCfaPattern.Gbrg => "bayer_gbrg16le",
        _ => throw new InvalidDataException("Unknown CFA pattern."),
      };
      var (decoded, detail, bytes) = FFmpegOracle.TryDecodeUnscaled(path, format, frames.Length);
      Assert.That(decoded, Is.True, $"{path}: {detail}");
      var offset = 0;
      foreach (var frame in frames) {
        Assert.That(offset + frame.PixelData.Length, Is.LessThanOrEqualTo(bytes.Length), path);
        var depth = frame.CfaInfo!.Value.BitDepth;
        for (var i = 0; i < frame.PixelData.Length; i += 2) {
          var ours = BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(i));
          var expected = depth == 16 ? ours : (ushort)((ours << (16 - depth)) | (ours >> (2 * depth - 16)));
          var theirs = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + i));
          if (theirs != expected)
            Assert.Fail($"{path}: frame sample {i / 2}: expected {expected}, FFmpeg {theirs}.");
        }
        offset += frame.PixelData.Length;
        ++compared;
      }
      Assert.That(offset, Is.EqualTo(bytes.Length), path);
    }
    Assert.That(compared, Is.GreaterThan(0), "No packed MLV camera frames in the supplied directory.");
  }
}
