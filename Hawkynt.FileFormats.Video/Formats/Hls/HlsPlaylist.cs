using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Hls;

/// <summary>An <c>EXT-X-KEY</c>: how the segments after it are encrypted (RFC 8216 §4.3.2.4).</summary>
/// <param name="Method"><c>NONE</c>, <c>AES-128</c> or <c>SAMPLE-AES</c>.</param>
/// <param name="Uri">Where the key is, as written.</param>
/// <param name="InitializationVector">The 16-byte IV, or <c>null</c> when the media sequence number stands in for it.</param>
/// <param name="KeyFormat">The key format, <c>identity</c> when absent.</param>
/// <param name="KeyFormatVersions">The key format versions, as written.</param>
public sealed record HlsKey(string Method, string? Uri, byte[]? InitializationVector, string KeyFormat, string? KeyFormatVersions) {

  /// <summary>Whether the segments under this key are encrypted at all.</summary>
  public bool IsEncrypted => !this.Method.Equals("NONE", StringComparison.OrdinalIgnoreCase);
}

/// <summary>An <c>EXT-X-MAP</c>: the initialisation section the segments after it need (RFC 8216 §4.3.2.5).</summary>
/// <param name="Uri">Where it is, as written.</param>
/// <param name="Offset">Where its byte range starts, when it has one.</param>
/// <param name="Length">How long its byte range is, when it has one.</param>
/// <param name="Key">The key in force where the map appeared; an initialisation section is encrypted with it.</param>
public sealed record HlsMap(string Uri, long? Offset, long? Length, HlsKey? Key);

/// <summary>One media segment of a media playlist (RFC 8216 §3, §4.3.2).</summary>
/// <param name="Uri">Where it is, as written.</param>
/// <param name="Duration">Its <c>EXTINF</c> duration in seconds.</param>
/// <param name="Title">The <c>EXTINF</c> title, where one is given.</param>
/// <param name="SequenceNumber">Its media sequence number.</param>
/// <param name="Offset">Where its <c>EXT-X-BYTERANGE</c> starts in the resource, with the implicit offset resolved.</param>
/// <param name="Length">How long its byte range is, or <c>null</c> for the whole resource.</param>
/// <param name="Discontinuity">Whether an <c>EXT-X-DISCONTINUITY</c> precedes it.</param>
/// <param name="DiscontinuitySequence">The discontinuity sequence number it belongs to.</param>
/// <param name="ProgramDateTime">Its <c>EXT-X-PROGRAM-DATE-TIME</c>, stated or carried on from an earlier segment.</param>
/// <param name="Key">The key in force for it, or <c>null</c> for none.</param>
/// <param name="Map">The initialisation section in force for it, or <c>null</c> for none.</param>
/// <param name="Gap">Whether <c>EXT-X-GAP</c> marks it as missing.</param>
public sealed record HlsSegment(
  string Uri,
  double Duration,
  string? Title,
  long SequenceNumber,
  long? Offset,
  long? Length,
  bool Discontinuity,
  long DiscontinuitySequence,
  DateTimeOffset? ProgramDateTime,
  HlsKey? Key,
  HlsMap? Map,
  bool Gap);

/// <summary>An <c>EXT-X-STREAM-INF</c> variant of a master playlist (RFC 8216 §4.3.4.2).</summary>
public sealed record HlsVariant(
  string Uri,
  long Bandwidth,
  long? AverageBandwidth,
  string? Codecs,
  int Width,
  int Height,
  double? FrameRate,
  string? Audio,
  string? Video,
  string? Subtitles,
  string? ClosedCaptions);

/// <summary>An <c>EXT-X-MEDIA</c> rendition of a master playlist (RFC 8216 §4.3.4.1).</summary>
public sealed record HlsRendition(
  string Type,
  string GroupId,
  string Name,
  string? Language,
  string? Uri,
  bool IsDefault,
  bool AutoSelect,
  bool Forced,
  string? Channels);

