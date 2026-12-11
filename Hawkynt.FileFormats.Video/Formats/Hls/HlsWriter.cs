using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using FileFormat.Mp4;
using FileFormat.MpegTs;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Hls;

/// <summary>The container an HLS writer cuts its segments in.</summary>
public enum HlsSegmentFormat {

  /// <summary>MPEG-2 transport stream segments (<c>.ts</c>), the original and still most widely played form.</summary>
  MpegTs,

  /// <summary>Fragmented MP4 segments (<c>.m4s</c>) behind one <c>EXT-X-MAP</c> initialisation section.</summary>
  FragmentedMp4,
}

/// <summary>How an HLS presentation is cut and described.</summary>
public sealed record HlsWriterOptions {

  /// <summary>The defaults: two-second MPEG-TS segments, no encryption, no master playlist — FFmpeg's <c>hls</c> muxer's own defaults.</summary>
  public static readonly HlsWriterOptions Default = new();

  /// <summary>The duration a segment is cut at, at the first key frame on or after it (FFmpeg's <c>hls_time</c>).</summary>
  public double SegmentDuration { get; init; } = 2.0;

  /// <summary>The container of every segment.</summary>
  public HlsSegmentFormat SegmentFormat { get; init; } = HlsSegmentFormat.MpegTs;

  /// <summary>An AES-128 key to encrypt every segment with (RFC 8216 §4.3.2.4), or <c>null</c> for none.</summary>
  public byte[]? EncryptionKey { get; init; }

  /// <summary>The IV to encrypt with; <c>null</c> uses each segment's media sequence number, as RFC 8216 §5.2 defines.</summary>
  public byte[]? InitializationVector { get; init; }

  /// <summary>Whether the first file written is a master playlist naming the media playlist as its one variant.</summary>
  public bool WriteMasterPlaylist { get; init; }
}

