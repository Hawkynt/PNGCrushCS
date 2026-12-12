using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Hls;
using FileFormat.MpegTs;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Hls;

[TestFixture]
public sealed class HlsContainerTests {

  private DirectoryInfo _directory = null!;

  [SetUp]
  public void SetUp() => this._directory = Directory.CreateTempSubdirectory("hls");

  [TearDown]
  public void TearDown() {
    try { this._directory.Delete(recursive: true); } catch { /* best effort */ }
  }

  private string _Path(string name) => Path.Combine(this._directory.FullName, name);



  /// <summary>MPEG-2 video for MPEG-TS segments; H.264 with its avcC sample entry for fragmented MP4 ones.</summary>
  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Clip(HlsSegmentFormat format)
    => StreamingOracle.Clip(format == HlsSegmentFormat.FragmentedMp4 ? "avc1" : "MPG2");

  // ============================================================================================
  // Playlist grammar
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void MediaPlaylist_ParsesEveryTagThatShapesSegments() {
    const string text = """
      #EXTM3U
      #EXT-X-VERSION:4
      #EXT-X-TARGETDURATION:6
      #EXT-X-MEDIA-SEQUENCE:7
      #EXT-X-DISCONTINUITY-SEQUENCE:2
      #EXT-X-PLAYLIST-TYPE:VOD
      #EXT-X-PROGRAM-DATE-TIME:2020-01-02T03:04:05.000Z
      #EXT-X-KEY:METHOD=AES-128,URI="k.key",IV=0x0102
      #EXT-X-MAP:URI="init.mp4",BYTERANGE="100@0"
      #EXTINF:5.5,first
      #EXT-X-BYTERANGE:1000@100
      all.mp4
      #EXTINF:4.5,
      #EXT-X-BYTERANGE:500
      all.mp4
      #EXT-X-DISCONTINUITY
      #EXT-X-KEY:METHOD=NONE
      #EXTINF:3,
      #EXT-X-GAP
      gap.mp4
      #EXT-X-ENDLIST
      """;

    var playlist = HlsPlaylist.Parse(text);
    Assert.Multiple(() => {
      Assert.That(playlist.IsMaster, Is.False);
      Assert.That(playlist.Version, Is.EqualTo(4));
      Assert.That(playlist.TargetDuration, Is.EqualTo(6));
      Assert.That(playlist.EndList, Is.True);
      Assert.That(playlist.Segments, Has.Count.EqualTo(3));
      Assert.That(playlist.Segments.Select(static s => s.SequenceNumber), Is.EqualTo(new long[] { 7, 8, 9 }));
      Assert.That(playlist.Segments[0].Title, Is.EqualTo("first"));
      Assert.That((playlist.Segments[0].Offset, playlist.Segments[0].Length), Is.EqualTo(((long?)100, (long?)1000)));
      // §4.3.2.2: no offset means "where the previous sub-range of the same resource ended".
      Assert.That((playlist.Segments[1].Offset, playlist.Segments[1].Length), Is.EqualTo(((long?)1100, (long?)500)));
      Assert.That(playlist.Segments[0].Key!.Method, Is.EqualTo("AES-128"));
      Assert.That(playlist.Segments[0].Key!.InitializationVector![15], Is.EqualTo(2));
      Assert.That(playlist.Segments[0].Map!.Uri, Is.EqualTo("init.mp4"));
      Assert.That(playlist.Segments[2].Key, Is.Null);
      Assert.That(playlist.Segments[2].Discontinuity, Is.True);
      Assert.That(playlist.Segments[2].DiscontinuitySequence, Is.EqualTo(3));
      Assert.That(playlist.Segments[2].Gap, Is.True);
      Assert.That(playlist.Segments[1].ProgramDateTime, Is.EqualTo(new DateTimeOffset(2020, 1, 2, 3, 4, 10, 500, TimeSpan.Zero)));
    });
  }