/// <summary>
/// An HLS playlist (RFC 8216): a master playlist naming variant streams and renditions, or a media
/// playlist naming segments.
/// </summary>
/// <remarks>
/// Parsing follows RFC 8216 §4 and the lenient habits of FFmpeg's LGPL-2.1-or-later
/// <c>libavformat/hls.c</c>, which is what a playlist in the wild is written to satisfy: lines are
/// trimmed, blank lines and unknown tags are ignored, a URI line is anything not starting with
/// <c>#</c>, attribute lists accept quoted strings, hexadecimal and decimal values, and a key or map
/// stays in force until replaced. An <c>EXT-X-BYTERANGE</c> without an offset starts where the
/// previous sub-range of the same resource ended, as §4.3.2.2 requires.
/// </remarks>
public sealed class HlsPlaylist {

  /// <summary>Whether this is a master playlist (it names variants and renditions rather than segments).</summary>
  public bool IsMaster { get; private init; }

  /// <summary><c>EXT-X-VERSION</c>, or 1 when absent.</summary>
  public int Version { get; private init; } = 1;

  /// <summary><c>EXT-X-TARGETDURATION</c> in seconds.</summary>
  public double TargetDuration { get; private init; }

  /// <summary><c>EXT-X-MEDIA-SEQUENCE</c>: the sequence number of the first segment.</summary>
  public long MediaSequence { get; private init; }

  /// <summary><c>EXT-X-DISCONTINUITY-SEQUENCE</c>.</summary>
  public long DiscontinuitySequence { get; private init; }

  /// <summary><c>EXT-X-PLAYLIST-TYPE</c> (<c>VOD</c>, <c>EVENT</c>), or <c>null</c>.</summary>
  public string? PlaylistType { get; private init; }

  /// <summary>Whether <c>EXT-X-ENDLIST</c> closes the playlist; a live playlist without it is read as far as it goes.</summary>
  public bool EndList { get; private init; }

  /// <summary>Whether <c>EXT-X-INDEPENDENT-SEGMENTS</c> is stated.</summary>
  public bool IndependentSegments { get; private init; }

  /// <summary>Whether <c>EXT-X-I-FRAMES-ONLY</c> is stated.</summary>
  public bool IFramesOnly { get; private init; }

  /// <summary>The segments of a media playlist, in order.</summary>
  public IReadOnlyList<HlsSegment> Segments { get; private init; } = [];

  /// <summary>The variant streams of a master playlist, in order.</summary>
  public IReadOnlyList<HlsVariant> Variants { get; private init; } = [];

  /// <summary>The renditions of a master playlist, in order.</summary>
  public IReadOnlyList<HlsRendition> Renditions { get; private init; } = [];

  /// <summary>
  /// Every URI the master playlist names, variants and renditions, in the order they appear —
  /// which is the order FFmpeg opens them in and so the order their streams are numbered in.
  /// </summary>
  public IReadOnlyList<string> PlaylistUris { get; private init; } = [];

  /// <summary>The sum of every segment's duration.</summary>
  public double TotalDuration {
    get {
      var total = 0.0;
      foreach (var segment in this.Segments)
        total += segment.Duration;
      return total;
    }
  }

