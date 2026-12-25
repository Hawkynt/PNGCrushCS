using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Vivo;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Vivo;

/// <summary>
/// The public Vivo recordings from samples.ffmpeg.org/vivo/, taken apart here and by FFmpeg.
/// </summary>
/// <remarks>
/// The recordings are commercial clips and are not committed. Set <c>VIVO_SAMPLES</c> to a folder
/// holding them. Each case states what FFmpeg n9.1's <c>ffprobe -show_packets</c> reported for the
/// file when this was written, so a run without FFmpeg still checks the walk against FFmpeg's
/// answer; with FFmpeg present every packet's bytes are compared as well. Files whose name ends in
/// a size were fetched as their first 3,000,001 bytes and end mid-record: there FFmpeg hands out the
/// part of the last packet it has, where this reader stops before it and says why.
/// </remarks>
[TestFixture]
[Category("ExternalTool")]
[Category("Slow")]
public sealed class VivoCorpusTests {

  private const string _VARIABLE = "VIVO_SAMPLES";

  // name, Vivo version, video packets, sound packets (as ffprobe counts them, including any cut-off last one)
  [TestCase("adalogo.viv", 1, 159, 267)]
  [TestCase("bush.viv", 1, 184, 1010)]
  [TestCase("coap.viv", 1, 238, 2180)]
  [TestCase("dean1.viv", 1, 397, 1309)]
  [TestCase("gr_al.viv", 1, 138, 460)]
  [TestCase("hustle2.viv", 1, 312, 1164)]
  [TestCase("sep2098v.viv", 1, 359, 400)]
  [TestCase("trail28.viv", 1, 449, 4843)]
  [TestCase("s2short1.viv", 2, 2, 0)]
  [TestCase("favmovie.viv", 2, 481, 1600)]
  [TestCase("t200.viv", 2, 1488, 5044)]
  [TestCase("GB1.viv", 2, 1671, 5574)]
  [TestCase("5TH_1.VIV", 2, 1776, 5553)]
  public void EveryPacket_IsFFmpegsPacket(string name, int version, int videoPackets, int soundPackets) {
    var path = _Sample(name);
    var file = File.ReadAllBytes(path);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Vivo));

    var container = VivoContainer.FromBytes(file);
    Assert.That(container.Version, Is.EqualTo(version));

    var ours = new List<CodedPacket>();
    var truncated = false;
    try {
      foreach (var packet in VivoContainer.ReadPackets(container))
        ours.Add(packet);
    } catch (InvalidDataException) {
      truncated = true;
    }

    var video = ours.Count(p => p.StreamIndex == 0);
    var sound = ours.Count(p => p.StreamIndex == 1);
    // Where a fetched prefix ends mid-record, FFmpeg may or may not still hand out the cut-off part.
    var expected = videoPackets + soundPackets;
    Assert.That(video + sound, truncated ? Is.InRange(expected - 1, expected) : Is.EqualTo(expected),
      $"{video} video and {sound} sound packets read here");

    if (!FFmpegOracle.IsAvailable)
      return;

    var theirs = _Probe(path);
    Assert.That(theirs, Has.Count.EqualTo(videoPackets + soundPackets), "ffprobe's packet count has changed");
    for (var i = 0; i < ours.Count; ++i) {
      var packet = ours[i];
      var (stream, pts, size, hash) = theirs[i];
      Assert.That((packet.StreamIndex, packet.PresentationTimestamp, packet.Data.Length, _Md5(packet.Data.Span)),
        Is.EqualTo((stream, pts, size, hash)), $"packet {i}");
    }
  }

  [Test]
  [Explicit("Measures the H.263 decoder rather than this container: it refuses the Annex D vectors five of the eight Vivo/1 recordings use, and the other three drift from FFmpeg; see SPEC.md.")]
  public void VivoOnePictures_DecodeAsFFmpegDecodesThem() {
    // The H.263 inverse transform is bounded, not defined, so this holds the pictures to the same
    // 50 dB floor the other H.263 real-sample comparisons use.
    RealSampleComparison.Run(_VARIABLE, static s => H263VideoDecoder.Accepts(s), "rgb24", static (ours, theirs) => {
      var left = ours.PixelData.AsSpan();
      var right = theirs.Span;
      if (left.Length != right.Length)
        return 0;
      double squared = 0;
      var first = -1;
      for (var i = 0; i < left.Length; ++i) {
        var difference = left[i] - right[i];
        if (difference == 0)
          continue;
        squared += difference * difference;
        if (first < 0)
          first = i;
      }
      if (first < 0)
        return -1;
      return 10 * Math.Log10(255.0 * 255.0 * left.Length / squared) >= 50 ? -1 : first;
    });
  }

  [TestCase("adalogo.viv")]
  [TestCase("s2short1.viv")]
  [TestCase("GB1.viv")]
  public void APacketCopy_IsReadByFFmpegPacketForPacket(string name) {
    var path = _Sample(name);
    FFmpegOracle.RequireAvailable();
    var container = VivoContainer.FromBytes(File.ReadAllBytes(path));
    var packets = new List<CodedPacket>();
    try {
      foreach (var packet in VivoContainer.ReadPackets(container))
        packets.Add(packet);
    } catch (InvalidDataException) {
      // A fetched prefix: what it holds whole is copied.
    }

    var copy = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".viv");
    try {
      File.WriteAllBytes(copy, VideoIO.Mux<VivoWriter>(VivoContainer.Streams(container), packets, VivoContainer.Metadata(container)));
      var theirs = _Probe(copy);
      Assert.That(theirs.Select(p => (p.Stream, p.Size, p.Hash)),
        Is.EqualTo(packets.Select(p => (p.StreamIndex, p.Data.Length, _Md5(p.Data.Span)))));
    } finally {
      File.Delete(copy);
    }
  }

  private static string _Sample(string name) {
    var directory = Environment.GetEnvironmentVariable(_VARIABLE);
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive($"Set {_VARIABLE} to the corpus from https://samples.ffmpeg.org/vivo/.");
    var path = Path.Combine(directory!, name);
    if (!File.Exists(path))
      Assert.Inconclusive($"{name} is not in {directory}.");
    return path;
  }

  private static string _Md5(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(MD5.HashData(data));

  /// <summary>Every packet ffprobe reads: stream, pts (null where it states none), size and MD5.</summary>
  private static List<(int Stream, long? Pts, int Size, string Hash)> _Probe(string path) {
    var probe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, "ffprobe");
    var start = new ProcessStartInfo(probe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in new[] {
      "-v", "error", "-show_data_hash", "md5", "-show_entries", "packet=stream_index,pts,size,data_hash", "-of", "csv=p=0", path,
    })
      start.ArgumentList.Add(argument);

    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync();
    _ = process.StandardError.ReadToEndAsync();
    process.WaitForExit();

    var packets = new List<(int, long?, int, string)>();
    foreach (var line in output.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
      var cells = line.Trim().Split(',');
      packets.Add((
        int.Parse(cells[0]),
        cells[1] == "N/A" ? null : long.Parse(cells[1]),
        int.Parse(cells[2]),
        cells[3].Replace("MD5:", "", StringComparison.Ordinal)));
    }

    return packets;
  }
}
