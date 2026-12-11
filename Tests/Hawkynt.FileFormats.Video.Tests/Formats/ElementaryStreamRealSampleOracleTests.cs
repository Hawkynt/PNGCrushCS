using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats;

/// <summary>
/// Demuxes every real file of an elementary video stream corpus here and in ffprobe and compares the
/// stream list and the packets one for one, then remuxes it and has ffprobe read the result.
/// </summary>
/// <remarks>
/// Opt-in, like the other real-sample tests: each case names an environment variable that points at
/// a directory of films of one format. The corpora these were checked against are FFmpeg's own test
/// files — <c>fate-suite.ffmpeg.org</c> <c>vvc/</c>, <c>vvc-conformance/</c> (the JVET conformance
/// streams), <c>vc1/</c> (the SMPTE <c>SA*.vc1</c> Advanced Profile and <c>SMM*.rcv</c> Annex L
/// streams), <c>dirac/</c>, <c>av1/annexb.obu</c> and <c>mpeg4/</c> — and <c>samples.ffmpeg.org</c>
/// <c>V-codecs/h261/h261-raw/</c>, <c>V-codecs/Dirac/</c> and <c>DV-raw/</c>.
/// <para/>
/// <c>V-codecs/WVC1/rtvc1.vc1</c> is left out of the VC-1 corpus on purpose: it opens with eight bytes
/// that are no Annex E start code, and FFmpeg takes it only on the strength of its extension, with
/// a probe that scores start codes found anywhere. Content detection here does not claim it.
/// </remarks>
[TestFixture]
public sealed class ElementaryStreamRealSampleOracleTests {