  /// <summary>Whether the bytes start like an HLS playlist: <c>#EXTM3U</c>, after an optional UTF-8 byte-order mark.</summary>
  public static bool StartsLikePlaylist(ReadOnlySpan<byte> data) {
    if (data.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
      data = data[3..];

    return data.StartsWith("#EXTM3U"u8);
  }

  /// <summary>Parses a playlist.</summary>
  /// <exception cref="InvalidDataException">The text does not start with <c>#EXTM3U</c>.</exception>
  public static HlsPlaylist Parse(string text) {
    ArgumentNullException.ThrowIfNull(text);
    if (text.Length > 0 && text[0] == '﻿')
      text = text[1..];

    var lines = text.Split('\n');
    if (lines.Length == 0 || !lines[0].TrimEnd('\r').Trim().StartsWith("#EXTM3U", StringComparison.Ordinal))
      throw new InvalidDataException("An HLS playlist starts with '#EXTM3U' on its first line.");

    var version = 1;
    var targetDuration = 0.0;
    long mediaSequence = 0, discontinuitySequence = 0;
    string? playlistType = null;
    bool endList = false, independent = false, iFramesOnly = false, isMaster = false;

    var segments = new List<HlsSegment>();
    var variants = new List<HlsVariant>();
    var renditions = new List<HlsRendition>();
    var playlistUris = new List<string>();

    // State carried from tag to URI line.
    double? pendingDuration = null;
    string? pendingTitle = null;
    long? pendingLength = null, pendingOffset = null;
    var pendingDiscontinuity = false;
    var pendingGap = false;
    DateTimeOffset? pendingDate = null;
    Dictionary<string, string>? pendingVariant = null;
    HlsKey? key = null;
    HlsMap? map = null;
    var nextOffsetByUri = new Dictionary<string, long>(StringComparer.Ordinal);
    var mediaSequenceSeen = false;
    var discontinuitiesSoFar = 0L;

    for (var n = 1; n < lines.Length; ++n) {
      var line = lines[n].Trim();
      if (line.Length == 0)
        continue;

      if (line[0] != '#') {
        if (pendingVariant != null) {
          variants.Add(_Variant(line, pendingVariant));
          _AddUnique(playlistUris, line);
          pendingVariant = null;
          continue;
        }

        if (pendingDuration == null && segments.Count == 0 && !isMaster && version == 1 && line.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)) {
          // A bare URI to another playlist with no EXTINF: a master playlist in all but the tags.
          isMaster = true;
          variants.Add(new(line, 0, null, null, 0, 0, null, null, null, null, null));
          _AddUnique(playlistUris, line);
          continue;
        }

        long? offset = null;
        if (pendingLength is { } length) {
          offset = pendingOffset ?? nextOffsetByUri.GetValueOrDefault(line);
          nextOffsetByUri[line] = offset.Value + length;
        }

        segments.Add(new(
          line,
          pendingDuration ?? 0,
          pendingTitle,
          mediaSequence + segments.Count,
          offset,
          pendingLength,
          pendingDiscontinuity,
          discontinuitySequence + discontinuitiesSoFar,
          pendingDate,
          key is { IsEncrypted: true } ? key : null,
          map,
          pendingGap));

        // A program date carries on to later segments, advanced by the durations between.
        pendingDate = pendingDate?.AddSeconds(pendingDuration ?? 0);
        pendingDuration = null;
        pendingTitle = null;
        pendingLength = null;
        pendingOffset = null;
        pendingDiscontinuity = false;
        pendingGap = false;
        continue;
      }

      var colon = line.IndexOf(':');
      var tag = colon < 0 ? line : line[..colon];
      var value = colon < 0 ? string.Empty : line[(colon + 1)..];

      switch (tag) {
        case "#EXT-X-VERSION":
          version = (int)_Integer(value, tag);
          break;
        case "#EXT-X-TARGETDURATION":
          targetDuration = _Decimal(value, tag);
          break;
        case "#EXT-X-MEDIA-SEQUENCE":
          if (!mediaSequenceSeen && segments.Count == 0)
            mediaSequence = _Integer(value, tag);
          mediaSequenceSeen = true;
          break;
        case "#EXT-X-DISCONTINUITY-SEQUENCE":
          discontinuitySequence = _Integer(value, tag);
          break;
        case "#EXT-X-PLAYLIST-TYPE":
          playlistType = value.Trim();
          break;
        case "#EXT-X-ENDLIST":
          endList = true;
          break;
        case "#EXT-X-INDEPENDENT-SEGMENTS":
          independent = true;
          break;
        case "#EXT-X-I-FRAMES-ONLY":
          iFramesOnly = true;
          break;
        case "#EXTINF": {
          var comma = value.IndexOf(',');
          pendingDuration = _Decimal(comma < 0 ? value : value[..comma], tag);
          pendingTitle = comma < 0 || comma == value.Length - 1 ? null : value[(comma + 1)..];
          break;
        }
        case "#EXT-X-BYTERANGE": {
          var at = value.IndexOf('@');
          pendingLength = _Integer(at < 0 ? value : value[..at], tag);
          pendingOffset = at < 0 ? null : _Integer(value[(at + 1)..], tag);
          break;
        }
        case "#EXT-X-DISCONTINUITY":
          pendingDiscontinuity = true;
          ++discontinuitiesSoFar;
          break;
        case "#EXT-X-GAP":
          pendingGap = true;
          break;
        case "#EXT-X-PROGRAM-DATE-TIME":
          if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
            pendingDate = date;
          break;
        case "#EXT-X-KEY":
          key = _Key(_Attributes(value));
          break;
        case "#EXT-X-MAP": {
          var attributes = _Attributes(value);
          if (!attributes.TryGetValue("URI", out var uri))
            throw new InvalidDataException("EXT-X-MAP names no URI.");

          long? mapOffset = null, mapLength = null;
          if (attributes.TryGetValue("BYTERANGE", out var range)) {
            var at = range.IndexOf('@');
            mapLength = _Integer(at < 0 ? range : range[..at], tag);
            mapOffset = at < 0 ? 0 : _Integer(range[(at + 1)..], tag);
          }

          map = new(uri, mapOffset, mapLength, key is { IsEncrypted: true } ? key : null);
          break;
        }
        case "#EXT-X-STREAM-INF":
          isMaster = true;
          pendingVariant = _Attributes(value);
          break;
        case "#EXT-X-MEDIA": {
          isMaster = true;
          var attributes = _Attributes(value);
          var rendition = new HlsRendition(
            attributes.GetValueOrDefault("TYPE", string.Empty),
            attributes.GetValueOrDefault("GROUP-ID", string.Empty),
            attributes.GetValueOrDefault("NAME", string.Empty),
            attributes.GetValueOrDefault("LANGUAGE"),
            attributes.GetValueOrDefault("URI"),
            _Yes(attributes, "DEFAULT"),
            _Yes(attributes, "AUTOSELECT"),
            _Yes(attributes, "FORCED"),
            attributes.GetValueOrDefault("CHANNELS"));
          renditions.Add(rendition);
          if (rendition.Uri != null && !rendition.Type.Equals("CLOSED-CAPTIONS", StringComparison.Ordinal))
            _AddUnique(playlistUris, rendition.Uri);
          break;
        }
      }
    }

    return new() {
      IsMaster = isMaster,
      Version = version,
      TargetDuration = targetDuration,
      MediaSequence = mediaSequence,
      DiscontinuitySequence = discontinuitySequence,
      PlaylistType = playlistType,
      EndList = endList,
      IndependentSegments = independent,
      IFramesOnly = iFramesOnly,
      Segments = segments,
      Variants = variants,
      Renditions = renditions,
      PlaylistUris = playlistUris,
    };
  }

