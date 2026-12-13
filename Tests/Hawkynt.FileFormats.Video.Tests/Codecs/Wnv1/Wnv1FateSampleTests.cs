using System;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.Wnv1;

/// <summary>
/// Decodes the FATE <c>wnv1-codec.avi</c> with this package's decoder and requires every picture to
/// match ffmpeg's own <c>yuv422p</c> decode of the same file, byte for byte.
/// </summary>
/// <remarks>
/// This is the measurement the decoder's correctness rests on against the real world, and it cannot
/// be a normal test because the evidence is a file this repository keeps no room for — every other
/// fixture here builds its bytes by hand for that reason. So it is opt-in: point <c>WNV1_SAMPLES</c>
/// at a directory holding the FATE <c>wnv1-codec.avi</c> and it runs over every <c>.avi</c> in it.
/// <para/>
/// The comparison is against ffmpeg rather than against constants because the FATE film is not built
/// from values known without a decoder — it is ordinary picture content — so the honest oracle is
/// ffmpeg's own decode of the very same packets. A decoder that mis-assigns the codes, mis-orders the
/// macropixel's four samples, breaks a prediction chain, mis-reads the escape's payload or the
/// picture's shift lands on different samples and fails here, which is the point of running the real
/// file rather than only hand-built packets.
/// </remarks>
[TestFixture]
[Category("Conformance")]
public sealed class Wnv1FateSampleTests {

  /// <summary>Where <c>WNV1_SAMPLES</c> points when the FATE film is available to check against.</summary>
  private const string _SAMPLES_VARIABLE = "WNV1_SAMPLES";

  [Test]
  [Explicit("Needs the FFmpeg FATE wnv1 sample; point WNV1_SAMPLES at a directory holding one.")]
  public void EveryPictureOfTheFateWnv1FilesMatchesFFmpegsDecode() {
    var directory = Environment.GetEnvironmentVariable(_SAMPLES_VARIABLE);
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive($"Set {_SAMPLES_VARIABLE} to a directory holding the FATE wnv1 .avi files.");

    FFmpegOracle.RequireAvailable();

    var films = Directory.GetFiles(directory!, "*.avi", SearchOption.AllDirectories)
      .Concat(Directory.GetFiles(directory!, "*.AVI", SearchOption.AllDirectories))
      .Distinct(StringComparer.OrdinalIgnoreCase)
      .OrderBy(static path => path, StringComparer.Ordinal)
      .ToList();

    Assert.That(films, Is.Not.Empty, $"{_SAMPLES_VARIABLE} names a directory with no .avi files in it.");

    foreach (var film in films)
      DecodeAndCompare(film);
  }

  private static void DecodeAndCompare(string path) {
    var name = Path.GetFileName(path);
    var container = AviContainer.FromFile(new FileInfo(path));
    var streams = AviContainer.Streams(container);
    var videoIndex = -1;
    MediaStreamInfo? video = null;
    for (var i = 0; i < streams.Count; ++i)
      if (streams[i].Kind == MediaStreamKind.Video) {
        videoIndex = i;
        video = streams[i];
        break;
      }

    Assert.That(video, Is.Not.Null, $"{name} should carry a video stream");

    var packets = AviContainer.ReadPackets(container, videoIndex).ToList();
    Assert.That(packets, Is.Not.Empty, $"{name} carries no pictures");

    var frameBytes = video!.Width * video.Height * 2;
    var (decoded, output, groundTruth) = FFmpegOracle.TryDecodePicturesAs(
      path, video.Width, video.Height, packets.Count, "yuv422p", frameBytes);
    Assert.That(decoded, Is.True, $"{name}: {output}");

    for (var i = 0; i < packets.Count; ++i) {
      var decoder = VideoFormatRegistry.CreateDecoder(video);
      Assert.That(decoder.TryDecode(packets[i], out var frame), Is.True, $"{name} frame {i} did not decode");
      Assert.Multiple(() => {
        Assert.That(frame.Width, Is.EqualTo(video.Width), $"{name} frame {i}");
        Assert.That(frame.Height, Is.EqualTo(video.Height), $"{name} frame {i}");
        Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8), $"{name} frame {i}");
        Assert.That(frame.PixelData,
          Is.EqualTo(groundTruth.AsSpan(i * frameBytes, frameBytes).ToArray()),
          $"{name} frame {i}");
      });
    }

    TestContext.Progress.WriteLine($"{name}: {packets.Count} frame(s) match ffmpeg");
  }
}