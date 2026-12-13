using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;
using Hawkynt.FileFormats.Video.Tests.Codecs;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// The measurement that ties the Fraps encoder to the format itself and not only to the decoder
/// beside it: a decoder and an encoder written from the same reading of a format agree with each
/// other whether or not that reading is right, so the pictures the encoder writes are muxed into an
/// AVI, handed to ffmpeg, and ffmpeg's <c>bgr24</c> output is compared sample for sample against the
/// pictures that went in.
/// </summary>
/// <remarks>
/// The shared oracle test only asks whether ffmpeg can find a first frame in what an encoder writes;
/// this asks the stronger question — whether every picture comes back exactly — because a bitstream
/// whose codewords were laid down in the wrong order would still yield a first frame to a decoder
/// rebuilding the same wrong tree, and only the pixels say whether the picture survived.
/// </remarks>
[TestFixture]
public sealed class FrapsVideoEncoderFfmpegTests {

  /// <summary>
  /// Opt-in: starts ffmpeg over the clips written here. Run it to re-measure the encoder against
  /// FFmpeg; it needs nothing but an ffmpeg on the path.
  /// </summary>
  /// <remarks>
  /// Five geometries — including a 17x13 that is neither a multiple of eight nor of two, and a 1x1 —
  /// each a six-picture sequence of noise, patches, shifts and a frame identical to the one before,
  /// which is the content the deltas are meant to shrink and the content that proves they do not lose
  /// a sample. Every picture is compared byte for byte.
  /// </remarks>
  [Test]
  [Category("Conformance")]
  [Explicit("Starts ffmpeg over the clips written here; run it to re-measure the encoder against FFmpeg.")]
  public void EveryPictureTheEncoderWritesComesBackFromFFmpegByteForByte() {
    FFmpegOracle.RequireAvailable();
    var scratch = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "fraps-measure");
    Directory.CreateDirectory(scratch);

    var failures = new List<string>();
    var total = 0;
    var identical = 0;
    foreach (var (width, height) in new[] { (64, 48), (100, 60), (320, 240), (17, 13), (1, 1) }) {
      var pictures = LosslessEncoderPictures.Sequence(width, height, PixelFormat.Bgr24, 6, seed: width * 31 + height);
      var encoder = FrapsVideoEncoder.Create(new MediaStreamInfo {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("FPS1"),
        Handler = CodecTag.FromCharacters("FPS1"),
        Width = width,
        Height = height,
        BitsPerPixel = 24,
        TimeBase = new Rational(1, 25),
        FrameRate = new Rational(25, 1),
      });

      var packets = new List<CodedPacket>();
      foreach (var (picture, i) in pictures.Select((p, i) => (p, i))) {
        Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
        packets.Add(packet);
      }

      var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
      var aviPath = Path.Combine(scratch, $"clip-{width}x{height}.avi");
      File.WriteAllBytes(aviPath, avi);

      var (decoded, output, samples) = FFmpegOracle.TryDecodeUnscaled(aviPath, "bgr24", pictures.Length);
      total += pictures.Length;
      if (!decoded) {
        failures.Add($"{width}x{height}: ffmpeg would not decode it: {output.Trim().Split('\n')[0]}");
        continue;
      }

      var frameBytes = width * height * 3;
      var line = $"{width}x{height}: {pictures.Length} pictures";
      if (samples.Length != pictures.Length * frameBytes)
        line += $", and ffmpeg produced {samples.Length} bytes where {pictures.Length * frameBytes} were expected";

      var firstDifference = -1;
      for (var i = 0; i < pictures.Length && firstDifference < 0; ++i) {
        if (i * frameBytes + frameBytes > samples.Length) {
          firstDifference = i;
          break;
        }

        var slice = samples.AsSpan(i * frameBytes, frameBytes);
        var expected = pictures[i].PixelData!;
        for (var b = 0; b < frameBytes; ++b)
          if (expected[b] != slice[b]) {
            line += $", and picture {i} differs from ffmpeg's at byte {b} of {frameBytes}";
            firstDifference = i;
            break;
          }
      }

      if (firstDifference >= 0 || samples.Length != pictures.Length * frameBytes)
        failures.Add(line);
      else {
        identical += pictures.Length;
        TestContext.Out.WriteLine(line);
      }
    }

    TestContext.Out.WriteLine($"{identical} of {total} pictures byte-identical to ffmpeg");
    Assert.That(failures, Is.Empty, string.Join("\n", failures));
  }
}