using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Wc3Mve;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Wc3Mve;

/// <summary>Set WC3_MVE_SAMPLES to a directory with the films of samples.ffmpeg.org/game-formats/wc3-mve/ and fate-suite.ffmpeg.org/wc3movie/.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class Wc3MveRealSampleOracleTests {

  /// <summary>How many pictures of each film are encoded again; decoding goes through all.</summary>
  private const int _ENCODED_AGAIN = 120;

  private static IEnumerable<string> _Films() {
    var root = Environment.GetEnvironmentVariable("WC3_MVE_SAMPLES");
    string[] films = string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)
      ? []
      : [.. Directory.EnumerateFiles(root).Where(static p => Path.GetExtension(p).Equals(".mve", StringComparison.OrdinalIgnoreCase)).Select(static p => Path.GetFileName(p)).Order(StringComparer.Ordinal)];
    return films.Length == 0 ? [""] : films;
  }

  [TestCaseSource(nameof(_Films))]
  public void FilmsMatchFFmpegAndComeBack(string name) {
    if (name.Length == 0)
      Assert.Inconclusive("Set WC3_MVE_SAMPLES to the directory of the films.");
    FFmpegOracle.RequireAvailable();

    var path = Path.Combine(Environment.GetEnvironmentVariable("WC3_MVE_SAMPLES")!, name);
    var bytes = File.ReadAllBytes(path);
    Assert.That(VideoFormatRegistry.Detect(bytes).ToString(), Is.EqualTo("Wc3Mve"));
    var container = Wc3MveContainer.FromBytes(bytes);
    var streams = Wc3MveContainer.Streams(container);
    var packets = Wc3MveContainer.ReadPackets(container).ToArray();

    // Two samples are the start of a longer film, which their form still states; the writer states what there is.
    var written = VideoIO.Mux<Wc3MveWriter>(streams, packets);
    if (bytes.AsSpan(4, 4).SequenceEqual(written.AsSpan(4, 4)))
      Assert.That(written.AsSpan().SequenceEqual(bytes), Is.True, "written back");
    else
      Assert.That(Wc3MveContainer.ReadPackets(Wc3MveContainer.FromBytes(written)).Select(_Hash), Is.EqualTo(packets.Select(_Hash)));

    var decoder = XanWc3VideoDecoder.Create(streams[0]);
    var encoder = XanWc3VideoEncoder.Create(streams[0]);
    var checker = XanWc3VideoDecoder.Create(streams[0]);
    List<string> pictures = [];
    foreach (var packet in packets.Where(static p => p.StreamIndex == 0)) {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      pictures.Add($"{packet.PresentationTimestamp} {_Hash(picture.ToRgb24())}");
      if (pictures.Count > _ENCODED_AGAIN)
        continue;
      Assert.That(encoder.TryEncode(picture, packet.PresentationTimestamp, out var coded), Is.True);
      Assert.That(checker.TryDecode(coded, out var again), Is.True);
      Assert.That(again.PixelData.AsSpan().SequenceEqual(picture.PixelData) && again.Palette.AsSpan().SequenceEqual(picture.Palette), Is.True, "encoded again");
    }

    Assert.That(pictures, Is.EqualTo(_Hashes(path, "-map", "0:v:0", "-pix_fmt", "rgb24", "-fps_mode", "passthrough")), "pictures");
    Assert.That(packets.Where(static p => p.StreamIndex == 1).Select(static p => $"{p.PresentationTimestamp / 1470} {_Hash(p)}"),
      Is.EqualTo(_Hashes(path, "-map", "0:a:0", "-c", "copy")), "sound");
  }

  private static string _Hash(CodedPacket packet) => _Hash(packet.Data.Span);

  private static string _Hash(ReadOnlySpan<byte> data) => Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant();

  private static string[] _Hashes(string path, params string[] arguments)
    => [.. Encoding.ASCII.GetString(Wc3MveFilms.AskFFmpeg(path, [.. arguments, "-f", "framemd5"])).Split('\n')
      .Where(static l => l.Length > 0 && l[0] != '#').Select(static l => l.Split(',')).Select(static f => $"{f[2].Trim()} {f[^1].Trim()}")];
}