  [Test]
  [Category("Unit")]
  public void MasterPlaylist_ListsVariantsAndRenditionsInFileOrderOnce() {
    const string text = """
      #EXTM3U
      #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="aud",NAME="English",LANGUAGE="en",DEFAULT=YES,AUTOSELECT=YES,URI="audio.m3u8"
      #EXT-X-STREAM-INF:BANDWIDTH=1280000,AVERAGE-BANDWIDTH=1000000,RESOLUTION=640x360,FRAME-RATE=25.000,CODECS="avc1.4d401e,mp4a.40.2",AUDIO="aud"
      low.m3u8
      #EXT-X-STREAM-INF:BANDWIDTH=2560000,RESOLUTION=1280x720,AUDIO="aud"
      high.m3u8
      #EXT-X-STREAM-INF:BANDWIDTH=2560000,RESOLUTION=1280x720,AUDIO="aud"
      low.m3u8
      """;

    var playlist = HlsPlaylist.Parse(text);
    Assert.Multiple(() => {
      Assert.That(playlist.IsMaster, Is.True);
      Assert.That(playlist.Variants, Has.Count.EqualTo(3));
      Assert.That(playlist.Variants[0].Width, Is.EqualTo(640));
      Assert.That(playlist.Variants[0].Codecs, Is.EqualTo("avc1.4d401e,mp4a.40.2"));
      Assert.That(playlist.Variants[0].FrameRate, Is.EqualTo(25.0));
      Assert.That(playlist.Renditions.Single().Language, Is.EqualTo("en"));
      Assert.That(playlist.PlaylistUris, Is.EqualTo(new[] { "audio.m3u8", "low.m3u8", "high.m3u8" }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Detection_NeedsAnHlsTag_ButAcceptsAByteOrderMark() {
    Assert.Multiple(() => {
      Assert.That(HlsContainer.MatchesSignature("#EXTM3U\n#EXT-X-VERSION:3\n"u8), Is.True);
      Assert.That(HlsContainer.MatchesSignature("﻿#EXTM3U\n#EXTINF:1,\na.ts\n"u8.ToArray().AsSpan()), Is.True);
      Assert.That(HlsContainer.MatchesSignature("#EXTM3U\nsong.mp3\n"u8), Is.Null);
      Assert.That(HlsContainer.MatchesSignature("RIFF...."u8), Is.False);
      Assert.That(VideoFormatRegistry.Detect(Encoding.ASCII.GetBytes("#EXTM3U\n#EXT-X-TARGETDURATION:2\n")), Is.EqualTo(VideoFormat.Hls));
    });
  }

  [Test]
  [Category("Unit")]
  public void DamagedPlaylists_AreRefusedByName() {
    Assert.Multiple(() => {
      Assert.That(() => HlsContainer.FromBytes("not a playlist"u8.ToArray()), Throws.TypeOf<InvalidDataException>());
      Assert.That(() => HlsPlaylist.Parse("#EXTM3U\n#EXTINF:abc,\na.ts\n"), Throws.TypeOf<InvalidDataException>());
      Assert.That(() => HlsPlaylist.Parse("#EXTM3U\n#EXT-X-BYTERANGE:-5\na.ts\n"), Throws.TypeOf<InvalidDataException>());
      // A relative reference with no location to resolve it against.
      Assert.That(() => HlsContainer.Streams(HlsContainer.FromBytes("#EXTM3U\n#EXTINF:1,\nseg0.ts\n#EXT-X-ENDLIST\n"u8.ToArray())),
        Throws.TypeOf<InvalidDataException>().With.Message.Contains("relative"));
      // The network is never touched.
      Assert.That(() => HlsContainer.Streams(HlsContainer.FromBytes("#EXTM3U\n#EXTINF:1,\nhttps://example.invalid/seg0.ts\n#EXT-X-ENDLIST\n"u8.ToArray())),
        Throws.TypeOf<NotSupportedException>().With.Message.Contains("network"));
      Assert.That(() => HlsContainer.Streams(HlsContainer.FromBytes("#EXTM3U\n#EXT-X-KEY:METHOD=AES-128,URI=\"skd://x\",KEYFORMAT=\"com.apple.streamingkeydelivery\"\n#EXTINF:1,\ndata:video/mp2t;base64,AAAA\n"u8.ToArray())),
        Throws.TypeOf<NotSupportedException>().With.Message.Contains("KEYFORMAT"));
    });
  }

  // ============================================================================================
  // Our writer, our reader
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void SelfContainedPlaylist_RemuxRoundTripsEveryPacket([Values] HlsSegmentFormat format) {
    var (stream, packets) = _Clip(format);
    var writer = HlsWriter.Create([stream], VideoMetadata.Empty, new() { SegmentDuration = 1, SegmentFormat = format });
    foreach (var packet in packets)
      writer.WritePacket(packet);
    var playlist = writer.Finish();

    Assert.That(VideoFormatRegistry.Detect(playlist), Is.EqualTo(VideoFormat.Hls));
    var container = HlsContainer.FromBytes(playlist);
    Assert.That(container.Playlist.Segments, Has.Count.GreaterThanOrEqualTo(2), "three seconds, cut at the first key frame after each second");

    var streams = HlsContainer.Streams(container);
    var demuxed = HlsContainer.ReadPackets(container).ToList();
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(1));
      Assert.That(streams[0].Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(demuxed.Select(static p => p.Data.ToArray()), Is.EqualTo(packets.Select(static p => p.Data.ToArray())));
      Assert.That(demuxed.Select(static p => p.IsKeyFrame), Is.EqualTo(packets.Select(static p => p.IsKeyFrame)));
    });

    // Remux the demuxed packets again: the second generation is the first.
    var remux = HlsWriter.Create(streams, VideoMetadata.Empty, new() { SegmentDuration = 1, SegmentFormat = format });
    foreach (var packet in demuxed)
      remux.WritePacket(packet);
    var again = HlsContainer.FromBytes(remux.Finish());
    var second = HlsContainer.ReadPackets(again).ToList();
    Assert.That(StreamingOracle.Ours(second), Is.EqualTo(StreamingOracle.Ours(demuxed)));

    // And the pictures decode.
    Assert.That(VideoFormatRegistry.DecodeFrames(playlist).Count(), Is.EqualTo(packets.Count));
  }

  [Test]
  [Category("Unit")]
  public void EncryptedPresentation_DecryptsWithItsKeyFile() {
    var (stream, packets) = StreamingOracle.Clip("MPG2");
    var key = Enumerable.Range(1, 16).Select(static i => (byte)(i * 7)).ToArray();
    var files = VideoIO.MuxFiles<HlsWriter>("enc.m3u8", [stream], packets);
    Assert.That(files, Has.Count.GreaterThanOrEqualTo(3), "unencrypted defaults: the playlist and its segments");

    var writer = HlsWriter.Create([stream], VideoMetadata.Empty, new() { SegmentDuration = 1, EncryptionKey = key });
    foreach (var packet in packets)
      writer.WritePacket(packet);
    var written = VideoIO.WriteFiles(new(this._Path("enc.m3u8")), writer.FinishFiles("enc.m3u8"));
    Assert.That(written.Select(static f => f.Name), Does.Contain("enc.key"));
    Assert.That(File.ReadAllBytes(this._Path("enc0.ts"))[0], Is.Not.EqualTo((byte)0x47), "the segment on disk is ciphertext");

    var container = HlsContainer.FromFile(new(this._Path("enc.m3u8")));
    Assert.That(container.IsEncrypted, Is.True);
    var demuxed = HlsContainer.ReadPackets(container).ToList();
    Assert.That(demuxed.Select(static p => p.Data.ToArray()), Is.EqualTo(packets.Select(static p => p.Data.ToArray())));
  }

  [Test]
  [Category("Unit")]
  public void ReadFile_MakesRelativeReferencesAbsolute_SoBytesStillFindTheSegments() {
    var (stream, packets) = StreamingOracle.Clip("MPG2");
    var playlist = new FileInfo(this._Path("rel.m3u8"));
    VideoIO.Mux<HlsWriter>(playlist, [stream], packets);

    Assert.That(File.ReadAllText(playlist.FullName), Does.Contain("\nrel0.ts\n"), "stored with relative references");
    var bytes = VideoFormatRegistry.ReadFile(playlist);
    Assert.That(Encoding.UTF8.GetString(bytes), Does.Contain("file:///").Or.Contain("file://"));
    Assert.That(VideoFormatRegistry.ReadPackets(bytes).Count(), Is.EqualTo(packets.Count));
    Assert.That(VideoFormatRegistry.ReadStreams(playlist), Has.Count.EqualTo(1));
  }

  [Test]
  [Category("Unit")]
  public void MasterPlaylist_FromOurWriter_OpensItsVariant() {
    var (stream, packets) = StreamingOracle.Clip("MPG2");
    var writer = HlsWriter.Create([stream], VideoMetadata.Empty, new() { SegmentDuration = 1, WriteMasterPlaylist = true });
    foreach (var packet in packets)
      writer.WritePacket(packet);
    VideoIO.WriteFiles(new(this._Path("master.m3u8")), writer.FinishFiles("master.m3u8"));

    var container = HlsContainer.FromFile(new(this._Path("master.m3u8")));
    Assert.Multiple(() => {
      Assert.That(container.Playlist.IsMaster, Is.True);
      Assert.That(container.Playlist.Variants.Single().Width, Is.EqualTo(64));
      Assert.That(container.MediaPlaylists.Single().Location, Does.EndWith("master_media.m3u8"));
      Assert.That(HlsContainer.ReadPackets(container).Count(), Is.EqualTo(packets.Count));
    });
  }

  [Test]
  [Category("Unit")]
  public void Seeking_ThroughThePlaylistIndex_StartsAtTheKeyFrameOfThatSegment() {
    var (stream, packets) = StreamingOracle.Clip("MPG2");
    var playlist = new FileInfo(this._Path("seek.m3u8"));
    var writer = HlsWriter.Create([stream], VideoMetadata.Empty, new() { SegmentDuration = 1 });
    foreach (var packet in packets)
      writer.WritePacket(packet);
    VideoIO.WriteFiles(playlist, writer.FinishFiles(playlist.Name));

    var container = HlsContainer.FromFile(playlist);
    var segments = container.Playlist.Segments;
    Assert.That(segments.Count, Is.GreaterThanOrEqualTo(2));
    var lastStart = segments.Take(segments.Count - 1).Sum(static s => s.Duration);
    Assert.That(HlsContainer.SegmentAt(container.Playlist, lastStart + 0.05), Is.EqualTo(segments.Count - 1));

    var all = HlsContainer.ReadPackets(container).ToList();
    var fromLast = HlsContainer.ReadPacketsFrom(container, lastStart + 0.05).ToList();
    var at = all.FindIndex(p => p.DecodeTimestamp == fromLast[0].DecodeTimestamp && p.Data.Length == fromLast[0].Data.Length);
    Assert.Multiple(() => {
      Assert.That(fromLast[0].IsKeyFrame, Is.True);
      Assert.That(at, Is.GreaterThan(0));
      Assert.That(fromLast.Count, Is.LessThan(all.Count));
      Assert.That(StreamingOracle.Ours(fromLast), Is.EqualTo(StreamingOracle.Ours(all.Skip(at))));
    });
  }

  [Test]
  [Category("Unit")]
  public void MissingAndTruncatedSegments_AreHandledAsDocumented() {
    var (stream, packets) = StreamingOracle.Clip("MPG2");
    var playlist = new FileInfo(this._Path("cut.m3u8"));
    var writer = HlsWriter.Create([stream], VideoMetadata.Empty, new() { SegmentDuration = 1 });
    foreach (var packet in packets)
      writer.WritePacket(packet);
    VideoIO.WriteFiles(playlist, writer.FinishFiles(playlist.Name));

    // A live playlist that has not been closed yet is read as far as it goes.
    var text = File.ReadAllText(playlist.FullName).Replace("#EXT-X-ENDLIST\n", string.Empty);
    File.WriteAllText(playlist.FullName, text);
    Assert.That(HlsContainer.ReadPackets(HlsContainer.FromFile(playlist)).Count(), Is.EqualTo(packets.Count));

    // A truncated segment is refused by name once the walk reaches the unit it cuts through, as the
    // transport stream reader refuses a truncated file; what came before it has been handed out.
    var last = this._Path("cut2.ts");
    var bytes = File.ReadAllBytes(last);
    File.WriteAllBytes(last, bytes.AsSpan(0, bytes.Length / 2).ToArray());
    var handed = 0;
    Assert.That(() => { foreach (var _ in HlsContainer.ReadPackets(HlsContainer.FromFile(playlist))) ++handed; },
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("cut.m3u8"));
    Assert.That(handed, Is.InRange(20, packets.Count - 1));

    // A segment that is not there is named.
    File.Move(last, last + ".gone");
    Assert.That(() => HlsContainer.Streams(HlsContainer.FromFile(playlist)), Throws.TypeOf<FileNotFoundException>().With.Message.Contains("cut2.ts"));
  }

  [Test]
  [Category("Unit")]
  public void PackedAudio_TakesItsClockFromTheId3Timestamp() {
    // Two ADTS frames of silence-shaped bytes: 7-byte header, 21 bytes each, 44.1 kHz stereo.
    static byte[] Adts() {
      var frame = new byte[21];
      frame[0] = 0xFF; frame[1] = 0xF1; frame[2] = 0x50; frame[3] = 0x80;
      frame[4] = (byte)(21 >> 3); frame[5] = (byte)((21 & 7) << 5 | 0x1F); frame[6] = 0xFC;
      return frame;
    }

    static byte[] Segment(long timestamp) {
      var owner = Encoding.ASCII.GetBytes("com.apple.streaming.transportStreamTimestamp\0");
      var priv = new byte[10 + owner.Length + 8];
      "PRIV"u8.CopyTo(priv);
      BinaryPrimitives.WriteUInt32BigEndian(priv.AsSpan(4), (uint)(owner.Length + 8));
      owner.CopyTo(priv, 10);
      BinaryPrimitives.WriteUInt64BigEndian(priv.AsSpan(10 + owner.Length), (ulong)timestamp);
      var id3 = new byte[10 + priv.Length];
      "ID3"u8.CopyTo(id3);
      id3[3] = 4;
      id3[9] = (byte)priv.Length;
      priv.CopyTo(id3, 10);
      return [.. id3, .. Adts(), .. Adts()];
    }

    File.WriteAllBytes(this._Path("a0.aac"), Segment(900_000));
    File.WriteAllBytes(this._Path("a1.aac"), Segment(900_000 + 2 * 1024 * 90_000 / 44_100));
    File.WriteAllText(this._Path("audio.m3u8"), "#EXTM3U\n#EXT-X-TARGETDURATION:1\n#EXTINF:0.046,\na0.aac\n#EXTINF:0.046,\na1.aac\n#EXT-X-ENDLIST\n");

    var container = HlsContainer.FromFile(new(this._Path("audio.m3u8")));
    var stream = HlsContainer.Streams(container).Single();
    var packets = HlsContainer.ReadPackets(container).ToList();
    Assert.Multiple(() => {
      Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Audio));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("mp4a")));
      Assert.That((stream.SampleRate, stream.Channels), Is.EqualTo((44_100, 2)));
      Assert.That(packets.Select(static p => p.Data.Length), Is.EqualTo(new[] { 21, 21, 21, 21 }));
      Assert.That(packets.Select(static p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 900_000, 902_089, 904_179, 906_268 }));
    });
  }

  // ============================================================================================
  // FFmpeg's presentations, read here; ours, read by FFmpeg
  // ============================================================================================

  private const string _SOURCE = "-f lavfi -i testsrc=size=64x48:rate=25 -f lavfi -i sine=frequency=440:sample_rate=44100 -t 3 -c:v mpeg2video -g 25 -bf 0 -c:a mp2";

  private void _AssertMatchesProbe(string playlist, string probeArguments = "") {
    var container = HlsContainer.FromFile(new(playlist));
    var ours = StreamingOracle.Ours(HlsContainer.ReadPackets(container));
    var theirs = StreamingOracle.Packets(playlist, probeArguments);
    var streams = StreamingOracle.Streams(playlist, probeArguments);

    Assert.Multiple(() => {
      Assert.That(HlsContainer.Streams(container), Has.Count.EqualTo(streams.Count), "stream count");
      Assert.That(HlsContainer.Streams(container).Select(static s => s.TimeBase.ToString()), Is.EqualTo(streams.Select(static s => s.TimeBase)), "time bases");
      Assert.That(ours.Count, Is.EqualTo(theirs.Count), "packet count");
      // Order within a stream is the demuxer's; across streams ffprobe interleaves by arrival, which
      // a reader concatenating segments reproduces stream by stream.
      // Key flags are compared one way only: without its parsers ffprobe leaves an MPEG-TS video packet
      // unflagged even where the random access indicator marks it, which this reader honours.
      for (var s = 0; s < streams.Count; ++s) {
        Assert.That(ours.Where(p => p.Stream == s).Select(static p => p with { Key = false }), Is.EqualTo(theirs.Where(p => p.Stream == s).Select(static p => p with { Key = false })), $"stream {s} packet for packet");
        var ourKeys = ours.Where(p => p.Stream == s && p.Key).Select(static p => p.Dts).ToHashSet();
        Assert.That(theirs.Where(p => p.Stream == s && p.Key && !ourKeys.Contains(p.Dts)), Is.Empty, $"stream {s} key frames FFmpeg flags");
      }
    });
  }

  [Test]
  [Category("Conformance")]
  public void ThreeSegmentTsPlaylist_DemuxesToFFprobesPackets() {
    StreamingOracle.Require("hls");
    StreamingOracle.FFmpeg(this._directory.FullName, $"{_SOURCE} -f hls -hls_time 1 -hls_list_size 0 -hls_segment_filename seg%d.ts index.m3u8");

    var container = HlsContainer.FromFile(new(this._Path("index.m3u8")));
    Assert.That(container.Playlist.Segments, Has.Count.EqualTo(3));
    this._AssertMatchesProbe(this._Path("index.m3u8"));
  }

  [Test]
  [Category("Conformance")]
  public void Fmp4Playlist_WithExtXMap_DemuxesAndDecodes() {
    StreamingOracle.Require("hls");
    // MPEG-4 Part 2 rather than MPEG-2: in MP4 both are 'mp4v', told apart only inside the esds.
    StreamingOracle.FFmpeg(this._directory.FullName, $"{_SOURCE.Replace("mpeg2video", "mpeg4")} -f hls -hls_time 1 -hls_list_size 0 -hls_segment_type fmp4 -hls_fmp4_init_filename init.mp4 -hls_segment_filename seg%d.m4s index.m3u8");

    var container = HlsContainer.FromFile(new(this._Path("index.m3u8")));
    Assert.That(container.Playlist.Segments[0].Map!.Uri, Is.EqualTo("init.mp4"));
    this._AssertMatchesProbe(this._Path("index.m3u8"));

    var frames = VideoFormatRegistry.DecodeFrames(new FileInfo(this._Path("index.m3u8"))).ToList();
    Assert.That(frames, Has.Count.EqualTo(75));
  }

  [Test]
  [Category("Conformance")]
  public void Aes128Playlist_DecryptsWithALocalKeyFile() {
    StreamingOracle.Require("hls");
    var key = RandomNumberGenerator.GetBytes(16);
    File.WriteAllBytes(this._Path("file.key"), key);
    File.WriteAllText(this._Path("key.info"), "file.key\n" + this._Path("file.key") + "\n" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)) + "\n");
    StreamingOracle.FFmpeg(this._directory.FullName, $"{_SOURCE} -f hls -hls_time 1 -hls_list_size 0 -hls_key_info_file key.info -hls_segment_filename seg%d.ts index.m3u8");

    var container = HlsContainer.FromFile(new(this._Path("index.m3u8")));
    Assert.That(container.IsEncrypted, Is.True);
    Assert.That(container.Playlist.Segments[0].Key!.InitializationVector, Is.Not.Null);
    this._AssertMatchesProbe(this._Path("index.m3u8"), "-allowed_extensions ALL");
  }

  [Test]
  [Category("Conformance")]
  public void ByteRangePlaylist_ReadsTheRangesItNames() {
    StreamingOracle.Require("hls");
    StreamingOracle.FFmpeg(this._directory.FullName, $"{_SOURCE} -f hls -hls_time 1 -hls_list_size 0 -hls_flags single_file index.m3u8");

    var container = HlsContainer.FromFile(new(this._Path("index.m3u8")));
    Assert.That(container.Playlist.Segments.All(static s => s.Length != null), Is.True);
    Assert.That(container.Playlist.Segments.Select(static s => s.Uri).Distinct().Count(), Is.EqualTo(1));
    this._AssertMatchesProbe(this._Path("index.m3u8"));
  }

  [Test]
  [Category("Conformance")]
  public void MasterPlaylistWithAudioRendition_ListsFFprobesStreams() {
    StreamingOracle.Require("hls");
    StreamingOracle.FFmpeg(this._directory.FullName,
      $"{_SOURCE} -map 0:v -map 1:a -f hls -hls_time 1 -hls_list_size 0 -master_pl_name master.m3u8 -var_stream_map \"v:0,agroup:aud a:0,agroup:aud,language:en\" -hls_segment_filename v%v_%d.ts v%v.m3u8");

    var container = HlsContainer.FromFile(new(this._Path("master.m3u8")));
    Assert.That(container.Playlist.IsMaster, Is.True);
    var streams = HlsContainer.Streams(container);

    // FFmpeg's muxer names the audio playlist both as the rendition and as a variant of its own.
    // FFmpeg 9 reads it once; FFmpeg 8.0 lists it twice, as two streams with the very same packets.
    // A playlist is one source of packets however often it is named, so identical copies count once.
    var theirs = StreamingOracle.Packets(this._Path("master.m3u8"))
      .GroupBy(static p => p.Stream)
      .Select(static g => g.Select(static p => (p.Pts, p.Size)).ToList())
      .Aggregate(new List<List<(long?, int)>>(), static (kept, sequence) => {
        if (!kept.Any(k => k.SequenceEqual(sequence)))
          kept.Add(sequence);
        return kept;
      });
    var counts = HlsContainer.ReadPackets(container).GroupBy(static p => p.StreamIndex).ToDictionary(static g => g.Key, static g => g.Count());
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(theirs.Count));
      Assert.That(streams.Select(static s => s.Kind), Does.Contain(MediaStreamKind.Video).And.Contain(MediaStreamKind.Audio));
      Assert.That(counts.Values.OrderBy(static v => v), Is.EqualTo(theirs.Select(static t => t.Count).OrderBy(static v => v)));
    });
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegPlaysOurSegmentedPresentation_WithoutAnError(
    [Values] HlsSegmentFormat format, [Values] bool encrypted, [Values] bool master) {
    StreamingOracle.Require("hls");
    var (stream, packets) = _Clip(format);
    var writer = HlsWriter.Create([stream], VideoMetadata.Empty, new() {
      SegmentDuration = 1,
      SegmentFormat = format,
      EncryptionKey = encrypted ? RandomNumberGenerator.GetBytes(16) : null,
      WriteMasterPlaylist = master,
    });
    foreach (var packet in packets)
      writer.WritePacket(packet);
    VideoIO.WriteFiles(new(this._Path("ours.m3u8")), writer.FinishFiles("ours.m3u8"));

    var (exit, diagnostics) = StreamingOracle.TryFFmpeg(this._directory.FullName, "-allowed_extensions ALL -i ours.m3u8 -f null -");
    Assert.That(exit, Is.Zero, diagnostics);
    Assert.That(diagnostics.Trim(), Is.Empty, "ffmpeg plays it without a word of complaint");

    // Every picture decodes. The key file is named '.key', which FFmpeg 9 refuses to open from a
    // playlist unless told every extension is allowed.
    StreamingOracle.FFmpeg(this._directory.FullName, "-allowed_extensions ALL -i ours.m3u8 -f rawvideo -pix_fmt rgb24 pictures.raw");
    Assert.That(new FileInfo(this._Path("pictures.raw")).Length, Is.EqualTo(64 * 48 * 3 * packets.Count));

    // What ffmpeg sees packet for packet is what we read back.
    var ours = StreamingOracle.Ours(HlsContainer.ReadPackets(HlsContainer.FromFile(new(this._Path("ours.m3u8")))));
    var theirs = StreamingOracle.Packets(this._Path("ours.m3u8"), "-allowed_extensions ALL");
    Assert.That(ours.Select(static p => (p.Size, p.Dts)), Is.EqualTo(theirs.Select(static p => (p.Size, p.Dts))));

    // Decoders and muxers expect no packet due for decoding after it is due for display.
    Assert.That(theirs.Where(static p => p.Dts > p.Pts), Is.Empty, "the presentation carries the reorder delay");
  }

  [Test]
  [Category("Conformance")]
  public void SampleAesTsSegments_DecryptAsFFmpegDecryptsThem() {
    StreamingOracle.Require("hls");

    // H.264 from this package's encoder, in Annex B with its parameter sets in band, as a TS
    // segment's elementary stream carries it; AAC from FFmpeg's own encoder, in ADTS.
    var (video, videoPackets) = _AnnexBH264();
    StreamingOracle.FFmpeg(this._directory.FullName, "-f lavfi -i sine=frequency=440:sample_rate=44100 -t 1 -c:a aac -f adts audio.aac");
    var audioFrames = _AdtsFrames(File.ReadAllBytes(this._Path("audio.aac")));

    var key = RandomNumberGenerator.GetBytes(16);
    var iv = RandomNumberGenerator.GetBytes(16);
    File.WriteAllBytes(this._Path("sample.key"), key);

    var encryptedVideo = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = new(0xDB), Handler = new(0xDB), TimeBase = new(1, 90_000) };
    var encryptedAudio = new MediaStreamInfo { Index = 1, Kind = MediaStreamKind.Audio, Codec = new(0xCF), Handler = new(0xCF), TimeBase = new(1, 90_000) };
    var ts = TransportStreamWriter.Create([encryptedVideo, encryptedAudio], VideoMetadata.Empty);
    var clear = new List<(int Stream, byte[] Data)>();
    var audioAt = 0;
    for (var i = 0; i < videoPackets.Count; ++i) {
      var picture = videoPackets[i];
      ts.WritePacket(picture with { Data = HlsSampleAes.EncryptVideo(picture.Data.Span, key, iv), PresentationTimestamp = 90_000 + picture.PresentationTimestamp * 9000, DecodeTimestamp = 90_000 + picture.DecodeTimestamp * 9000 });
      while (audioAt < audioFrames.Count && audioAt * 1024L * 90_000 / 44_100 <= i * 9000L) {
        var frame = audioFrames[audioAt];
        var pts = 90_000 + audioAt * 1024L * 90_000 / 44_100;
        ts.WritePacket(new(1, _EncryptAdts(frame, key, iv), pts, pts, IsKeyFrame: true));
        ++audioAt;
      }
    }

    File.WriteAllBytes(this._Path("s0.ts"), ts.Finish());
    File.WriteAllText(this._Path("sample.m3u8"),
      $"#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:2\n#EXT-X-KEY:METHOD=SAMPLE-AES,URI=\"sample.key\",IV=0x{Convert.ToHexString(iv)}\n#EXTINF:1.0,\ns0.ts\n#EXT-X-ENDLIST\n");

    var container = HlsContainer.FromFile(new(this._Path("sample.m3u8")));
    var streams = HlsContainer.Streams(container);
    Assert.Multiple(() => {
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("H264")), "the clear codec once decrypted");
      Assert.That(streams[1].Codec, Is.EqualTo(CodecTag.FromCharacters("mp4a")));
    });

    // FFmpeg's decryption, written out byte for byte, against ours.
    StreamingOracle.FFmpeg(this._directory.FullName, "-allowed_extensions ALL -i sample.m3u8 -map 0:v -c copy -f data theirs.h264");
    StreamingOracle.FFmpeg(this._directory.FullName, "-allowed_extensions ALL -i sample.m3u8 -map 0:a -c copy -f adts theirs.aac");
    var ours = HlsContainer.ReadPackets(container).ToList();
    var ourVideo = ours.Where(static p => p.StreamIndex == 0).SelectMany(static p => p.Data.ToArray()).ToArray();
    var ourAudio = ours.Where(static p => p.StreamIndex == 1).SelectMany(static p => p.Data.ToArray()).ToArray();
    Assert.Multiple(() => {
      // FFmpeg hands the segment's last video packet on still encrypted — it is flushed at the end of
      // the segment past the decryption — so that one packet is held to the clear source alone.
      var theirs = File.ReadAllBytes(this._Path("theirs.h264"));
      var last = ours.Last(static p => p.StreamIndex == 0).Data.Length;
      Assert.That(ourVideo[..^last], Is.EqualTo(theirs[..^last]), "video, as FFmpeg decrypts it");
      Assert.That(ourAudio, Is.EqualTo(File.ReadAllBytes(this._Path("theirs.aac"))), "audio, as FFmpeg decrypts it");
      Assert.That(ourVideo, Is.EqualTo(videoPackets.SelectMany(static p => p.Data.ToArray()).ToArray()), "and that is the clear video");
      Assert.That(ourAudio, Is.EqualTo(audioFrames.Take(audioAt).SelectMany(static f => f).ToArray()), "and that is the clear audio");
    });
  }

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _AnnexBH264() {
    var encoder = H264VideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("avc1"),
      Width = 64, Height = 48, FrameRate = new Rational(10, 1), TimeBase = new Rational(1, 10),
    });
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 10; ++i)
      if (encoder.TryEncode(StreamingOracle.Pattern(64, 48, i), i, out var packet))
        packets.Add(packet);
    packets.AddRange(encoder.Flush());
    var stream = encoder.DescribeStream();

    // Length-prefixed to Annex B, with the parameter sets of the avcC in front of every key frame.
    var entry = stream.CodecPrivateData.Span;
    var at = entry.IndexOf("avcC"u8) + 4;
    var lengthSize = (entry[at + 4] & 3) + 1;
    var parameterSets = new List<byte>();
    var sps = entry[at + 5] & 0x1F;
    var p = at + 6;
    for (var i = 0; i < sps; ++i) {
      var length = BinaryPrimitives.ReadUInt16BigEndian(entry[p..]);
      parameterSets.AddRange([0, 0, 0, 1, .. entry.Slice(p + 2, length)]);
      p += 2 + length;
    }

    var pps = entry[p++];
    for (var i = 0; i < pps; ++i) {
      var length = BinaryPrimitives.ReadUInt16BigEndian(entry[p..]);
      parameterSets.AddRange([0, 0, 0, 1, .. entry.Slice(p + 2, length)]);
      p += 2 + length;
    }

    var annexB = new List<CodedPacket>();
    foreach (var packet in packets) {
      var output = new List<byte>();
      if (packet.IsKeyFrame)
        output.AddRange(parameterSets);
      var data = packet.Data.Span;
      for (var q = 0; q + lengthSize <= data.Length;) {
        var length = 0;
        for (var b = 0; b < lengthSize; ++b)
          length = length << 8 | data[q + b];
        output.AddRange([0, 0, 0, 1, .. data.Slice(q + lengthSize, length)]);
        q += lengthSize + length;
      }

      annexB.Add(packet with { Data = output.ToArray() });
    }

    return (stream, annexB);
  }

  private static List<byte[]> _AdtsFrames(byte[] data) {
    var frames = new List<byte[]>();
    for (var at = 0; at + 7 <= data.Length;) {
      var length = (data[at + 3] & 3) << 11 | data[at + 4] << 3 | data[at + 5] >> 5;
      frames.Add(data.AsSpan(at, length).ToArray());
      at += length;
    }

    return frames;
  }

  /// <summary>SAMPLE-AES for one ADTS frame: header and 16 more bytes clear, whole blocks after that encrypted, the tail clear.</summary>
  private static byte[] _EncryptAdts(byte[] frame, byte[] key, byte[] iv) {
    var output = (byte[])frame.Clone();
    var header = (frame[1] & 1) != 0 ? 7 : 9;
    if (frame.Length - header <= 31)
      return output;

    var blocks = (frame.Length - header - 16) / 16;
    using var aes = Aes.Create();
    aes.Key = key;
    var span = output.AsSpan(header + 16, blocks * 16);
    aes.EncryptCbc(span, iv, span, PaddingMode.None);
    return output;
  }
}
