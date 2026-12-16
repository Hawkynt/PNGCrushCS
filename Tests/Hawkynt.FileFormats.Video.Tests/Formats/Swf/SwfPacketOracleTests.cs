using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Core;
using FileFormat.Swf;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Swf;

[TestFixture]
[Category("ExternalTool")]
public sealed class SwfPacketOracleTests {

  [TestCase(SwfCompression.Uncompressed)]
  [TestCase(SwfCompression.Zlib)]
  public void ScreenVideoPacketsAndPcmAgreeWithFFmpeg(SwfCompression compression) {
    FFmpegOracle.RequireAvailable();
    const int width = 16, height = 16, samples = 1764;
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FSV1"),
      Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
    });
    var audio = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("sowt"),
      SampleRate = 44100, Channels = 1, BitsPerSample = 16, TimeBase = new(1, 44100),
    };
    var writer = VideoIO.CreateWriter<SwfWriter>([encoder.DescribeStream(), audio]);
    writer.Compression = compression;
    var expected = new List<CodedPacket>();
    var pcm = new byte[samples * 2 * 2];
    new Random(1420).NextBytes(pcm);
    for (var i = 0; i < 2; ++i) {
      var pixels = new byte[width * height * 3];
      Array.Fill(pixels, (byte)(32 + i * 64));
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels,
      }, i, out var video), Is.True);
      expected.Add(video);
      writer.WritePacket(video);
      writer.WritePacket(new CodedPacket(1, pcm.AsMemory(i * samples * 2, samples * 2),
        i * samples, i * samples, samples, true));
    }
    var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".swf");
    try {
      var bytes = writer.Finish();
      File.WriteAllBytes(file, bytes);
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Swf));
      var corrupted = (byte[])bytes.Clone();
      corrupted[0] ^= 0x80;
      Assert.That(VideoFormatRegistry.Detect(corrupted), Is.Not.EqualTo(VideoFormat.Swf));

      var probe = Environment.GetEnvironmentVariable("FFPROBE");
      if (string.IsNullOrEmpty(probe)) {
        var folder = Path.GetDirectoryName(FFmpegOracle.ExecutablePath);
        var name = OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";
        probe = string.IsNullOrEmpty(folder) ? name : Path.Combine(folder, name);
      }
      var json = _Run(probe, ["-v", "error", "-f", "swf", "-select_streams", "v:0",
        "-show_streams", "-show_packets", "-show_data_hash", "sha256", "-of", "json", file]);
      using var doc = JsonDocument.Parse(json);
      var external = doc.RootElement.GetProperty("streams").EnumerateArray().Single();
      Assert.That(external.GetProperty("codec_name").GetString(), Is.EqualTo("flashsv"));
      Assert.That(external.GetProperty("width").GetInt32(), Is.EqualTo(width));
      Assert.That(external.GetProperty("height").GetInt32(), Is.EqualTo(height));
      var basis = external.GetProperty("time_base").GetString()!.Split('/');
      var externalNum = long.Parse(basis[0], System.Globalization.CultureInfo.InvariantCulture);
      var externalDen = long.Parse(basis[1], System.Globalization.CultureInfo.InvariantCulture);
      var movie = SwfContainer.FromBytes(bytes);
      var videoStream = SwfContainer.Streams(movie)[0];
      Assert.That(externalNum * videoStream.TimeBase.Denominator,
        Is.EqualTo(externalDen * videoStream.TimeBase.Numerator));
      var packets = SwfContainer.ReadPackets(movie, 0).ToArray();
      var oracle = doc.RootElement.GetProperty("packets").EnumerateArray().ToArray();
      Assert.That(oracle.Length, Is.EqualTo(packets.Length));
      for (var i = 0; i < oracle.Length; ++i) {
        Assert.That(oracle[i].GetProperty("data_hash").GetString(), Is.EqualTo("SHA256:" +
          Convert.ToHexString(SHA256.HashData(packets[i].Data.Span))).IgnoreCase);
        Assert.That(oracle[i].GetProperty("pts").GetInt64(), Is.EqualTo(packets[i].PresentationTimestamp));
        if (oracle[i].TryGetProperty("dts", out var dts) && dts.ValueKind == JsonValueKind.Number)
          Assert.That(dts.GetInt64(), Is.EqualTo(packets[i].DecodeTimestamp));
        Assert.That(oracle[i].GetProperty("flags").GetString()!.Contains('K'), Is.EqualTo(packets[i].IsKeyFrame));
        Assert.That(packets[i].Data.ToArray(), Is.EqualTo(expected[i].Data.ToArray()));
      }

      var decodedPcm = _Run(FFmpegOracle.ExecutablePath!, ["-v", "error", "-f", "swf", "-i", file,
        "-map", "0:a:0", "-c:a", "pcm_s16le", "-f", "s16le", "-"]);
      if (compression == SwfCompression.Zlib) {
        // FFmpeg's swfdec.c zlib_refill returns AVERROR_EOF as soon as inflate() reports
        // Z_STREAM_END and discards the bytes that same call inflated, so the last inflate
        // chunk of every CWS body (here most of the second sound block) never reaches the
        // demuxer. The inflated body is byte-identical to the FWS body, which FFmpeg reads
        // in full, so require an exact prefix that holds at least the first block.
        Assert.That(decodedPcm.Length, Is.InRange(samples * 2, pcm.Length));
        Assert.That(decodedPcm, Is.EqualTo(pcm.AsSpan(0, decodedPcm.Length).ToArray()));
      } else
        Assert.That(decodedPcm, Is.EqualTo(pcm));
      var audioPackets = SwfContainer.ReadPackets(movie, 1).ToArray();
      Assert.That(audioPackets.Sum(p => p.Duration), Is.EqualTo(samples * 2));
      Assert.That(audioPackets.SelectMany(p => p.Data.ToArray()), Is.EqualTo(pcm));
      Assert.That(SwfContainer.ReadPackets(movie).Select(p => SwfContainer.Streams(movie)[p.StreamIndex].TimeBase
        .Scale(p.PresentationTimestamp!.Value).Ticks), Is.Ordered);
    } finally {
      File.Delete(file);
    }
  }

  [Test]
  public void ZwsBodyDecodesInIndependentXz() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FLV1"),
      Width = 16, Height = 16, FrameRate = new(25, 1), TimeBase = new(1, 25),
    };
    var data = new byte[20000];
    new Random(1420).NextBytes(data.AsSpan(0, 2048));
    for (var i = 2048; i < data.Length; ++i)
      data[i] = data[i % 2048];
    var packet = new CodedPacket(0, data, 0, 0, 1, true);
    var plain = VideoIO.Mux<SwfWriter>([stream], [packet]);
    var writer = VideoIO.CreateWriter<SwfWriter>([stream]);
    writer.Compression = SwfCompression.Lzma;
    writer.WritePacket(packet);
    var zws = writer.Finish();
    var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".lzma-raw");
    try {
      File.WriteAllBytes(file, zws[17..]);
      var output = _Run(Environment.GetEnvironmentVariable("XZ") ?? "xz",
        ["--format=raw", "--lzma1=dict=64KiB,lc=3,lp=0,pb=2", "--decompress", "--stdout", file]);
      Assert.That(output, Is.EqualTo(plain[8..]));
    } finally {
      File.Delete(file);
    }
  }

  private static byte[] _Run(string executable, string[] arguments) {
    var start = new ProcessStartInfo(executable) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    Process? process;
    try {
      process = Process.Start(start);
    } catch (System.ComponentModel.Win32Exception ex) {
      Assert.Inconclusive($"{executable} unavailable: {ex.Message}");
      throw;
    }
    using var child = process ?? throw new InvalidOperationException($"{executable} did not start.");
    using var stdout = new MemoryStream();
    var read = child.StandardOutput.BaseStream.CopyToAsync(stdout);
    var stderr = child.StandardError.ReadToEndAsync();
    if (!child.WaitForExit(60000)) {
      child.Kill(entireProcessTree: true);
      Assert.Fail($"{executable} timed out.");
    }
    read.GetAwaiter().GetResult();
    Assert.That(child.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult());
    return stdout.ToArray();
  }
}
