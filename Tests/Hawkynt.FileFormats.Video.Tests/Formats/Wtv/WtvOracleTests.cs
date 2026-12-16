using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Wtv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Wtv;

[TestFixture]
public sealed class WtvOracleTests {

  [Test]
  [Category("ExternalTool")]
  public void FFmpegMpeg2AndMp2RecordingRemuxesWithoutChangingTimelinePayloads() {
    StreamingOracle.Require("wtv", "mpegts");
    var scratch = Directory.CreateTempSubdirectory("wtv-oracle");
    try {
      // Generate transport-stream input independently, then ask FFmpeg's own WTV muxer to carry it.
      StreamingOracle.FFmpeg(scratch.FullName,
        "-f lavfi -i testsrc2=size=64x48:rate=25 -f lavfi -i sine=frequency=440:sample_rate=48000 -t 1 -c:v mpeg2video -c:a mp2 -f mpegts input.ts");
      StreamingOracle.FFmpeg(scratch.FullName, "-i input.ts -c copy -metadata title=Recording -f wtv input.wtv");

      var ts = File.ReadAllBytes(Path.Combine(scratch.FullName, "input.ts"));
      var tsStreams = VideoFormatRegistry.ReadStreams(ts);
      var tsPackets = VideoFormatRegistry.ReadPackets(ts).ToArray();
      var fromTs = VideoIO.Mux<WtvWriter>(tsStreams, tsPackets);
      var fromTsReader = WtvContainer.FromBytes(fromTs);
      Assert.That(WtvContainer.ReadPackets(fromTsReader).Select(p => p.Data.ToArray()),
        Is.EqualTo(tsPackets.Select(p => p.Data.ToArray())));
      File.WriteAllBytes(Path.Combine(scratch.FullName, "from-ts.wtv"), fromTs);
      StreamingOracle.FFmpeg(scratch.FullName, "-i from-ts.wtv -map 0:v:0 -map 0:a:0 -f null -");

      var path = Path.Combine(scratch.FullName, "input.wtv");
      var reader = WtvContainer.FromFile(new(path));
      var streams = WtvContainer.Streams(reader);
      var packets = WtvContainer.ReadPackets(reader).ToArray();
      Assert.That(streams.Select(s => s.Kind), Is.EqualTo(new[] { MediaStreamKind.Video, MediaStreamKind.Audio }));
      var probe = StreamingOracle.Packets(path, "-f wtv");
      Assert.That(packets.Select(p => (p.StreamIndex, p.Data.Length, p.PresentationTimestamp)),
        Is.EqualTo(probe.Select(p => (p.Stream, p.Size, p.Pts))));
      var output = Path.Combine(scratch.FullName, "output.wtv");
      File.WriteAllBytes(output, VideoIO.Mux<WtvWriter>(streams, packets, WtvContainer.Metadata(reader)));
      var again = WtvContainer.ReadPackets(WtvContainer.FromFile(new(output))).ToArray();
      Assert.That(again.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
      Assert.That(StreamingOracle.Packets(output, "-f wtv").Select(p => (p.Stream, p.Size, p.Pts)),
        Is.EqualTo(probe.Select(p => (p.Stream, p.Size, p.Pts))));
      StreamingOracle.FFmpeg(scratch.FullName, "-i output.wtv -map 0:v:0 -map 0:a:0 -f null -");
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Conformance")]
  [Explicit("Needs law-and-order-partial.wtv from https://samples.ffmpeg.org/; set WTV_SAMPLES to its directory.")]
  public void APublicRecordingMatchesFFprobeAtContainerPacketBoundaries() {
    var directory = Environment.GetEnvironmentVariable("WTV_SAMPLES");
    var path = string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, "law-and-order-partial.wtv");
    if (path == null || !File.Exists(path))
      Assert.Inconclusive("Set WTV_SAMPLES to a directory holding law-and-order-partial.wtv.");
    StreamingOracle.Require("wtv");

    // The recording is cut inside its last video chunk. FFmpeg hands that chunk over flagged
    // corrupt; this reader stops before it. FFmpeg also lists the thumbnail from the metadata as
    // an attached-picture stream after the timeline's streams.
    var reader = WtvContainer.FromFile(new(path!));
    var streams = WtvContainer.Streams(reader);
    var theirs = StreamingOracle.Streams(path!, "-f wtv");
    Assert.That(theirs.Count, Is.EqualTo(streams.Count + 1));
    for (var i = 0; i < streams.Count; ++i)
      Assert.That(streams[i].TimeBase.ToString(), Is.EqualTo(theirs[i].TimeBase), $"stream {i}");
    var expected = StreamingOracle.Packets(path!, "-f wtv").Where(p => p.Stream < streams.Count).ToList();
    var ours = WtvContainer.ReadPackets(reader).Select(p => (p.StreamIndex, p.Data.Length, p.PresentationTimestamp)).ToList();
    Assert.That(ours, Is.EqualTo(expected.Take(expected.Count - 1).Select(p => (p.Stream, p.Size, p.Pts))));
    Assert.That(expected[^1].Stream, Is.EqualTo(streams.Single(s => s.Kind == MediaStreamKind.Video).Index));
  }
}
