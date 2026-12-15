using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Codecs.Vp3;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.MgsVp3;

[TestFixture]
public sealed class MgsVp3OracleTests {

  [Test]
  [Category("Oracle")]
  public void FFmpegDemuxesAndDecodesConstructedVp31Clip() {
    FFmpegOracle.RequireAvailable();
    const int width = 32;
    const int height = 32;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VP31"),
      Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var header = new byte[80];
    _Write(header, 0, 14);
    _Write(header, 4, 80);
    _Write(header, 12, 52);
    _Write(header, 28, 3);
    _Write(header, 32, 0x41c80000); // 25 fps
    _Write(header, 36, width);
    _Write(header, 40, height);
    "13PV"u8.CopyTo(header.AsSpan(56));

    using var movie = new MemoryStream();
    movie.Write(header);
    for (var i = 0; i < 3; ++i) {
      var pixels = new byte[width * height * 3];
      pixels.AsSpan().Fill((byte)(64 + i * 32));
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels,
      }, i, out var packet), Is.True);
      var chunk = new byte[(16 + packet.Data.Length + 15) & ~15];
      _Write(chunk, 0, 14);
      _Write(chunk, 4, (uint)chunk.Length);
      _Write(chunk, 12, (uint)packet.Data.Length);
      packet.Data.Span.CopyTo(chunk.AsSpan(16));
      movie.Write(chunk);
    }
    var folder = Directory.CreateTempSubdirectory("mgsts-oracle");
    try {
      var path = Path.Combine(folder.FullName, "clip.vp3");
      File.WriteAllBytes(path, movie.ToArray());
      _Compare(path);
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Oracle")]
  [Category("Slow")]
  public void PublicCorpusMatchesFFmpegPacketForPacketAndPlaneForPlane() {
    var directory = Environment.GetEnvironmentVariable("MGSTS_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set MGSTS_SAMPLES to the extracted samples from https://samples.ffmpeg.org/game-formats/mgs1-vp3/.");
    FFmpegOracle.RequireAvailable();
    var films = Directory.GetFiles(directory!, "*.vp3").OrderBy(p => p, StringComparer.Ordinal).ToArray();
    Assert.That(films, Is.Not.Empty);
    foreach (var film in films)
      _Compare(film);
  }

  private static void _Compare(string path) {
    var data = File.ReadAllBytes(path);
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.MgsVp3), path);
    var stream = VideoFormatRegistry.ReadStreams(data).Single();
    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("VP31")), path);
    var packets = VideoFormatRegistry.ReadPackets(data).ToArray();
    Assert.That(packets, Is.Not.Empty, path);

    using var probe = _Probe(path);
    var streams = probe.RootElement.GetProperty("streams");
    Assert.That(streams.GetArrayLength(), Is.EqualTo(1), path);
    var external = streams[0];
    Assert.Multiple(() => {
      Assert.That(external.GetProperty("codec_name").GetString(), Is.EqualTo("vp3"), path);
      Assert.That(external.GetProperty("codec_tag_string").GetString(), Is.EqualTo("VP31"), path);
      Assert.That(external.GetProperty("width").GetInt32(), Is.EqualTo(stream.Width), path);
      Assert.That(external.GetProperty("height").GetInt32(), Is.EqualTo(stream.Height), path);
      Assert.That(_Ratio(external.GetProperty("time_base").GetString()!), Is.EqualTo(stream.TimeBase.ToDouble()).Within(1e-10), path);
      Assert.That(_Ratio(external.GetProperty("r_frame_rate").GetString()!), Is.EqualTo(stream.FrameRate.ToDouble()).Within(1e-6), path);
      Assert.That(_Number(external, "nb_frames"), Is.EqualTo(stream.DeclaredFrameCount), path);
      Assert.That(_Number(external, "duration_ts"), Is.EqualTo(stream.DeclaredFrameCount), path);
    });

    var externalPackets = probe.RootElement.GetProperty("packets");
    Assert.That(externalPackets.GetArrayLength(), Is.EqualTo(packets.Length), path);
    for (var i = 0; i < packets.Length; ++i) {
      var actual = packets[i];
      var expected = externalPackets[i];
      Assert.Multiple(() => {
        Assert.That(_Number(expected, "size"), Is.EqualTo(actual.Data.Length), $"packet {i}");
        Assert.That(_Number(expected, "pts"), Is.EqualTo(actual.PresentationTimestamp), $"packet {i}");
        Assert.That(_Number(expected, "dts"), Is.EqualTo(actual.DecodeTimestamp), $"packet {i}");
        Assert.That(_Number(expected, "duration"), Is.EqualTo(actual.Duration), $"packet {i}");
        Assert.That(expected.GetProperty("flags").GetString()!.Contains('K'), Is.EqualTo(actual.IsKeyFrame), $"packet {i}");
        Assert.That(expected.GetProperty("data_hash").GetString(),
          Is.EqualTo("SHA256:" + Convert.ToHexString(SHA256.HashData(actual.Data.Span))).IgnoreCase, $"packet {i}");
      });
    }

    var (decoded, diagnostic, pixels) = FFmpegOracle.TryDecodeUnscaled(path, "yuv420p");
    Assert.That(decoded, Is.True, diagnostic);
    var decoder = new Vp3Decoder(stream.Width, stream.Height);
    var at = 0;
    foreach (var packet in packets) {
      var frame = decoder.Decode(packet.Data);
      for (var plane = 0; plane < 3; ++plane) {
        var width = plane == 0 ? stream.Width : (stream.Width + 1) / 2;
        var height = plane == 0 ? stream.Height : (stream.Height + 1) / 2;
        var ours = frame.TopDown(plane, width, height);
        Assert.That(at + ours.Length, Is.LessThanOrEqualTo(pixels.Length), path);
        Assert.That(pixels.AsSpan(at, ours.Length).SequenceEqual(ours), Is.True,
          $"{path}: frame {packet.PresentationTimestamp}, plane {plane}");
        at += ours.Length;
      }
    }
    Assert.That(at, Is.EqualTo(pixels.Length), path);
    var zeroed = (byte[])data.Clone();
    Array.Clear(zeroed, 0, 16);
    Assert.That(VideoFormatRegistry.Detect(zeroed), Is.Not.EqualTo(VideoFormat.MgsVp3), path);
  }

  private static JsonDocument _Probe(string path) {
    var executable = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!) ?? "",
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(executable))
      Assert.Inconclusive("ffprobe is needed alongside ffmpeg for the MGSTS packet oracle.");
    var info = new ProcessStartInfo(executable) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    foreach (var argument in new[] {
      "-v", "error", "-show_streams", "-show_packets", "-show_data_hash", "sha256", "-of", "json", path,
    })
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(60_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("ffprobe timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, errors.Result);
    return JsonDocument.Parse(output.Result);
  }

  private static long _Number(JsonElement value, string name)
    => long.Parse(value.GetProperty(name).ToString(), CultureInfo.InvariantCulture);

  private static double _Ratio(string value) {
    var parts = value.Split('/');
    return double.Parse(parts[0], CultureInfo.InvariantCulture) / double.Parse(parts[1], CultureInfo.InvariantCulture);
  }

  private static void _Write(byte[] data, int offset, uint value)
    => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
}