  [Test]
  [Category("Conformance")]
  [TestCase("H261_SAMPLES", VideoFormat.H261Video, "h261")]
  [TestCase("M4V_SAMPLES", VideoFormat.Mpeg4Video, "m4v")]
  [TestCase("DV_SAMPLES", VideoFormat.DvVideo, "dv")]
  [TestCase("VC1_SAMPLES", VideoFormat.Vc1Video, "vc1")]
  [TestCase("RCV_SAMPLES", VideoFormat.Vc1Rcv, "vc1test")]
  [TestCase("DIRAC_SAMPLES", VideoFormat.DiracVideo, "dirac")]
  [TestCase("AV1_ANNEXB_SAMPLES", VideoFormat.Av1AnnexB, "av1")]
  [TestCase("VVC_SAMPLES", VideoFormat.VvcVideo, "vvc")]
  public void EverySample_MatchesFFprobePacketForPacketAndRemuxesIdentically(string variable, VideoFormat format, string ffmpegFormat) {
    var directory = Environment.GetEnvironmentVariable(variable);
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive($"Set {variable} to a directory holding real {format} files.");
    FFmpegOracle.RequireAvailable();
    var ffprobe = _FFprobe();

    var failures = new List<string>();
    var files = Directory.GetFiles(directory!).OrderBy(static p => p, StringComparer.Ordinal).ToList();
    Assert.That(files, Is.Not.Empty);
    var scratch = Directory.CreateTempSubdirectory("elementary-real");
    try {
      foreach (var path in files) {
        var name = Path.GetFileName(path);
        var bytes = File.ReadAllBytes(path);
        var detected = VideoFormatRegistry.Detect(bytes);
        if (detected != format) {
          failures.Add($"{name}: detected as {detected}");
          continue;
        }

        var zeroed = (byte[])bytes.Clone();
        Array.Clear(zeroed, 0, Math.Min(16, zeroed.Length));
        if (VideoFormatRegistry.Detect(zeroed) == format)
          failures.Add($"{name}: still claimed with its first 16 bytes zeroed");

        var streams = VideoFormatRegistry.ReadStreams(bytes);
        var video = streams.First(static s => s.Kind == MediaStreamKind.Video);
        var packets = VideoFormatRegistry.ReadPackets(bytes).ToList();
        var ours = packets.Where(p => p.StreamIndex == video.Index).ToList();

        var theirs = _Probe(ffprobe, ffmpegFormat, path);
        if (theirs.Width > 0 && (theirs.Width, theirs.Height) != (video.Width, video.Height))
          failures.Add($"{name}: {video.Width}x{video.Height} here, {theirs.Width}x{theirs.Height} in ffprobe");
        var ourSizes = ours.Select(static p => p.Data.Length).ToList();
        var expectedSizes = theirs.Sizes;
        if (format == VideoFormat.DvVideo && bytes.Length % ourSizes.FirstOrDefault(1) != 0 && expectedSizes.Count == ourSizes.Count + 1) {
          // A raw DV file cut mid-frame: FFmpeg hands the stump out as one more packet, this reader
          // ends at the last whole frame, as the README says.
          TestContext.Out.WriteLine($"{name}: trailing partial frame of {bytes.Length % ourSizes[0]} bytes not handed out");
          expectedSizes = expectedSizes.Take(ourSizes.Count).ToList();
        }

        var multiLayer = format == VideoFormat.VvcVideo && _HasEnhancementLayerVvc(bytes);
        if (multiLayer) {
          // FFmpeg's vvc_parser.c hands each base-layer picture out with the previous instant's
          // enhancement-layer pictures; this reader keeps an instant's layers together (H.266
          // 7.4.2.4.4). Both cover every byte, and the base layer starts as many packets.
          TestContext.Out.WriteLine($"{name}: multi-layer, {ourSizes.Count} access units here, {expectedSizes.Count} packets in ffprobe");
          if (ourSizes.Sum() != expectedSizes.Sum())
            failures.Add($"{name}: {ourSizes.Sum()} bytes in access units here, {expectedSizes.Sum()} in ffprobe's packets");
        } else if (!ourSizes.SequenceEqual(expectedSizes))
          failures.Add($"{name}: {ourSizes.Count} packets here, {expectedSizes.Count} in ffprobe, first size difference at {_FirstDifference(ourSizes, expectedSizes)} (here {_Around(ourSizes, expectedSizes)})");
        else if (theirs.Keys.Contains(false) && format != VideoFormat.DiracVideo) {
          // A demuxer that knows nothing of key frames marks every packet as one; there is
          // nothing to compare against then. FFmpeg's Dirac parser marks pictures from its
          // presentation/decode order guess rather than from the parse code, so a predicted
          // picture right after the first comes out as a key frame; this reader goes by the
          // parse code (a picture with no references is intra).
          var ourKeys = ours.Select(static p => p.IsKeyFrame).ToList();
          if (!ourKeys.SequenceEqual(theirs.Keys.Take(ourKeys.Count)))
            failures.Add($"{name}: key-frame flags differ from ffprobe's first at packet {_FirstDifference(ourKeys, theirs.Keys)}");
        }

        var remuxed = VideoFormatRegistry.Mux(format, streams, packets, VideoFormatRegistry.ReadMetadata(bytes));
        var again = VideoFormatRegistry.ReadPackets(remuxed).Where(p => p.StreamIndex == video.Index).ToList();
        if (again.Count != ours.Count || Enumerable.Range(0, ours.Count).Any(i => !again[i].Data.Span.SequenceEqual(ours[i].Data.Span)))
          failures.Add($"{name}: remux does not demux to the same packets");

        var remuxPath = Path.Combine(scratch.FullName, name);
        File.WriteAllBytes(remuxPath, remuxed);
        var reread = _Probe(ffprobe, ffmpegFormat, remuxPath);
        if (!reread.Sizes.SequenceEqual(expectedSizes))
          failures.Add($"{name}: ffprobe reads {reread.Sizes.Count} packets from our remux, {expectedSizes.Count} from the original");

        // Reported, not asserted: what the codec makes of a film is the codec's own tests' business,
        // and real films end mid-picture often enough that a strict count would test the cut.
        var decoded = "not decoded here";
        if (VideoFormatRegistry.CanDecode(video)) {
          var count = 0;
          var stopped = "";
          try {
            foreach (var _ in VideoFormatRegistry.DecodeFrames(bytes, video.Index))
              ++count;
          } catch (Exception ex) when (ex is NotSupportedException or InvalidDataException or EndOfStreamException) {
            stopped = $", then: {ex.Message}";
          }

          decoded = $"{count} pictures decoded{stopped}; ffprobe decodes {_FFprobeFrameCount(ffprobe, ffmpegFormat, path)}";
        }

        TestContext.Out.WriteLine($"{name}: {video.Width}x{video.Height}, {ours.Count} packets, {streams.Count} stream(s), {decoded}");
      }
    } finally {
      try { scratch.Delete(recursive: true); } catch { /* scratch only */ }
    }

    Assert.That(failures, Is.Empty, string.Join(Environment.NewLine, failures));
  }

