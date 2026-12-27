using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Crm.Tests;

[TestFixture]
public sealed class CrmWriterTests {

  [Test]
  [Category("Unit")]
  public void GivenAnOriginalMovie_WhenRemuxed_ThenTracksPacketsAndCanonMetadataSurvive() {
    var original = CrmReaderTests._Fixture("CanonCRM");
    var clip = CrmContainer.FromBytes(original);
    var streams = CrmContainer.Streams(clip);
    var packets = CrmContainer.ReadPackets(clip).ToArray();
    var written = VideoIO.Mux<CrmWriter>(streams, packets, CrmContainer.Metadata(clip));

    Assert.That(VideoFormatRegistry.Detect(written), Is.EqualTo(VideoFormat.Crm));
    var copy = CrmContainer.FromBytes(written);
    Assert.Multiple(() => {
      Assert.That(written.AsSpan(4, 20).ToArray(), Is.EqualTo("ftypcrx \0\0\0\u0001crx isom"u8.ToArray()));
      Assert.That(copy.CanonMetadataBox.ToArray(), Is.EqualTo(clip.CanonMetadataBox.ToArray()));
      Assert.That(CrmContainer.Streams(copy).Select(s => (s.Kind, s.Codec, s.Width, s.Height, s.Channels, s.SampleRate, s.BitsPerSample)),
        Is.EqualTo(streams.Select(s => (s.Kind, s.Codec, s.Width, s.Height, s.Channels, s.SampleRate, s.BitsPerSample))));
      Assert.That(CrmContainer.Streams(copy).Select(s => s.CodecPrivateData.ToArray()), Is.EqualTo(streams.Select(s => s.CodecPrivateData.ToArray())));
      for (var i = 0; i < streams.Count; ++i)
        Assert.That(CrmContainer.ReadPackets(copy, i).Select(p => (p.PresentationTimestamp, p.Duration, p.IsKeyFrame, p.Data.ToArray())),
          Is.EqualTo(CrmContainer.ReadPackets(clip, i).Select(p => (p.PresentationTimestamp, p.Duration, p.IsKeyFrame, p.Data.ToArray()))), $"track {i}");
      Assert.That(copy.CompressionInfo(0), Is.EqualTo(clip.CompressionInfo(0)));
      // The timecode track keeps QuickTime's handler.
      Assert.That(_Handlers(written), Is.EqualTo(new[] { "vide", "soun", "tmcd", "meta" }));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenStreamsWithoutCanonMetadata_WhenCreated_ThenTheWriterRefuses() {
    var clip = CrmContainer.FromBytes(CrmReaderTests._Fixture("CanonCRM"));
    Assert.Throws<NotSupportedException>(() => CrmWriter.Create(CrmContainer.Streams(clip), new()));
    var audioOnly = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("twos"), SampleRate = 48000, Channels = 1, BitsPerSample = 16,
      TimeBase = new(1, 48000),
    };
    Assert.Throws<NotSupportedException>(() => CrmWriter.Create([audioOnly], CrmContainer.Metadata(clip)));
  }

  [Test]
  [Category("ExternalTool")]
  public void GivenARemuxedMovie_WhenFFprobeReadsBoth_ThenItReportsTheSameTracksAndSamples() => VerifyWriterWithFFmpeg();

  // ffprobe, through FFmpeg's QuickTime demuxer, reads the original structural fixture and the remux:
  // the same tracks with the same codec tags and every sample's bytes, PCM compared as the bytes of
  // the track (the original's legacy stsz=1 table and the remux's per-sample table packetise PCM
  // differently, the samples are the same).
  internal static void VerifyWriterWithFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var original = CrmReaderTests._Fixture("CanonCRM");
    var clip = CrmContainer.FromBytes(original);
    var written = VideoIO.Mux<CrmWriter>(CrmContainer.Streams(clip), CrmContainer.ReadPackets(clip).ToArray(), CrmContainer.Metadata(clip));
    var folder = Directory.CreateTempSubdirectory("crm-writer-");
    try {
      var before = Path.Combine(folder.FullName, "original.crm");
      var after = Path.Combine(folder.FullName, "remux.crm");
      File.WriteAllBytes(before, original);
      File.WriteAllBytes(after, written);
      var (beforeStreams, beforePackets) = _Probe(before);
      var (afterStreams, afterPackets) = _Probe(after);
      Assert.That(afterStreams, Is.EqualTo(beforeStreams));
      Assert.That(afterStreams.Select(s => s.Tag), Is.EqualTo(new[] { "CRAW", "twos", "tmcd", "CTMD" }));
      Assert.That(afterPackets, Is.EqualTo(beforePackets));
    } finally {
      folder.Delete(true);
    }
  }

  private static ((string Type, string Tag)[] Streams, Dictionary<int, string> Payloads) _Probe(string path) {
    var probe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(probe))
      Assert.Inconclusive("ffprobe is required alongside ffmpeg.");
    var start = new ProcessStartInfo(probe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in new[] { "-v", "error", "-show_streams", "-show_packets", "-show_data", "-of", "json", path })
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    Assert.That(process.WaitForExit(60_000), Is.True, "ffprobe timed out.");
    Assert.That(process.ExitCode, Is.Zero, stderr.Result);
    using var document = JsonDocument.Parse(stdout.Result);
    var streams = document.RootElement.GetProperty("streams").EnumerateArray()
      .Select(s => (s.GetProperty("codec_type").GetString()!, s.GetProperty("codec_tag_string").GetString()!)).ToArray();
    var payloads = new Dictionary<int, string>();
    foreach (var packet in document.RootElement.GetProperty("packets").EnumerateArray()) {
      var index = packet.GetProperty("stream_index").GetInt32();
      var data = packet.TryGetProperty("data", out var hex) ? hex.GetString()! : "";
      payloads[index] = payloads.GetValueOrDefault(index, "") + (streams[index].Item1 == "audio" ? "" : "|") + _HexBytes(data);
    }
    return (streams, payloads);
  }

  // ffprobe's -show_data is a hexdump: offset, hex groups, ASCII; keep the hex.
  private static string _HexBytes(string dump)
    => string.Concat(dump.Split('\n').Select(line => line.Length > 10 ? line[10..Math.Min(line.Length, 50)].Replace(" ", "") : ""));

  private static string[] _Handlers(byte[] file) {
    var handlers = new List<string>();
    for (var at = file.AsSpan().IndexOf("hdlr"u8); at >= 0;) {
      handlers.Add(System.Text.Encoding.ASCII.GetString(file, at + 12, 4));
      var next = file.AsSpan(at + 4).IndexOf("hdlr"u8);
      at = next < 0 ? -1 : at + 4 + next;
    }
    return [.. handlers];
  }
}
