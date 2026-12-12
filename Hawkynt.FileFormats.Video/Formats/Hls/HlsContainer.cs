using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Hls;

/// <summary>One media playlist of an HLS presentation, and where its streams sit among all of them.</summary>
public sealed class HlsMediaPlaylist {

  private readonly Lazy<SegmentMedia> _media;

  internal HlsMediaPlaylist(string? location, HlsPlaylist playlist, HlsRendition? rendition, Func<HlsMediaPlaylist, SegmentMedia> open) {
    this.Location = location;
    this.Playlist = playlist;
    this.Rendition = rendition;
    this._media = new(() => open(this));
  }

  /// <summary>The playlist's absolute URI, or <c>null</c> for a media playlist that was handed over as bytes.</summary>
  public string? Location { get; }

  /// <summary>The parsed playlist.</summary>
  public HlsPlaylist Playlist { get; }

  /// <summary>The <c>EXT-X-MEDIA</c> rendition this playlist was named by, where it was named by one.</summary>
  public HlsRendition? Rendition { get; }

  /// <summary>The index of this playlist's first stream among all streams of the presentation.</summary>
  public int FirstStream { get; internal set; }

  /// <summary>Whether any segment is encrypted, with AES-128 or SAMPLE-AES.</summary>
  public bool IsEncrypted => this.Playlist.Segments.Any(static s => s.Key != null);

  internal SegmentMedia Media => this._media.Value;
}

/// <summary>
/// An HTTP Live Streaming presentation (RFC 8216): a master or media playlist and the MPEG-TS, fMP4
/// or packed audio segments it names, demuxed as one film.
/// </summary>
/// <remarks>
/// Rung 1 of the sourcing ladder: the playlist grammar is RFC 8216's, and the reading of it — which
/// playlists a master playlist opens and in what order, how segments are concatenated and handed to
/// the segment container's own demuxer, how AES-128 and SAMPLE-AES are undone — follows FFmpeg's
/// LGPL-2.1-or-later <c>libavformat/hls.c</c> and <c>hls_sample_encryption.c</c>, converted.
/// <para/>
/// Local only. Segments, initialisation sections and keys are read from files beside the playlist,
/// from absolute <c>file:</c> URIs, or from RFC 2397 <c>data:</c> URIs; an <c>http(s):</c> reference
/// is refused by name and never fetched. A playlist opened from bytes rather than a file can resolve
/// only absolute references — <see cref="ReadSelfContained"/> makes a file's relative references
/// absolute for exactly that reason.
/// <para/>
/// A master playlist yields the streams of every variant and rendition it names, in the order it
/// names them, each media playlist opened once however many variants share it — the streams FFmpeg's
/// demuxer lists for the same file. A media playlist's segments are put end to end and read by the
/// container they are in: MPEG-TS, fMP4 behind its <c>EXT-X-MAP</c>, or packed audio. A live
/// playlist without <c>EXT-X-ENDLIST</c> is read as far as it goes.
/// </remarks>
[FormatDetectionPriority(60)]
[FormatMimeType("application/vnd.apple.mpegurl", "application/x-mpegURL", "audio/mpegurl")]
public sealed class HlsContainer : IVideoContainerReader<HlsContainer> {

  private readonly Lazy<MediaStreamInfo[]> _streams;
  private readonly Dictionary<string, byte[]> _keys = new(StringComparer.Ordinal);

  private HlsContainer(string text, string? location) {
    this.Playlist = HlsPlaylist.Parse(text);
    this.Location = location;

    var playlists = new List<HlsMediaPlaylist>();
    if (!this.Playlist.IsMaster)
      playlists.Add(new(location, this.Playlist, null, this._Open));
    else
      foreach (var uri in this.Playlist.PlaylistUris) {
        var absolute = ManifestResources.Resolve(uri, location);
        var media = HlsPlaylist.Parse(Encoding.UTF8.GetString(ManifestResources.Fetch(absolute)));
        if (media.IsMaster)
          throw new InvalidDataException($"The master playlist names '{uri}', which is a master playlist too.");

        var rendition = this.Playlist.Renditions.FirstOrDefault(r => r.Uri == uri);
        playlists.Add(new(absolute, media, rendition, this._Open));
      }

    this.MediaPlaylists = playlists;
    this._streams = new(this._DescribeStreams);
  }

  /// <summary>The playlist the presentation was opened from — master or media.</summary>
  public HlsPlaylist Playlist { get; }