  /// <summary>Whether any VCL NAL unit of an H.266 byte stream has a nuh_layer_id above zero.</summary>
  private static bool _HasEnhancementLayerVvc(byte[] data) {
    for (var i = 0; i + 4 < data.Length; ++i)
      if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1
          && (data[i + 3] & 0x3F) != 0 && (data[i + 4] >> 3) <= 11)
        return true;

    return false;
  }

  private static string _FirstDifference<T>(IReadOnlyList<T> a, IReadOnlyList<T> b) {
    var i = 0;
    while (i < a.Count && i < b.Count && EqualityComparer<T>.Default.Equals(a[i], b[i]))
      ++i;
    return i.ToString(CultureInfo.InvariantCulture);
  }

  private static string _Around(IReadOnlyList<int> ours, IReadOnlyList<int> theirs) {
    var at = int.Parse(_FirstDifference(ours, theirs), CultureInfo.InvariantCulture);
    var from = Math.Max(0, at - 1);
    return $"{string.Join(",", ours.Skip(from).Take(4))}; ffprobe {string.Join(",", theirs.Skip(from).Take(4))}";
  }

  private static int _FFprobeFrameCount(string ffprobe, string format, string path) {
    var info = new ProcessStartInfo(ffprobe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in new[] {
      "-hide_banner", "-loglevel", "error", "-f", format, "-select_streams", "v:0", "-count_frames",
      "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", path,
    })
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var errors = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    _ = errors.Result;
    return int.TryParse(output.Trim().TrimEnd(','), CultureInfo.InvariantCulture, out var frames) ? frames : -1;
  }

  private static string _FFprobe() {
    var directory = Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!;
    var name = OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";
    var path = Path.Combine(directory, name);
    if (!File.Exists(path))
      Assert.Inconclusive($"No ffprobe beside {FFmpegOracle.ExecutablePath}.");
    return path;
  }

  private static (int Width, int Height, List<int> Sizes, List<bool> Keys) _Probe(string ffprobe, string format, string path) {
    var info = new ProcessStartInfo(ffprobe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in new[] {
      "-hide_banner", "-loglevel", "error", "-f", format, "-select_streams", "v:0",
      "-show_entries", "stream=width,height:packet=size,flags", "-of", "flat", path,
    })
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var errors = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    _ = errors.Result;

    int width = 0, height = 0;
    var sizes = new List<int>();
    var keys = new List<bool>();
    foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
      var equals = line.IndexOf('=');
      if (equals < 0)
        continue;
      var key = line[..equals];
      var value = line[(equals + 1)..].Trim('"');
      if (key.EndsWith(".width", StringComparison.Ordinal))
        _ = int.TryParse(value, CultureInfo.InvariantCulture, out width);
      else if (key.EndsWith(".height", StringComparison.Ordinal))
        _ = int.TryParse(value, CultureInfo.InvariantCulture, out height);
      else if (key.StartsWith("packets.", StringComparison.Ordinal) && key.EndsWith(".size", StringComparison.Ordinal))
        sizes.Add(int.Parse(value, CultureInfo.InvariantCulture));
      else if (key.StartsWith("packets.", StringComparison.Ordinal) && key.EndsWith(".flags", StringComparison.Ordinal))
        keys.Add(value.StartsWith('K'));
    }

    return (width, height, sizes, keys);
  }
}