  /// <summary>Rewrites every URI the playlist names through <paramref name="rewrite"/>, leaving everything else as written.</summary>
  /// <remarks>
  /// Used to make a playlist self-contained: URI lines and the <c>URI</c> attribute of
  /// <c>EXT-X-KEY</c>, <c>EXT-X-MAP</c>, <c>EXT-X-MEDIA</c> and <c>EXT-X-I-FRAME-STREAM-INF</c> are
  /// the only places a playlist names another resource.
  /// </remarks>
  public static string RewriteUris(string text, Func<string, string> rewrite) {
    ArgumentNullException.ThrowIfNull(text);
    ArgumentNullException.ThrowIfNull(rewrite);

    var builder = new StringBuilder(text.Length + 256);
    foreach (var raw in text.Split('\n')) {
      var line = raw.TrimEnd('\r');
      var trimmed = line.Trim();
      if (trimmed.Length != 0 && trimmed[0] != '#')
        builder.Append(rewrite(trimmed));
      else if (trimmed.StartsWith("#EXT-X-KEY:", StringComparison.Ordinal)
               || trimmed.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal)
               || trimmed.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal)
               || trimmed.StartsWith("#EXT-X-I-FRAME-STREAM-INF:", StringComparison.Ordinal)
               || trimmed.StartsWith("#EXT-X-SESSION-KEY:", StringComparison.Ordinal))
        builder.Append(_RewriteUriAttribute(trimmed, rewrite));
      else
        builder.Append(line);
      builder.Append('\n');
    }

    // Split leaves one empty piece after a final newline; do not double it.
    if (text.EndsWith('\n') && builder.Length > 0)
      builder.Length -= 1;

    return builder.ToString();
  }

  private static string _RewriteUriAttribute(string line, Func<string, string> rewrite) {
    var at = line.IndexOf("URI=\"", StringComparison.Ordinal);
    while (at > 0 && line[at - 1] is not (':' or ','))
      at = line.IndexOf("URI=\"", at + 1, StringComparison.Ordinal);
    if (at < 0)
      return line;

    var start = at + 5;
    var end = line.IndexOf('"', start);
    if (end < 0)
      return line;

    return line[..start] + rewrite(line[start..end]) + line[end..];
  }

  private static void _AddUnique(List<string> list, string uri) {
    if (!list.Contains(uri))
      list.Add(uri);
  }

  private static HlsVariant _Variant(string uri, Dictionary<string, string> attributes) {
    int width = 0, height = 0;
    if (attributes.TryGetValue("RESOLUTION", out var resolution)) {
      var x = resolution.IndexOf('x', StringComparison.OrdinalIgnoreCase);
      if (x > 0) {
        int.TryParse(resolution[..x], NumberStyles.Integer, CultureInfo.InvariantCulture, out width);
        int.TryParse(resolution[(x + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out height);
      }
    }

    double? frameRate = attributes.TryGetValue("FRAME-RATE", out var rate)
                        && double.TryParse(rate, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
      ? parsed
      : null;

    return new(
      uri,
      attributes.TryGetValue("BANDWIDTH", out var bandwidth) ? _Integer(bandwidth, "BANDWIDTH") : 0,
      attributes.TryGetValue("AVERAGE-BANDWIDTH", out var average) ? _Integer(average, "AVERAGE-BANDWIDTH") : null,
      attributes.GetValueOrDefault("CODECS"),
      width,
      height,
      frameRate,
      attributes.GetValueOrDefault("AUDIO"),
      attributes.GetValueOrDefault("VIDEO"),
      attributes.GetValueOrDefault("SUBTITLES"),
      attributes.GetValueOrDefault("CLOSED-CAPTIONS"));
  }

  private static HlsKey _Key(Dictionary<string, string> attributes) {
    var method = attributes.GetValueOrDefault("METHOD", "NONE");
    byte[]? iv = null;
    if (attributes.TryGetValue("IV", out var text)) {
      var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
      if (hex.Length > 32)
        throw new InvalidDataException($"EXT-X-KEY IV '{text}' is longer than 128 bits.");

      iv = new byte[16];
      var bytes = Convert.FromHexString(hex.PadLeft(32, '0'));
      bytes.CopyTo(iv, 0);
    }

    return new(method, attributes.GetValueOrDefault("URI"), iv,
      attributes.GetValueOrDefault("KEYFORMAT", "identity"), attributes.GetValueOrDefault("KEYFORMATVERSIONS"));
  }

  private static bool _Yes(Dictionary<string, string> attributes, string name)
    => attributes.TryGetValue(name, out var value) && value.Equals("YES", StringComparison.OrdinalIgnoreCase);

  /// <summary>Splits an attribute list (RFC 8216 §4.2): comma-separated <c>NAME=value</c>, quoted strings kept whole.</summary>
  internal static Dictionary<string, string> _Attributes(string text) {
    var result = new Dictionary<string, string>(StringComparer.Ordinal);
    var at = 0;
    while (at < text.Length) {
      while (at < text.Length && text[at] is ' ' or ',')
        ++at;

      var equals = text.IndexOf('=', at);
      if (equals < 0)
        break;

      var name = text[at..equals].Trim();
      at = equals + 1;
      string value;
      if (at < text.Length && text[at] == '"') {
        var close = text.IndexOf('"', at + 1);
        if (close < 0)
          close = text.Length;
        value = text[(at + 1)..close];
        at = Math.Min(text.Length, close + 1);
      } else {
        var comma = text.IndexOf(',', at);
        if (comma < 0)
          comma = text.Length;
        value = text[at..comma].Trim();
        at = comma;
      }

      result[name] = value;
    }

    return result;
  }

  private static long _Integer(string text, string tag)
    => long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= 0
      ? value
      : throw new InvalidDataException($"{tag} states '{text}', which is not a non-negative integer.");

  private static double _Decimal(string text, string tag)
    => double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= 0 && double.IsFinite(value)
      ? value
      : throw new InvalidDataException($"{tag} states '{text}', which is not a non-negative number.");
}
