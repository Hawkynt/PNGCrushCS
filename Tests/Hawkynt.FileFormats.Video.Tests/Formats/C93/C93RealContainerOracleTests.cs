using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using FileFormat.C93;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.C93;

/// <summary>
/// Set C93_SAMPLES to a directory of complete films, such as those of
/// samples.ffmpeg.org/game-formats/cyberia-c93/ and sembiance.com/fileFormatSamples/video/c93Video/.
/// </summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class C93RealContainerOracleTests {

  [Test]
  public void FilmsMatchFFmpegAndSurviveBeingWrittenAgain() {
    var directory = Environment.GetEnvironmentVariable("C93_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set C93_SAMPLES to a directory of real .c93 files.");
    FFmpegOracle.RequireAvailable();
    var films = Directory.GetFiles(directory!, "*", SearchOption.AllDirectories)
      .Where(static path => Path.GetExtension(path).Equals(".c93", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(films, Is.Not.Empty);
    var faults = new string?[films.Length];
    Parallel.For(0, films.Length, new() { MaxDegreeOfParallelism = 4 }, i => faults[i] = _Fault(films[i]));
    Assert.That(faults.OfType<string>(), Is.Empty);
  }

  /// <summary>What is wrong with one film, or null.</summary>
  private static string? _Fault(string path) {
    var name = Path.GetFileName(path);
    var bytes = File.ReadAllBytes(path);
    if (VideoFormatRegistry.Detect(bytes) != VideoFormat.C93)
      return $"{name}: not detected";

    var container = C93Container.FromBytes(bytes);
    var streams = C93Container.Streams(container);
    var packets = C93Container.ReadPackets(container).ToArray();
    var written = VideoIO.Mux<C93Writer>(streams, packets);
    if (!C93Container.ReadPackets(C93Container.FromBytes(written)).Select(_Content).SequenceEqual(packets.Select(_Content)))
      return $"{name}: packets change when written again";

    var decoder = C93VideoDecoder.Create(streams[0]);
    var encoder = C93VideoEncoder.Create(streams[0]);
    var pictures = new List<string>();
    var coded = new List<CodedPacket>();
    foreach (var packet in packets.Where(static p => p.StreamIndex == 0)) {
      if (!decoder.TryDecode(packet, out var picture) || !encoder.TryEncode(picture, packet.PresentationTimestamp, out var again))
        return $"{name}: picture {pictures.Count} is not coded";
      pictures.Add(Convert.ToHexString(MD5.HashData(picture.ToRgb24())).ToLowerInvariant());
      coded.Add(again);
    }

    // FFmpeg takes the palette from behind the last tile, where finmus.c93 has left-over bytes.
    var tidy = VideoIO.Mux<C93Writer>(streams, packets.Select(static p => p.StreamIndex == 0 ? _WithoutLeftOvers(p) : p));
    var encoded = VideoIO.Mux<C93Writer>([encoder.DescribeStream()], coded);
    foreach (var (what, file) in new[] { ("film", tidy), ("encoded again", encoded) })
      if (!_WithFile(file, _PictureHashes).SequenceEqual(pictures))
        return $"{name}: FFmpeg shows other pictures, {what}";

    if (streams.Count == 2) {
      var samples = packets.Where(static p => p.StreamIndex == 1).SelectMany(static p => p.Data.ToArray()).ToArray();
      var format = streams[1].BitsPerSample == 8 ? "u8" : "s16le";
      if (!_DecodeAudio(path, format).AsSpan().SequenceEqual(samples) || !_WithFile(written, f => _DecodeAudio(f, format)).AsSpan().SequenceEqual(samples))
        return $"{name}: FFmpeg plays other sound";
    }
    return null;
  }

  private static (int, string, string, long?, long?, long?, bool) _Content(CodedPacket packet)
    => (packet.StreamIndex, Convert.ToHexString(MD5.HashData(packet.Data.Span)), Convert.ToHexString(MD5.HashData(packet.ContainerPrivateData.Span)),
      packet.PresentationTimestamp, packet.DecodeTimestamp, packet.Duration, packet.IsKeyFrame);

  /// <summary>The bytes that a tile of each coding takes.</summary>
  private static readonly Dictionary<int, int> _TileLengths = new() { [2] = 2, [6] = 8, [7] = 8, [8] = 10, [10] = 16, [11] = 24, [13] = 32, [14] = 0, [15] = 64 };

  private static CodedPacket _WithoutLeftOvers(CodedPacket packet) {
    var data = packet.Data.ToArray();
    var at = 1;
    for (var pair = 0; pair < 480; ++pair)
      at += 1 + _TileLengths[data[at] & 15] + _TileLengths[data[at] >> 4];
    var palette = (data[0] & 1) * 768;
    return packet with { Data = data[..at].Concat(data[^palette..]).ToArray() };
  }

  private static T _WithFile<T>(byte[] film, Func<string, T> use) {
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".c93");
    try {
      File.WriteAllBytes(path, film);
      return use(path);
    } finally {
      File.Delete(path);
    }
  }

  private static string[] _PictureHashes(string path)
    => [.. System.Text.Encoding.ASCII.GetString(_Run("-f", "c93", "-i", path, "-map", "0:v:0", "-fps_mode", "passthrough", "-pix_fmt", "rgb24", "-f", "framemd5", "-"))
      .Split('\n').Where(static l => l.Length > 0 && l[0] != '#').Select(static l => l.Split(',')[^1].Trim())];

  internal static byte[] _DecodeAudio(string path, string format, string container = "c93")
    => _Run("-f", container, "-i", path, "-map", "0:a:0", "-vn", "-f", format, "-c:a", "pcm_" + format, "-");

  private static byte[] _Run(params string[] arguments) {
    var start = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in new[] { "-nostdin", "-hide_banner", "-loglevel", "error" }.Concat(arguments))
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("FFmpeg did not start.");
    var errors = process.StandardError.ReadToEndAsync();
    using var output = new MemoryStream();
    var copying = process.StandardOutput.BaseStream.CopyToAsync(output);
    if (!process.WaitForExit(120000)) {
      process.Kill(entireProcessTree: true);
      throw new TimeoutException("FFmpeg did not finish with a C93 film.");
    }

    copying.GetAwaiter().GetResult();
    if (process.ExitCode != 0)
      throw new InvalidDataException(errors.GetAwaiter().GetResult());
    return output.ToArray();
  }

  /// <summary>Two seconds of moving blocks and their sound, written here and read by FFmpeg.</summary>
  /// <remarks>FFmpeg recognises a film only from its fourth block on, so the generic trial, which writes three pictures, cannot ask it.</remarks>
  internal static void VerifyWithFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = C93VideoEncoder.Codec, Width = 320, Height = 192, TimeBase = new(2, 25),
    });
    var packets = new List<CodedPacket>();
    var pictures = new List<string>();
    for (var i = 0; i < 40; ++i) {
      var pixels = new byte[320 * 192 * 3];
      for (var at = 0; at < pixels.Length; at += 3) {
        var (x, y) = (at / 3 % 320, at / 960);
        pixels[at] = (byte)((x + i * 3) / 20 * 16);
        pixels[at + 1] = (byte)((x * y / 50 + i) % 7 * 30);
        pixels[at + 2] = (byte)(i < 20 ? 0 : 90);
      }
      Assert.That(encoder.TryEncode(new() { Width = 320, Height = 192, Format = PixelFormat.Rgb24, PixelData = pixels }, i, out var packet), Is.True);
      packets.Add(packet);
      pictures.Add(Convert.ToHexString(MD5.HashData(pixels)).ToLowerInvariant());
    }

    var samples = new byte[40 * 11025 * 2 / 25];
    new Random(93).NextBytes(samples);
    packets.Add(new(1, samples, 0, 0));
    var film = VideoIO.Mux<C93Writer>([encoder.DescribeStream(), new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1), SampleRate = 11025, Channels = 1, BitsPerSample = 8, TimeBase = new(1, 11025),
    }], packets);
    Assert.That(_WithFile(film, _PictureHashes), Is.EqualTo(pictures));
    Assert.That(_WithFile(film, static f => _DecodeAudio(f, "u8")), Is.EqualTo(samples));
  }

  [Test]
  public void WrittenFilmsAreReadByFFmpeg() => VerifyWithFFmpeg();
}
