using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats;

/// <summary>A packet as ffprobe or this package states it: stream, timestamps, size and key flag.</summary>
internal readonly record struct ProbedPacket(int Stream, long? Pts, long? Dts, int Size, bool Key) {
  public override string ToString() => $"#{this.Stream} pts={this.Pts} dts={this.Dts} size={this.Size}{(this.Key ? " K" : "")}";
}

/// <summary>
/// Runs ffmpeg and ffprobe for the streaming-manifest tests: makes presentations with FFmpeg's own
/// muxers and reads back what FFmpeg's demuxers make of a presentation.
/// </summary>
internal static class StreamingOracle {

  private const int _TIMEOUT_MILLISECONDS = 120_000;

  public static string? ProbePath {
    get {
      if (FFmpegOracle.ExecutablePath is not { } ffmpeg)
        return null;

      var probe = Path.Combine(Path.GetDirectoryName(ffmpeg) ?? string.Empty, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
      return File.Exists(probe) ? probe : null;
    }
  }

  private static readonly Dictionary<(string, int), (MediaStreamInfo, CodedPacket[])> _encoded = [];

  /// <summary>
  /// A clip of <paramref name="frames"/> 64x48 pictures at 25 fps from this package's own encoder —
  /// <c>MPG2</c> for MPEG-2 video, which MPEG-TS carries, or <c>avc1</c> for length-prefixed H.264 with
  /// its avcC sample entry, which fragmented MP4 carries. Encoded once per run and shared.
  /// </summary>
  public static (MediaStreamInfo Stream, List<CodedPacket> Packets) Clip(string codec, int frames = 75) {
    lock (_encoded) {
      if (!_encoded.TryGetValue((codec, frames), out var made)) {
        var requested = new MediaStreamInfo {
          Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(codec),
          Width = 64, Height = 48, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
        };
        // The H.264 encoder writes one IDR picture in 120, so it is run afresh every second — each run
        // opening on an IDR with the same parameter sets — to give a segmenter key frames to cut at.
        var run = codec == "avc1" ? 25 : frames;
        var packets = new List<CodedPacket>();
        MediaStreamInfo? described = null;
        for (var start = 0; start < frames; start += run) {
          IVideoPacketEncoder encoder = codec == "avc1" ? H264VideoEncoder.Create(requested) : Mpeg2VideoEncoder.Create(requested);
          var produced = new List<CodedPacket>();
          for (var i = start; i < Math.Min(frames, start + run); ++i)
            if (encoder.TryEncode(Pattern(64, 48, i), i - start, out var packet))
              produced.Add(packet);
          produced.AddRange(encoder.Flush());
          packets.AddRange(produced.Select(p => p with { PresentationTimestamp = p.PresentationTimestamp + start, DecodeTimestamp = p.DecodeTimestamp + start }));
          described ??= encoder.DescribeStream();
        }

        // The MPEG-2 encoder numbers decode order from zero, so a B-picture is decoded a frame after
        // it is shown. Showing every picture one reorder delay later makes the timestamps ones a
        // transport stream may carry — decode time never after presentation time.
        var delay = packets.Max(static p => (p.DecodeTimestamp ?? 0) - (p.PresentationTimestamp ?? 0));
        if (delay > 0)
          packets = packets.Select(p => p with { PresentationTimestamp = p.PresentationTimestamp + delay }).ToList();

        _encoded[(codec, frames)] = made = (described!, [.. packets]);
      }

      return (made.Item1, [.. made.Item2]);
    }
  }

  /// <summary>A picture that changes from frame to frame in every channel.</summary>
  public static RawImage Pattern(int w, int h, int seed) {
    var rgb = new byte[w * h * 3];
    for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x) {
        var o = (y * w + x) * 3;
        rgb[o] = (byte)((x * 5 + seed * 41) & 0xFF);
        rgb[o + 1] = (byte)((y * 9 + seed * 23) & 0xFF);
        rgb[o + 2] = (byte)(((x + y) * 3 + seed * 17) & 0xFF);
      }

    return new() { Width = w, Height = h, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  /// <summary>Marks the test inconclusive unless ffmpeg, ffprobe and the named demuxers are all present.</summary>
  public static void Require(params string[] demuxers) {
    FFmpegOracle.RequireAvailable();
    if (ProbePath == null)
      Assert.Inconclusive("no ffprobe beside ffmpeg on this machine.");

    var (_, listing, _) = Run(FFmpegOracle.ExecutablePath!, "-hide_banner -demuxers", null);
    foreach (var demuxer in demuxers)
      if (!listing.Split('\n').Any(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault() == demuxer))
        Assert.Inconclusive($"this ffmpeg was built without the {demuxer} demuxer.");
  }

  /// <summary>Runs ffmpeg in <paramref name="directory"/>, failing the test on a non-zero exit.</summary>
  public static void FFmpeg(string directory, string arguments) {
    var (exit, output, error) = Run(FFmpegOracle.ExecutablePath!, "-hide_banner -nostdin -v error -y " + arguments, directory);
    Assert.That(exit, Is.Zero, $"ffmpeg {arguments}\n{error}\n{output}");
  }

  /// <summary>Runs ffmpeg and hands back its exit code and diagnostics without judging them.</summary>
  public static (int Exit, string Diagnostics) TryFFmpeg(string directory, string arguments) {
    var (exit, output, error) = Run(FFmpegOracle.ExecutablePath!, "-hide_banner -nostdin -v error -y " + arguments, directory);
    return (exit, error + output);
  }

  /// <summary><c>ffprobe -show_packets</c>, without FFmpeg's parsers re-cutting the demuxer's packets.</summary>
  public static List<ProbedPacket> Packets(string path, string extra = "") {
    var (exit, output, error) = Run(ProbePath!,
      $"-v error -fflags +noparse {extra} -show_entries packet=stream_index,pts,dts,size,flags -of csv=p=0 \"{path}\"", Path.GetDirectoryName(path));
    Assert.That(exit, Is.Zero, error);

    var result = new List<ProbedPacket>();
    foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
      var f = line.Split(',');
      result.Add(new(int.Parse(f[0], CultureInfo.InvariantCulture), _Long(f[1]), _Long(f[2]), int.Parse(f[3], CultureInfo.InvariantCulture), f[4].StartsWith('K')));
    }

    return result;
  }

  /// <summary>
  /// <c>ffprobe -show_packets</c> one stream at a time, concatenated. FFmpeg 8.0's DASH demuxer stops
  /// handing out packets once one representation runs dry when it reads them all together, so the
  /// last audio packet of a presentation whose audio outlasts its video goes missing; selected on its
  /// own, every stream is read to its end — as FFmpeg 9 reads them together.
  /// </summary>
  public static List<ProbedPacket> PacketsByStream(string path, int streams, string extra = "") {
    var result = new List<ProbedPacket>();
    for (var s = 0; s < streams; ++s)
      result.AddRange(Packets(path, $"{extra} -select_streams {s}"));

    return result;
  }

  /// <summary>
  /// <c>ffprobe -show_streams</c>: codec name, time base, width and height of each stream. Read from
  /// JSON's top-level stream list, because FFmpeg 8.0 also lists a program's streams under the same
  /// section name, which a flat text form cannot tell apart.
  /// </summary>
  public static List<(string Codec, string TimeBase, int Width, int Height)> Streams(string path, string extra = "") {
    var (exit, output, error) = Run(ProbePath!,
      $"-v error {extra} -show_entries stream=codec_name,time_base,width,height -of json \"{path}\"", Path.GetDirectoryName(path));
    Assert.That(exit, Is.Zero, error);

    var result = new List<(string, string, int, int)>();
    using var document = JsonDocument.Parse(output);
    if (!document.RootElement.TryGetProperty("streams", out var streams))
      return result;

    foreach (var stream in streams.EnumerateArray())
      result.Add((_Text(stream, "codec_name"), _Text(stream, "time_base"), _Int(stream, "width"), _Int(stream, "height")));

    return result;
  }

  private static string _Text(JsonElement element, string name)
    => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;

  private static int _Int(JsonElement element, string name)
    => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : 0;

  /// <summary>Our packets in the same shape.</summary>
  public static List<ProbedPacket> Ours(IEnumerable<CodedPacket> packets)
    => packets.Select(static p => new ProbedPacket(p.StreamIndex, p.PresentationTimestamp, p.DecodeTimestamp, p.Data.Length, p.IsKeyFrame)).ToList();

  public static (int Exit, string Output, string Error) Run(string executable, string arguments, string? directory) {
    using var process = new Process {
      StartInfo = new(executable, arguments) {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true,
        WorkingDirectory = directory ?? Environment.CurrentDirectory,
      },
    };
    process.Start();
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(_TIMEOUT_MILLISECONDS)) {
      try { process.Kill(entireProcessTree: true); } catch { /* best effort */ }
      Assert.Fail($"{Path.GetFileName(executable)} {arguments} timed out");
    }

    return (process.ExitCode, output.Result, error.Result);
  }

  private static long? _Long(string text) => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
}