  /// <summary>Its absolute URI, or <c>null</c> when it was handed over as bytes.</summary>
  public string? Location { get; }

  /// <summary>The media playlists whose streams make up the presentation, in stream order.</summary>
  public IReadOnlyList<HlsMediaPlaylist> MediaPlaylists { get; }

  /// <summary>Whether any segment of any media playlist is encrypted.</summary>
  public bool IsEncrypted => this.MediaPlaylists.Any(static p => p.IsEncrypted);

  public static string PrimaryExtension => ".m3u8";
  public static string[] FileExtensions => [".m3u8", ".m3u"];

  /// <summary>
  /// <c>#EXTM3U</c> on the first line and an HLS tag soon after it. <c>#EXTM3U</c> alone also opens
  /// a plain M3U playlist of songs, which is no presentation, so it is left undecided.
  /// </summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (!HlsPlaylist.StartsLikePlaylist(header))
      return false;

    return header.IndexOf("#EXT-X-"u8) >= 0 || header.IndexOf("#EXTINF"u8) >= 0 ? true : null;
  }

  public static HlsContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  /// <summary>Opens a playlist from its bytes; only absolute segment references can be followed.</summary>
  public static HlsContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (!HlsPlaylist.StartsLikePlaylist(data))
      throw new InvalidDataException("An HLS playlist starts with '#EXTM3U'.");

    return new(Encoding.UTF8.GetString(data), null);
  }

  /// <summary>Opens a playlist file, resolving its references against the folder it is in.</summary>
  public static HlsContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("HLS playlist not found.", file.FullName);

    return new(File.ReadAllText(file.FullName, Encoding.UTF8), ManifestResources.BaseOf(file));
  }

  /// <summary>The playlist with every relative URI made absolute against the file's folder.</summary>
  public static byte[] ReadSelfContained(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    var location = ManifestResources.BaseOf(file);
    var text = File.ReadAllText(file.FullName, Encoding.UTF8);
    return Encoding.UTF8.GetBytes(HlsPlaylist.RewriteUris(text,
      uri => ManifestResources.IsRelative(uri) ? ManifestResources.Resolve(uri, location) : uri));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(HlsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams.Value;
  }

  /// <summary>Every packet of every media playlist, interleaved by decode time.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(HlsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    _ = container._streams.Value;

    return StreamingMedia.Interleave(container.MediaPlaylists
      .Select(p => (p.FirstStream, p.Media.Streams, p.Media.Packets))
      .ToList());
  }

  /// <summary>
  /// The packets from the segment holding <paramref name="seconds"/> on, using the playlist's own
  /// segment durations as the index, starting at a key frame.
  /// </summary>
  /// <remarks>
  /// A playlist is HLS's index: each segment states its duration, and RFC 8216 §6.3.3 has a client
  /// seek by summing them. Only the segments from the one holding the time onwards are read, and
  /// video packets before the first key frame of that segment are skipped, as a player starting
  /// there must.
  /// </remarks>
  public static IEnumerable<CodedPacket> ReadPacketsFrom(HlsContainer container, double seconds) {
    ArgumentNullException.ThrowIfNull(container);
    var streams = container._streams.Value;

    var parts = new List<(int, IReadOnlyList<MediaStreamInfo>, Func<IEnumerable<CodedPacket>>)>();
    foreach (var playlist in container.MediaPlaylists) {
      var first = SegmentAt(playlist.Playlist, seconds);
      var media = container._OpenFrom(playlist, first);
      parts.Add((playlist.FirstStream, media.Streams, media.Packets));
    }

    var started = new bool[streams.Length];
    foreach (var packet in StreamingMedia.Interleave(parts)) {
      var kind = streams[packet.StreamIndex].Kind;
      if (kind == MediaStreamKind.Video && !started[packet.StreamIndex]) {
        if (!packet.IsKeyFrame)
          continue;
        started[packet.StreamIndex] = true;
      }

      yield return packet;
    }
  }

  /// <summary>The index of the segment a time falls in, by summing the stated durations.</summary>
  public static int SegmentAt(HlsPlaylist playlist, double seconds) {
    ArgumentNullException.ThrowIfNull(playlist);
    var start = 0.0;
    for (var i = 0; i < playlist.Segments.Count; ++i) {
      start += playlist.Segments[i].Duration;
      if (seconds < start)
        return i;
    }

    return Math.Max(0, playlist.Segments.Count - 1);
  }

  public static VideoMetadata Metadata(HlsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var streams = container._streams.Value;
    var duration = container.MediaPlaylists.Count == 0 ? 0 : container.MediaPlaylists.Max(static p => p.Playlist.TotalDuration);
    var created = container.MediaPlaylists.SelectMany(static p => p.Playlist.Segments).Select(static s => s.ProgramDateTime).FirstOrDefault(static d => d != null);

    return new() {
      Duration = duration > 0 ? TimeSpan.FromSeconds(duration) : null,
      CreationTime = created,
      Streams = streams.Select(static s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec, s.Language, s.Name)).ToArray(),
    };
  }

  // ------------------------------------------------------------------------------------------
  // Opening a media playlist
  // ------------------------------------------------------------------------------------------

  private MediaStreamInfo[] _DescribeStreams() {
    var result = new List<MediaStreamInfo>();
    foreach (var playlist in this.MediaPlaylists) {
      playlist.FirstStream = result.Count;
      foreach (var stream in playlist.Media.Streams)
        result.Add(StreamingMedia.Reindex(stream, result.Count, playlist.Rendition?.Language, playlist.Rendition?.Name));
    }

    return [.. result];
  }

  private SegmentMedia _Open(HlsMediaPlaylist playlist) => this._OpenFrom(playlist, 0);

  /// <summary>
  /// Puts a media playlist's segments end to end from <paramref name="firstSegment"/> on and opens
  /// them with the container they are in.
  /// </summary>
  /// <remarks>
  /// AES-128 is undone segment by segment before concatenation, as it covers whole segments
  /// (RFC 8216 §4.3.2.4). SAMPLE-AES encrypts inside the elementary streams, so it is undone packet by
  /// packet after demuxing, with the key and IV of the segment each packet came from — which is why a
  /// SAMPLE-AES playlist is demuxed one segment at a time. A segment marked <c>EXT-X-GAP</c> is
  /// skipped, and a change of <c>EXT-X-MAP</c> starts a new run behind the new initialisation section.
  /// </remarks>
  private SegmentMedia _OpenFrom(HlsMediaPlaylist playlist, int firstSegment) {
    var segments = playlist.Playlist.Segments.Skip(firstSegment).Where(static s => !s.Gap).ToList();
    if (segments.Count == 0)
      throw new InvalidDataException($"The media playlist {playlist.Location ?? "handed over"} names no segment.");

    var sampleAes = segments.Any(static s => s.Key?.Method.Equals("SAMPLE-AES", StringComparison.OrdinalIgnoreCase) == true);
    foreach (var segment in segments)
      if (segment.Key is { } key && !key.Method.Equals("AES-128", StringComparison.OrdinalIgnoreCase) && !key.Method.Equals("SAMPLE-AES", StringComparison.OrdinalIgnoreCase))
        throw new NotSupportedException($"Segment '{segment.Uri}' is encrypted with METHOD={key.Method}, which HLS does not define; only AES-128 and SAMPLE-AES are.");
      else if (segment.Key is { KeyFormat: var format } && !format.Equals("identity", StringComparison.OrdinalIgnoreCase))
        throw new NotSupportedException($"Segment '{segment.Uri}' is encrypted under KEYFORMAT=\"{format}\", a DRM system's key delivery; only the 'identity' key format names a key that can be read.");

    if (sampleAes)
      return this._OpenSampleAes(playlist, segments);

    // Runs of segments behind the same initialisation section; a TS or packed audio playlist is one run.
    var runs = new List<(HlsMap? Map, List<HlsSegment> Segments)>();
    foreach (var segment in segments)
      if (runs.Count == 0 || !Equals(runs[^1].Map, segment.Map))
        runs.Add((segment.Map, [segment]));
      else
        runs[^1].Segments.Add(segment);

    var opened = new List<SegmentMedia>(runs.Count);
    foreach (var (map, run) in runs) {
      using var buffer = new MemoryStream();
      if (map != null)
        buffer.Write(this._MapBytes(playlist, map));
      foreach (var segment in run)
        buffer.Write(this._SegmentBytes(playlist, segment));
      opened.Add(StreamingMedia.Open(buffer.ToArray(), $"playlist {playlist.Location ?? "handed over"}"));
    }

    if (opened.Count == 1)
      return opened[0];

    return new(opened[0].Streams, () => opened.SelectMany(static o => o.Packets()));
  }

  private SegmentMedia _OpenSampleAes(HlsMediaPlaylist playlist, List<HlsSegment> segments) {
    if (segments.Any(static s => s.Map != null))
      throw new NotSupportedException(
        $"Playlist {playlist.Location ?? "handed over"} applies SAMPLE-AES to fMP4 segments, which is ISO/IEC 23001-7 'cbcs' common encryption inside the MP4 boxes; only SAMPLE-AES in MPEG-TS and packed audio segments is decrypted here.");

    var opened = new List<(SegmentMedia Media, HlsSegment Segment)>();
    foreach (var segment in segments)
      opened.Add((StreamingMedia.Open(this._SegmentBytes(playlist, segment), $"segment '{segment.Uri}'"), segment));

    var streams = opened[0].Media.Streams.Select(HlsSampleAes.ClearStream).ToArray();
    return new(streams, () => opened.SelectMany(o => this._DecryptPackets(playlist, o.Media, o.Segment)));
  }

  private IEnumerable<CodedPacket> _DecryptPackets(HlsMediaPlaylist playlist, SegmentMedia media, HlsSegment segment) {
    if (segment.Key is not { } key || !key.Method.Equals("SAMPLE-AES", StringComparison.OrdinalIgnoreCase)) {
      foreach (var packet in media.Packets())
        yield return packet;
      yield break;
    }

    var keyBytes = this._Key(playlist, key);
    var iv = _InitializationVector(key, segment.SequenceNumber);
    foreach (var packet in media.Packets()) {
      var stream = media.Streams[packet.StreamIndex];
      yield return packet with { Data = HlsSampleAes.Decrypt(stream, packet.Data.Span, keyBytes, iv) };
    }
  }

  private byte[] _MapBytes(HlsMediaPlaylist playlist, HlsMap map) {
    var data = ManifestResources.Fetch(ManifestResources.Resolve(map.Uri, playlist.Location), map.Offset ?? 0, map.Length);
    if (map.Key is { } key && key.Method.Equals("AES-128", StringComparison.OrdinalIgnoreCase))
      data = _DecryptWhole(data, this._Key(playlist, key), _InitializationVector(key, playlist.Playlist.MediaSequence), map.Uri);
    return data;
  }

  private byte[] _SegmentBytes(HlsMediaPlaylist playlist, HlsSegment segment) {
    var data = ManifestResources.Fetch(ManifestResources.Resolve(segment.Uri, playlist.Location), segment.Offset ?? 0, segment.Length);
    if (segment.Key is { } key && key.Method.Equals("AES-128", StringComparison.OrdinalIgnoreCase))
      data = _DecryptWhole(data, this._Key(playlist, key), _InitializationVector(key, segment.SequenceNumber), segment.Uri);
    return data;
  }

  private byte[] _Key(HlsMediaPlaylist playlist, HlsKey key) {
    if (key.Uri == null)
      throw new InvalidDataException($"EXT-X-KEY METHOD={key.Method} names no key URI.");

    var absolute = ManifestResources.Resolve(key.Uri, playlist.Location);
    lock (this._keys) {
      if (!this._keys.TryGetValue(absolute, out var bytes)) {
        bytes = ManifestResources.Fetch(absolute);
        if (bytes.Length != 16)
          throw new InvalidDataException($"The key '{key.Uri}' is {bytes.Length} bytes; an AES-128 key is 16.");
        this._keys[absolute] = bytes;
      }

      return bytes;
    }
  }

  /// <summary>The IV a key states, or the media sequence number as a 128-bit big-endian integer (RFC 8216 §5.2).</summary>
  internal static byte[] _InitializationVector(HlsKey key, long sequenceNumber) {
    if (key.InitializationVector is { } stated)
      return stated;

    var iv = new byte[16];
    BinaryPrimitives.WriteInt64BigEndian(iv.AsSpan(8), sequenceNumber);
    return iv;
  }

  /// <summary>AES-128-CBC with PKCS#7 padding over a whole segment (RFC 8216 §4.3.2.4).</summary>
  private static byte[] _DecryptWhole(byte[] data, byte[] key, byte[] iv, string uri) {
    if (data.Length == 0 || data.Length % 16 != 0)
      throw new InvalidDataException($"AES-128 segment '{uri}' is {data.Length} bytes, not a whole number of 16-byte blocks.");

    using var aes = Aes.Create();
    aes.Key = key;
    try {
      return aes.DecryptCbc(data, iv, PaddingMode.PKCS7);
    } catch (CryptographicException e) {
      throw new InvalidDataException($"AES-128 segment '{uri}' does not decrypt with its key: the padding is wrong.", e);
    }
  }
}
