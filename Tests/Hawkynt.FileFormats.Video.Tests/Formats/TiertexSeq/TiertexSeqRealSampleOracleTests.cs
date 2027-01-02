using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.TiertexSeq;

namespace Hawkynt.FileFormats.Video.Tests.Formats.TiertexSeq;

/// <summary>Set TIERTEX_SEQ_SAMPLES to the directory of the films from samples.ffmpeg.org/game-formats/tiertex_seq/.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class TiertexSeqRealSampleOracleTests {

  [Test]
  public void FilmsMatchFFmpegAndComeBackByteForByte() {
    var root = Environment.GetEnvironmentVariable("TIERTEX_SEQ_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set TIERTEX_SEQ_SAMPLES to the directory of the Flashback films.");
    FFmpegOracle.RequireAvailable();
    var paths = Directory.GetFiles(root!, "*.seq");
    Assert.That(paths, Is.Not.Empty);

    foreach (var path in paths) {
      var name = Path.GetFileName(path);
      var bytes = File.ReadAllBytes(path);
      Assert.That(VideoFormatRegistry.Detect(bytes).ToString(), Is.EqualTo("TiertexSeq"), name);
      Assert.That(VideoFormatRegistry.Detect(new FileInfo(path)).ToString(), Is.EqualTo("TiertexSeq"), name);
      var container = TiertexSeqContainer.FromBytes(bytes);
      var streams = TiertexSeqContainer.Streams(container);
      var packets = TiertexSeqContainer.ReadPackets(container).ToArray();
      Assert.That(VideoIO.Mux<TiertexSeqWriter>(streams, packets).AsSpan().SequenceEqual(bytes), Is.True, $"{name}: written back");

      var decoder = TiertexSeqVideoDecoder.Create(streams[0]);
      var checker = TiertexSeqVideoDecoder.Create(streams[0]);
      var encoder = TiertexSeqVideoEncoder.Create(streams[0]);
      var (pictures, times, given, coded) = (new StringBuilder(), new StringBuilder(), 0L, 0L);
      foreach (var packet in packets.Where(static p => p.StreamIndex == 0)) {
        Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
        pictures.Append(Convert.ToHexString(MD5.HashData(picture.ToRgb24())).ToLowerInvariant()).Append('\n');
        times.Append(packet.PresentationTimestamp).Append('\n');
        Assert.That(encoder.TryEncode(picture, packet.PresentationTimestamp, out var again), Is.True);
        Assert.That(checker.TryDecode(again, out var shown), Is.True);
        Assert.That(shown.PixelData.AsSpan().SequenceEqual(picture.PixelData), Is.True, $"{name}: encoded again at {packet.PresentationTimestamp}");
        (given, coded) = (given + packet.Data.Length, coded + again.Data.Length);
      }

      Assert.That(coded, Is.LessThanOrEqualTo(given), $"{name}: size");
      var lines = Encoding.ASCII.GetString(TiertexSeqFilms.Ask(path, "-map", "0:v:0", "-fps_mode", "passthrough", "-pix_fmt", "rgb24", "-f", "framemd5"))
        .Split('\n').Where(static l => l.Length > 0 && l[0] != '#').Select(static l => l.Split(',')).ToArray();
      Assert.That(pictures.ToString(), Is.EqualTo(string.Concat(lines.Select(static l => l[^1].Trim() + "\n"))), $"{name}: pictures");
      Assert.That(times.ToString(), Is.EqualTo(string.Concat(lines.Select(static l => l[2].Trim() + "\n"))), $"{name}: times");
      var sound = packets.Where(static p => p.StreamIndex == 1).SelectMany(static p => p.Data.ToArray()).ToArray();
      Assert.That(sound.AsSpan().SequenceEqual(TiertexSeqFilms.Ask(path, "-map", "0:a:0", "-f", "s16be")), Is.True, $"{name}: sound");
    }
  }
}
