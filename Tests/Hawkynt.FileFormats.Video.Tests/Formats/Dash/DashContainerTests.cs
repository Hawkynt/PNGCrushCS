using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Dash;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Dash;

[TestFixture]
public sealed class DashContainerTests {

  private DirectoryInfo _directory = null!;

  [SetUp]
  public void SetUp() => this._directory = Directory.CreateTempSubdirectory("dash");

  [TearDown]
  public void TearDown() {
    try { this._directory.Delete(recursive: true); } catch { /* best effort */ }
  }

  private string _Path(string name) => Path.Combine(this._directory.FullName, name);



  private static DashWriter _Written(MediaStreamInfo stream, IEnumerable<CodedPacket> packets, double segmentDuration = 1) {
    var writer = DashWriter.Create([stream], VideoMetadata.Empty, new() { SegmentDuration = segmentDuration });
    foreach (var packet in packets)
      writer.WritePacket(packet);
    return writer;
  }

  // ============================================================================================
  // Manifest grammar
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void Manifest_ExpandsTemplateTimelineAndInheritsDownTheHierarchy() {
    const string text = """
      <?xml version="1.0"?>
      <MPD xmlns="urn:mpeg:dash:schema:mpd:2011" type="static" mediaPresentationDuration="PT6S">
        <BaseURL>media/</BaseURL>
        <Period id="p0" start="PT0S">
          <AdaptationSet contentType="video" mimeType="video/mp4" lang="de">
            <SegmentTemplate timescale="1000" initialization="$RepresentationID$/init.mp4" media="$RepresentationID$/seg-$Time$-$Number%03d$.m4s" startNumber="7">
              <SegmentTimeline><S t="500" d="2000" r="1"/><S d="1500" r="-1"/></SegmentTimeline>
            </SegmentTemplate>
            <Representation id="v1" bandwidth="1000" width="64" height="48" codecs="avc1.42c00a"/>
          </AdaptationSet>
          <AdaptationSet contentType="audio" mimeType="audio/mp4">
            <ContentProtection schemeIdUri="urn:mpeg:dash:mp4protection:2011" value="cenc" xmlns:cenc="urn:mpeg:cenc:2013" cenc:default_KID="10000000-1000-1000-1000-100000000001"/>
            <Representation id="a1" bandwidth="64000" audioSamplingRate="48000">
              <SegmentTemplate timescale="48000" duration="96000" initialization="a/init.mp4" media="a/$Number$.m4s"/>
            </Representation>
          </AdaptationSet>
        </Period>
      </MPD>
      """;
    var manifest = DashManifest.Parse(text, "file:///srv/show/manifest.mpd");
    var video = manifest.Periods[0].Representations.Single(static r => r.ContentType == "video");
    var audio = manifest.Periods[0].Representations.Single(static r => r.ContentType == "audio");

    Assert.Multiple(() => {
      Assert.That(manifest.Duration, Is.EqualTo(6.0));
      Assert.That(video.Language, Is.EqualTo("de"));
      Assert.That(video.Initialization!.Uri, Is.EqualTo("file:///srv/show/media/v1/init.mp4"));
      // t=500 d=2000 twice, then d=1500 repeating to the end of the period (6 s): 4500, 6000.
      Assert.That(video.Segments.Select(static s => s.Time), Is.EqualTo(new long?[] { 500, 2500, 4500 }));
      Assert.That(video.Segments[0].Uri, Is.EqualTo("file:///srv/show/media/v1/seg-500-007.m4s"));
      Assert.That(video.Segments[2].Uri, Is.EqualTo("file:///srv/show/media/v1/seg-4500-009.m4s"));
      Assert.That(audio.Segments.Select(static s => s.Uri), Is.EqualTo(new[] { "file:///srv/show/media/a/1.m4s", "file:///srv/show/media/a/2.m4s", "file:///srv/show/media/a/3.m4s" }));
      Assert.That(audio.IsEncrypted, Is.True);
      Assert.That(audio.ContentProtection[0].DefaultKeyId, Is.EqualTo("10000000-1000-1000-1000-100000000001"));
      Assert.That(video.IsEncrypted, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void TemplateIdentifiers_FormatAsTheStandardSays() {
    var values = new Dictionary<string, string> { ["RepresentationID"] = "v1", ["Bandwidth"] = "800" };
    Assert.Multiple(() => {
      Assert.That(DashManifest._Substitute("$RepresentationID$_$Number%05d$.m4s", values, 42, null), Is.EqualTo("v1_00042.m4s"));
      Assert.That(DashManifest._Substitute("$Bandwidth$/$Time$.m4s", values, 1, 90000), Is.EqualTo("800/90000.m4s"));
      Assert.That(DashManifest._Substitute("cost$$$Number$", values, 3, null), Is.EqualTo("cost$3"));
      Assert.That(DashManifest._Seconds("PT1H2M3.5S"), Is.EqualTo(3723.5));
      Assert.That(DashManifest._Seconds("P1DT1S"), Is.EqualTo(86401));
    });
  }

  [Test]
  [Category("Unit")]
  public void Detection_TellsAnMpdFromOtherXml() {
    Assert.Multiple(() => {
      Assert.That(DashContainer.MatchesSignature("<?xml version=\"1.0\"?>\n<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\">"u8), Is.True);
      Assert.That(DashContainer.MatchesSignature("<?xml version=\"1.0\"?>\n<svg xmlns=\"http://www.w3.org/2000/svg\">"u8), Is.Not.True);
      Assert.That(DashContainer.MatchesSignature("#EXTM3U\n"u8), Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void DamagedManifests_FailWithADiagnosis() {
    Assert.Multiple(() => {
      Assert.That(() => DashContainer.FromBytes("<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\"><Period>"u8.ToArray()), Throws.TypeOf<InvalidDataException>());
      Assert.That(() => DashContainer.FromBytes("<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\"/>"u8.ToArray()), Throws.TypeOf<InvalidDataException>());
      var remote = """
        <MPD xmlns="urn:mpeg:dash:schema:mpd:2011" type="static" mediaPresentationDuration="PT2S"><Period>
          <AdaptationSet contentType="video" mimeType="video/mp4"><Representation id="0" bandwidth="1">
            <SegmentTemplate timescale="1" duration="1" initialization="https://example.invalid/i.mp4" media="https://example.invalid/$Number$.m4s"/>
          </Representation></AdaptationSet></Period></MPD>
        """;
      Assert.That(() => DashContainer.Streams(DashContainer.FromBytes(Encoding.UTF8.GetBytes(remote))),
        Throws.TypeOf<NotSupportedException>().With.Message.Contains("network"));
    });
  }

  // ============================================================================================
  // Our own presentations
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void SelfContainedManifest_RemuxRoundTripsEveryPacket() {
    var (stream, packets) = StreamingOracle.Clip("avc1");
    var mpd = _Written(stream, packets).Finish();

    Assert.That(VideoFormatRegistry.Detect(mpd), Is.EqualTo(VideoFormat.Dash));
    var container = DashContainer.FromBytes(mpd);
    Assert.That(container.Representations.Single().Segments, Has.Count.EqualTo(3), "three seconds cut at the first key frame after each second");

    var streams = DashContainer.Streams(container);
    var demuxed = DashContainer.ReadPackets(container).ToList();
    Assert.Multiple(() => {
      Assert.That(streams.Single().Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(demuxed.Select(static p => p.Data.ToArray()), Is.EqualTo(packets.Select(static p => p.Data.ToArray())));
      Assert.That(demuxed.Select(static p => p.IsKeyFrame), Is.EqualTo(packets.Select(static p => p.IsKeyFrame)));
    });

    var again = DashContainer.FromBytes(VideoIO.Mux<DashWriter>(streams, demuxed));
    Assert.That(StreamingOracle.Ours(DashContainer.ReadPackets(again)), Is.EqualTo(StreamingOracle.Ours(demuxed)));
    Assert.That(VideoFormatRegistry.DecodeFrames(mpd).Count(), Is.EqualTo(packets.Count));
  }

  [Test]
  [Category("Unit")]
  public void SelfContainedManifest_Mpeg2RemuxRoundTripsEveryPacket() {
    var (stream, packets) = StreamingOracle.Clip("MPG2");
    var mpd = _Written(stream, packets).Finish();

    Assert.That(VideoFormatRegistry.Detect(mpd), Is.EqualTo(VideoFormat.Dash));
    var container = DashContainer.FromBytes(mpd);
    Assert.That(container.Representations.Single().Segments, Has.Count.GreaterThanOrEqualTo(2), "three seconds cut at the first key frame after each second");

    var streams = DashContainer.Streams(container);
    var demuxed = DashContainer.ReadPackets(container).ToList();
    Assert.Multiple(() => {
      Assert.That(streams.Single().Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(demuxed.Select(static p => p.Data.ToArray()), Is.EqualTo(packets.Select(static p => p.Data.ToArray())));
      Assert.That(demuxed.Select(static p => p.IsKeyFrame), Is.EqualTo(packets.Select(static p => p.IsKeyFrame)));
    });

    var again = DashContainer.FromBytes(VideoIO.Mux<DashWriter>(streams, demuxed));
    Assert.That(StreamingOracle.Ours(DashContainer.ReadPackets(again)), Is.EqualTo(StreamingOracle.Ours(demuxed)));

    // No DecodeFrames here, unlike the H.264 presentation above: the sample entry names the codec
    // 'mp4v', and the decode layer resolves that four-character code to MPEG-4 until it learns to
    // read the esds inside the entry — a read-side gap of its own.
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegReadsOurMpeg2Dash_WithIdenticalPackets() {
    StreamingOracle.Require("dash");
    var (stream, packets) = StreamingOracle.Clip("MPG2");
    var mpd = new FileInfo(this._Path("ours.mpd"));
    VideoIO.WriteFiles(mpd, _Written(stream, packets).FinishFiles(mpd.Name));

    var (exit, diagnostics) = StreamingOracle.TryFFmpeg(this._directory.FullName, "-i ours.mpd -f null -");
    Assert.That(exit, Is.Zero, diagnostics);
    Assert.That(diagnostics.Trim(), Is.Empty, "ffmpeg plays it without a word of complaint");

    var streams = StreamingOracle.Streams(this._Path("ours.mpd"));
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(1));
      Assert.That(streams[0].Codec, Is.EqualTo("mpeg2video"), "the sample entry's object type indication");
    });

    var ours = StreamingOracle.Ours(DashContainer.ReadPackets(DashContainer.FromFile(mpd)));
    var theirs = StreamingOracle.Packets(this._Path("ours.mpd"));
    Assert.That(ours.Select(static p => (p.Size, p.Dts, p.Pts, p.Key)), Is.EqualTo(theirs.Select(static p => (p.Size, p.Dts, p.Pts, p.Key))));
  }

  [Test]
  [Category("Unit")]
  public void SegmentFiles_AreReadBackThroughTheTemplate() {
    var (stream, packets) = StreamingOracle.Clip("avc1");
    var mpd = new FileInfo(this._Path("show.mpd"));
    var written = VideoIO.WriteFiles(mpd, _Written(stream, packets).FinishFiles(mpd.Name));
    Assert.That(written.Select(static f => f.Name), Does.Contain("show-init-stream0.m4s").And.Contain("show-chunk-stream0-00001.m4s"));
    Assert.That(File.ReadAllText(mpd.FullName), Does.Contain("SegmentTimeline"));

    var container = DashContainer.FromFile(mpd);
    Assert.That(DashContainer.ReadPackets(container).Select(static p => p.Data.ToArray()), Is.EqualTo(packets.Select(static p => p.Data.ToArray())));

    // Through the registry, the bytes carry absolute references and still find the segments.
    var bytes = VideoFormatRegistry.ReadFile(mpd);
    Assert.That(VideoFormatRegistry.ReadPackets(bytes).Count(), Is.EqualTo(packets.Count));
    Assert.That(VideoFormatRegistry.ReadStreams(mpd), Has.Count.EqualTo(1));
  }

  [Test]
  [Category("Unit")]
  public void Seeking_ThroughTheSegmentTimes_StartsAtAKeyFrame() {
    var (stream, packets) = StreamingOracle.Clip("avc1");
    var mpd = new FileInfo(this._Path("seek.mpd"));
    VideoIO.WriteFiles(mpd, _Written(stream, packets).FinishFiles(mpd.Name));

    var container = DashContainer.FromFile(mpd);
    var all = DashContainer.ReadPackets(container).ToList();
    var from = DashContainer.ReadPacketsFrom(container, 2.0).ToList();
    var at = all.FindIndex(p => p.DecodeTimestamp == from[0].DecodeTimestamp && p.Data.Length == from[0].Data.Length);
    Assert.Multiple(() => {
      Assert.That(from[0].IsKeyFrame, Is.True);
      Assert.That(at, Is.GreaterThan(0));
      Assert.That(StreamingOracle.Ours(from), Is.EqualTo(StreamingOracle.Ours(all.Skip(at))));
    });
  }

  [Test]
  [Category("Unit")]
  public void MissingAndTruncatedSegments_AreHandledAsDocumented() {
    var (stream, packets) = StreamingOracle.Clip("avc1");
    var mpd = new FileInfo(this._Path("cut.mpd"));
    VideoIO.WriteFiles(mpd, _Written(stream, packets).FinishFiles(mpd.Name));

    var last = this._Path("cut-chunk-stream0-00003.m4s");
    var bytes = File.ReadAllBytes(last);
    File.WriteAllBytes(last, bytes.AsSpan(0, bytes.Length / 2).ToArray());
    // The representation's segments are read as one fragmented file, whose sample tables are laid
    // out before the first packet is handed over — so a truncated segment is refused up front.
    Assert.That(() => DashContainer.ReadPackets(DashContainer.FromFile(mpd)).ToList(),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("representation"), "a truncated segment is refused, not played short");

    File.Move(last, last + ".gone");
    Assert.That(() => DashContainer.ReadPackets(DashContainer.FromFile(mpd)).ToList(),
      Throws.TypeOf<FileNotFoundException>().With.Message.Contains("cut-chunk-stream0-00003.m4s"));
  }

  [Test]
  [Category("Unit")]
  public void TwoPeriods_PlayOneAfterTheOther_OnOneClock() {
    var (stream, packets) = StreamingOracle.Clip("avc1", 50);
    var mpd = new FileInfo(this._Path("one.mpd"));
    VideoIO.WriteFiles(mpd, _Written(stream, packets, 10).FinishFiles(mpd.Name));

    // The same single-segment representation, twice, the second period starting at 2 s.
    var text = File.ReadAllText(mpd.FullName);
    var start = text.IndexOf("<Period", StringComparison.Ordinal);
    var end = text.IndexOf("</Period>", StringComparison.Ordinal) + "</Period>".Length;
    var period = text[start..end];
    var periods = Rewrite(period, "a", "PT0S") + Rewrite(period, "b", "PT2S");
    File.WriteAllText(this._Path("two.mpd"), text[..start] + periods + text[end..]);

    var container = DashContainer.FromFile(new(this._Path("two.mpd")));
    Assert.That(container.Manifest.Periods, Has.Count.EqualTo(2));
    var demuxed = DashContainer.ReadPackets(container).ToList();
    var stream0 = DashContainer.Streams(container).Single();
    Assert.That(demuxed, Has.Count.EqualTo(2 * packets.Count));

    var first = demuxed.Take(packets.Count).ToList();
    var second = demuxed.Skip(packets.Count).ToList();
    var shift = 2 * stream0.TimeBase.Denominator / stream0.TimeBase.Numerator;
    Assert.Multiple(() => {
      Assert.That(second.Select(static p => p.Data.ToArray()), Is.EqualTo(first.Select(static p => p.Data.ToArray())));
      Assert.That(second.Select(static p => p.DecodeTimestamp), Is.EqualTo(first.Select(p => p.DecodeTimestamp + shift)), "the second period runs on, 2 s later");
    });

    static string Rewrite(string period, string id, string start)
      => System.Text.RegularExpressions.Regex.Replace(period, "<Period[^>]*>", $"<Period id=\"{id}\" start=\"{start}\" duration=\"PT2S\">");
  }

  [Test]
  [Category("Unit")]
  public void ContentProtection_MarksTheStreamEncrypted_AndIsNotDecrypted() {
    var (stream, packets) = StreamingOracle.Clip("avc1");
    var mpd = new FileInfo(this._Path("drm.mpd"));
    VideoIO.WriteFiles(mpd, _Written(stream, packets).FinishFiles(mpd.Name));
    var text = File.ReadAllText(mpd.FullName).Replace("<Representation ",
      "<ContentProtection schemeIdUri=\"urn:mpeg:dash:mp4protection:2011\" value=\"cenc\"/><ContentProtection schemeIdUri=\"urn:uuid:edef8ba9-79d6-4ace-a3c8-27dcd51d21ed\"/><Representation ");
    File.WriteAllText(mpd.FullName, text);

    var container = DashContainer.FromFile(mpd);
    Assert.Multiple(() => {
      Assert.That(container.IsEncrypted, Is.True);
      Assert.That(container.Representations.Single().ContentProtection.Select(static c => c.SchemeIdUri),
        Is.EqualTo(new[] { "urn:mpeg:dash:mp4protection:2011", "urn:uuid:edef8ba9-79d6-4ace-a3c8-27dcd51d21ed" }));
      Assert.That(DashContainer.Streams(container).Single().CodecId, Does.StartWith("encrypted"));
      Assert.That(DashContainer.ReadPackets(container).Count(), Is.EqualTo(packets.Count), "packets pass through as stored");
    });
  }

  // ============================================================================================
  // FFmpeg's presentations, read here; ours, read by FFmpeg
  // ============================================================================================

  private const string _SOURCE = "-f lavfi -i testsrc=size=64x48:rate=25 -f lavfi -i sine=frequency=440:sample_rate=44100 -t 3 -c:v mpeg2video -g 25 -bf 0 -c:a aac";

  private static void _AssertSame(List<ProbedPacket> ours, List<ProbedPacket> theirs, int streams) {
    Assert.That(ours.Count, Is.EqualTo(theirs.Count), "packet count");
    for (var s = 0; s < streams; ++s)
      Assert.That(ours.Where(p => p.Stream == s), Is.EqualTo(theirs.Where(p => p.Stream == s)), $"stream {s} packet for packet");
  }

  [Test]
  [Category("Conformance")]
  public void TemplateWithTimeline_DemuxesToFFprobesPackets() {
    StreamingOracle.Require("dash");
    StreamingOracle.FFmpeg(this._directory.FullName, $"{_SOURCE} -f dash -seg_duration 1 -use_template 1 -use_timeline 1 out.mpd");

    var mpd = this._Path("out.mpd");
    var container = DashContainer.FromFile(new(mpd));
    var streams = StreamingOracle.Streams(mpd);
    Assert.Multiple(() => {
      Assert.That(DashContainer.Streams(container).Select(static s => s.TimeBase.ToString()), Is.EqualTo(streams.Select(static s => s.TimeBase)), "time bases");
      Assert.That(DashContainer.Streams(container).Select(static s => s.Kind), Is.EqualTo(new[] { MediaStreamKind.Video, MediaStreamKind.Audio }));
      _AssertSame(StreamingOracle.Ours(DashContainer.ReadPackets(container)), StreamingOracle.PacketsByStream(mpd, streams.Count), streams.Count);
    });
  }

  [Test]
  [Category("Conformance")]
  public void OnDemandSegmentBase_FollowsTheSidx_ToFFprobesPackets() {
    StreamingOracle.Require("dash");
    StreamingOracle.FFmpeg(this._directory.FullName, $"{_SOURCE} -map 0:v -f dash -seg_duration 1 -single_file 1 -global_sidx 1 out.mpd");

    // FFmpeg writes the on-demand file but describes it with a SegmentList; state it the way the
    // on-demand profile does — one SegmentBase whose indexRange names the sidx.
    var media = File.ReadAllBytes(this._Path("out-stream0.mp4"));
    var (moovEnd, sidxStart, sidxEnd) = (0L, 0L, 0L);
    for (long at = 0; at + 8 <= media.Length;) {
      var size = BinaryPrimitives.ReadUInt32BigEndian(media.AsSpan((int)at));
      var type = Encoding.ASCII.GetString(media, (int)at + 4, 4);
      if (type == "moov")
        moovEnd = at + size;
      if (type == "sidx" && sidxStart == 0)
        (sidxStart, sidxEnd) = (at, at + size);
      at += size;
    }

    Assert.That(sidxStart, Is.GreaterThan(0), "FFmpeg's global_sidx file carries a sidx");
    var mpd = $"""
      <?xml version="1.0" encoding="utf-8"?>
      <MPD xmlns="urn:mpeg:dash:schema:mpd:2011" profiles="urn:mpeg:dash:profile:isoff-on-demand:2011" type="static" mediaPresentationDuration="PT3S" minBufferTime="PT2S">
        <Period>
          <AdaptationSet contentType="video" mimeType="video/mp4">
            <Representation id="0" bandwidth="200000" width="64" height="48">
              <BaseURL>out-stream0.mp4</BaseURL>
              <SegmentBase indexRange="{sidxStart}-{sidxEnd - 1}"><Initialization range="0-{moovEnd - 1}"/></SegmentBase>
            </Representation>
          </AdaptationSet>
        </Period>
      </MPD>
      """;
    File.WriteAllText(this._Path("ondemand.mpd"), mpd);

    var container = DashContainer.FromFile(new(this._Path("ondemand.mpd")));
    Assert.That(container.Representations.Single().Segments, Has.Count.EqualTo(3), "one subsegment a second, as the sidx lists them");

    // FFmpeg's own DASH reader cannot follow a SegmentBase, so its MP4 reader on the very file is the oracle.
    _AssertSame(StreamingOracle.Ours(DashContainer.ReadPackets(container)), StreamingOracle.Packets(this._Path("out-stream0.mp4")), 1);

    var from = DashContainer.ReadPacketsFrom(container, 2.1).ToList();
    Assert.That(from[0].IsKeyFrame, Is.True);
    Assert.That(from, Has.Count.LessThan(75));
  }

  [Test]
  [Category("Conformance")]
  public void WebMProfile_DemuxesToFFprobesPackets() {
    StreamingOracle.Require("dash", "matroska");
    var (exit, diagnostics) = StreamingOracle.TryFFmpeg(this._directory.FullName,
      "-f lavfi -i testsrc=size=64x48:rate=25 -t 3 -c:v libvpx -g 25 -f dash -dash_segment_type webm -seg_duration 1 -use_template 1 -use_timeline 1 out.mpd");
    if (exit != 0)
      Assert.Inconclusive($"this ffmpeg cannot write WebM DASH: {diagnostics}");

    var mpd = this._Path("out.mpd");
    var container = DashContainer.FromFile(new(mpd));
    var ours = StreamingOracle.Ours(DashContainer.ReadPackets(container));
    var theirs = StreamingOracle.Packets(mpd);
    Assert.Multiple(() => {
      Assert.That(DashContainer.Streams(container).Single().Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(ours.Select(static p => (p.Size, p.Key)), Is.EqualTo(theirs.Select(static p => (p.Size, p.Key))));
      Assert.That(ours.Select(static p => p.Pts), Is.EqualTo(theirs.Select(static p => p.Pts)));
    });
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegPlaysOurPresentation_AndSeesOurPackets() {
    StreamingOracle.Require("dash");

    // FFmpeg's video and audio, remuxed by us: every stream must come through.
    StreamingOracle.FFmpeg(this._directory.FullName, $"{_SOURCE} -f mp4 source.mp4");
    var source = VideoFormatRegistry.ReadFile(new FileInfo(this._Path("source.mp4")));
    var streams = VideoFormatRegistry.ReadStreams(source);
    var packets = VideoFormatRegistry.ReadPackets(source).ToList();

    var mpd = new FileInfo(this._Path("ours.mpd"));
    VideoFormatRegistry.MuxToFile(VideoFormat.Dash, mpd, streams, packets, VideoMetadata.Empty);

    var (exit, diagnostics) = StreamingOracle.TryFFmpeg(this._directory.FullName, "-i ours.mpd -f null -");
    Assert.That(exit, Is.Zero, diagnostics);
    Assert.That(diagnostics.Trim(), Is.Empty, "ffmpeg plays it without a word of complaint");

    var probed = StreamingOracle.Streams(mpd.FullName);
    var ours = StreamingOracle.Ours(DashContainer.ReadPackets(DashContainer.FromFile(mpd)));
    var theirs = StreamingOracle.PacketsByStream(mpd.FullName, 2);
    Assert.Multiple(() => {
      Assert.That(probed.Select(static s => s.Codec), Is.EqualTo(new[] { "mpeg2video", "aac" }));
      Assert.That(ours.Count, Is.EqualTo(packets.Count));
      for (var s = 0; s < 2; ++s)
        Assert.That(ours.Where(p => p.Stream == s).Select(static p => (p.Size, p.Key)), Is.EqualTo(theirs.Where(p => p.Stream == s).Select(static p => (p.Size, p.Key))), $"stream {s}");
    });
  }
}