/// <summary>
/// Writes an HTTP Live Streaming presentation (RFC 8216): coded packets cut into MPEG-TS or fMP4
/// segments at key frames, a VOD media playlist naming them, optionally AES-128 encryption and a
/// master playlist.
/// </summary>
/// <remarks>
/// Segmentation follows FFmpeg's LGPL-2.1-or-later <c>libavformat/hlsenc.c</c>: a segment is closed
/// at the first video key frame at least <see cref="HlsWriterOptions.SegmentDuration"/> after the
/// segment began (any packet, for a presentation with no video), its <c>EXTINF</c> is the time from
/// its first packet to the next segment's, and <c>EXT-X-TARGETDURATION</c> is the longest of them
/// rounded up. The segments themselves are written by this package's own
/// <see cref="TransportStreamWriter"/> — a fresh one per segment, so each opens on PAT and PMT as
/// RFC 8216 §3.2 requires — or by <see cref="Mp4Writer"/>'s fragment builder.
/// <para/>
/// <see cref="FinishFiles"/> is the presentation as it is stored: the playlist plus segment files
/// named after it. <see cref="Finish"/> has to answer with one array, so it inlines every segment as
/// an RFC 2397 <c>data:</c> URI — a playlist this package's reader opens on its own, but one most
/// players, FFmpeg among them, refuse to follow.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class HlsWriter : IVideoContainerWriter<HlsWriter> {

  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly VideoMetadata _metadata;
  private readonly HlsWriterOptions _options;
  private readonly List<CodedPacket> _packets = [];
  private bool _finished;

  private HlsWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata, HlsWriterOptions options) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    ArgumentNullException.ThrowIfNull(options);
    if (streams.Count == 0)
      throw new ArgumentException("An HLS presentation needs at least one stream.", nameof(streams));
    if (options.SegmentDuration is <= 0 or > 86_400 || !double.IsFinite(options.SegmentDuration))
      throw new ArgumentOutOfRangeException(nameof(options), options.SegmentDuration, "Segment duration must be a positive number of seconds.");
    if (options.EncryptionKey is { Length: not 16 })
      throw new ArgumentException("An HLS AES-128 key is 16 bytes.", nameof(options));
    if (options.InitializationVector is { Length: not 16 })
      throw new ArgumentException("An HLS AES-128 IV is 16 bytes.", nameof(options));

    // Refuse up front what the segment container will refuse, rather than after every packet has
    // been buffered.
    if (options.SegmentFormat == HlsSegmentFormat.MpegTs)
      _ = TransportStreamWriter.Create(streams, metadata);
    else
      _ = new Mp4Writer.FragmentBuilder(streams, metadata, []);

    this._streams = streams;
    this._metadata = metadata;
    this._options = options;
  }

  public static string PrimaryExtension => ".m3u8";
  public static string[] FileExtensions => [".m3u8", ".m3u"];

  public static HlsWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata, HlsWriterOptions.Default);

  /// <summary>Begins a presentation cut and described as <paramref name="options"/> asks.</summary>
  public static HlsWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata, HlsWriterOptions options) => new(streams, metadata, options);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("HLS writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Count)
      throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex, "Packet names no declared stream.");

    this._packets.Add(packet);
  }

  /// <summary>The presentation as one self-contained media playlist, every segment inlined as a <c>data:</c> URI.</summary>
  public byte[] Finish() {
    var (segments, init, durations) = this._Cut();
    var key = this._options.EncryptionKey;
    var mediaType = this._options.SegmentFormat == HlsSegmentFormat.MpegTs ? "video/mp2t" : "video/iso.segment";

    var playlist = this._MediaPlaylist(
      durations,
      i => ManifestResources.DataUri(mediaType, segments[i]),
      init == null ? null : ManifestResources.DataUri("video/mp4", init),
      key == null ? null : ManifestResources.DataUri("application/octet-stream", key));
    return Encoding.UTF8.GetBytes(playlist);
  }

  /// <summary>The presentation as it is stored: the playlist named <paramref name="fileName"/> and its segment files beside it.</summary>
  public IReadOnlyList<ContainerFile> FinishFiles(string fileName) {
    ArgumentException.ThrowIfNullOrEmpty(fileName);
    var (segments, init, durations) = this._Cut();
    var stem = Path.GetFileNameWithoutExtension(fileName);
    var extension = this._options.SegmentFormat == HlsSegmentFormat.MpegTs ? ".ts" : ".m4s";

    var files = new List<ContainerFile>();
    var mediaName = this._options.WriteMasterPlaylist ? stem + "_media.m3u8" : fileName;
    var initName = init == null ? null : stem + "_init.mp4";
    var keyName = this._options.EncryptionKey == null ? null : stem + ".key";

    var media = Encoding.UTF8.GetBytes(this._MediaPlaylist(durations, i => stem + i.ToString(CultureInfo.InvariantCulture) + extension, initName, keyName));
    if (this._options.WriteMasterPlaylist) {
      files.Add(new(fileName, Encoding.UTF8.GetBytes(this._MasterPlaylist(mediaName, segments, durations))));
      files.Add(new(mediaName, media));
    } else
      files.Add(new(fileName, media));

    if (initName != null)
      files.Add(new(initName, init!));
    if (keyName != null)
      files.Add(new(keyName, this._options.EncryptionKey!));
    for (var i = 0; i < segments.Count; ++i)
      files.Add(new(stem + i.ToString(CultureInfo.InvariantCulture) + extension, segments[i]));

    return files;
  }

  // ------------------------------------------------------------------------------------------

  /// <summary>Cuts the buffered packets into segments and writes each, encrypted if asked.</summary>
  private (List<byte[]> Segments, byte[]? Init, List<double> Durations) _Cut() {
    if (this._finished)
      throw new InvalidOperationException("HLS writer has already been finished.");
    if (this._packets.Count == 0)
      throw new InvalidDataException("An HLS presentation needs at least one packet.");
    this._finished = true;

    var times = this._packets.Select(p => StreamingMedia._Seconds(p, this._streams)).ToArray();
    var origin = times.Where(double.IsFinite).DefaultIfEmpty(0).Min();
    for (var i = 0; i < times.Length; ++i)
      if (!double.IsFinite(times[i]))
        times[i] = i == 0 ? origin : times[i - 1];

    var hasVideo = this._streams.Any(static s => s.Kind == MediaStreamKind.Video);
    var starts = new List<int> { 0 };
    var segmentStart = times[0];
    for (var i = 1; i < this._packets.Count; ++i) {
      var packet = this._packets[i];
      var cuttable = hasVideo ? this._streams[packet.StreamIndex].Kind == MediaStreamKind.Video && packet.IsKeyFrame : true;
      if (cuttable && times[i] - segmentStart >= this._options.SegmentDuration - 1e-9) {
        starts.Add(i);
        segmentStart = times[i];
      }
    }

    var end = this._EndTime(times);
    var durations = new List<double>(starts.Count);
    for (var s = 0; s < starts.Count; ++s) {
      var from = times[starts[s]];
      var to = s + 1 < starts.Count ? times[starts[s + 1]] : end;
      durations.Add(Math.Max(0, to - from));
    }

    var segments = new List<byte[]>(starts.Count);
    byte[]? init = null;
    if (this._options.SegmentFormat == HlsSegmentFormat.MpegTs)
      for (var s = 0; s < starts.Count; ++s) {
        var writer = TransportStreamWriter.Create(this._streams, this._metadata);
        var stop = s + 1 < starts.Count ? starts[s + 1] : this._packets.Count;
        for (var i = starts[s]; i < stop; ++i)
          writer.WritePacket(this._packets[i]);
        segments.Add(writer.Finish());
      }
    else {
      var builder = new Mp4Writer.FragmentBuilder(this._streams, this._metadata, this._packets);
      init = builder.InitSegment();
      for (var s = 0; s < starts.Count; ++s) {
        var stop = s + 1 < starts.Count ? starts[s + 1] : this._packets.Count;
        segments.Add(builder.MediaSegment(checked((uint)s + 1), Enumerable.Range(starts[s], stop - starts[s]).ToList()));
      }
    }

    if (this._options.EncryptionKey is { } key) {
      using var aes = Aes.Create();
      aes.Key = key;
      for (var s = 0; s < segments.Count; ++s)
        segments[s] = aes.EncryptCbc(segments[s], this._IvFor(s), PaddingMode.PKCS7);
      // The initialisation section stays clear: the map is written before the key, so no key is in
      // force for it (RFC 8216 §4.3.2.5), which spares a reader the question of which IV it takes.
    }

    return (segments, init, durations);
  }

  /// <summary>When the last packet stops: its own duration if stated, else one frame or a packet's spacing on.</summary>
  private double _EndTime(double[] times) {
    var end = times.Max();
    for (var i = 0; i < this._packets.Count; ++i) {
      var packet = this._packets[i];
      var stream = this._streams[packet.StreamIndex];
      double length = 0;
      if (packet.Duration is > 0 && stream.TimeBase.IsKnown)
        length = (double)packet.Duration.Value * stream.TimeBase.Numerator / stream.TimeBase.Denominator;
      else if (stream.FrameRate.IsKnown && stream.FrameRate.Numerator > 0)
        length = (double)stream.FrameRate.Denominator / stream.FrameRate.Numerator;
      end = Math.Max(end, times[i] + length);
    }

    return end;
  }

  private byte[] _IvFor(int segment) {
    if (this._options.InitializationVector is { } iv)
      return iv;

    return HlsContainer._InitializationVector(new("AES-128", null, null, "identity", null), segment);
  }

  private string _MediaPlaylist(List<double> durations, Func<int, string> segmentUri, string? initUri, string? keyUri) {
    var text = new StringBuilder();
    var fmp4 = this._options.SegmentFormat == HlsSegmentFormat.FragmentedMp4;
    var target = (long)Math.Ceiling(durations.DefaultIfEmpty(0).Max() - 1e-6);

    text.Append("#EXTM3U\n");
    text.Append("#EXT-X-VERSION:").Append(fmp4 ? 7 : 3).Append('\n');
    text.Append("#EXT-X-TARGETDURATION:").Append(Math.Max(1, target).ToString(CultureInfo.InvariantCulture)).Append('\n');
    text.Append("#EXT-X-MEDIA-SEQUENCE:0\n");
    text.Append("#EXT-X-PLAYLIST-TYPE:VOD\n");
    text.Append("#EXT-X-INDEPENDENT-SEGMENTS\n");
    if (this._metadata.CreationTime is { } created)
      text.Append("#EXT-X-PROGRAM-DATE-TIME:").Append(created.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)).Append('\n');
    if (initUri != null)
      text.Append("#EXT-X-MAP:URI=\"").Append(initUri).Append("\"\n");

    if (keyUri != null) {
      text.Append("#EXT-X-KEY:METHOD=AES-128,URI=\"").Append(keyUri).Append('"');
      if (this._options.InitializationVector is { } iv)
        text.Append(",IV=0x").Append(Convert.ToHexString(iv));
      text.Append('\n');
    }

    for (var i = 0; i < durations.Count; ++i) {
      text.Append("#EXTINF:").Append(durations[i].ToString("0.000000", CultureInfo.InvariantCulture)).Append(",\n");
      text.Append(segmentUri(i)).Append('\n');
    }

    text.Append("#EXT-X-ENDLIST\n");
    return text.ToString();
  }

  private string _MasterPlaylist(string mediaName, List<byte[]> segments, List<double> durations) {
    var total = durations.Sum();
    var bytes = segments.Sum(static s => (long)s.Length);
    var peak = 0.0;
    for (var i = 0; i < segments.Count; ++i)
      if (durations[i] > 0)
        peak = Math.Max(peak, segments[i].Length * 8.0 / durations[i]);
    var average = total > 0 ? bytes * 8.0 / total : 0;

    var text = new StringBuilder();
    text.Append("#EXTM3U\n");
    text.Append("#EXT-X-VERSION:").Append(this._options.SegmentFormat == HlsSegmentFormat.FragmentedMp4 ? 7 : 3).Append('\n');
    text.Append("#EXT-X-INDEPENDENT-SEGMENTS\n");
    text.Append("#EXT-X-STREAM-INF:BANDWIDTH=").Append(((long)Math.Ceiling(Math.Max(peak, average))).ToString(CultureInfo.InvariantCulture));
    text.Append(",AVERAGE-BANDWIDTH=").Append(((long)Math.Ceiling(average)).ToString(CultureInfo.InvariantCulture));
    if (this._streams.FirstOrDefault(static s => s.Kind == MediaStreamKind.Video) is { Width: > 0, Height: > 0 } video) {
      text.Append(",RESOLUTION=").Append(video.Width.ToString(CultureInfo.InvariantCulture)).Append('x').Append(video.Height.ToString(CultureInfo.InvariantCulture));
      if (video.FrameRate is { Numerator: > 0, Denominator: > 0 } rate)
        text.Append(",FRAME-RATE=").Append(((double)rate.Numerator / rate.Denominator).ToString("0.000", CultureInfo.InvariantCulture));
    }

    text.Append('\n').Append(mediaName).Append('\n');
    return text.ToString();
  }
}
