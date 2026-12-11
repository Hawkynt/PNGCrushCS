using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Dash;

/// <summary>
/// An MPEG-DASH presentation (ISO/IEC 23009-1): an MPD and the fMP4/CMAF, WebM or MPEG-TS segments
/// it addresses, demuxed as one film.
/// </summary>
/// <remarks>
/// Rung 1 of the sourcing ladder: segment addressing follows FFmpeg's LGPL-2.1-or-later
/// <c>libavformat/dashdec.c</c>, converted (see <see cref="DashManifest"/>). Each representation's
/// initialisation segment and media segments are put end to end and read by the container they are
/// in — this package's MP4 reader, which walks movie fragments, its Matroska reader for the WebM
/// profile, or its transport stream reader — exactly as FFmpeg hands them to its own demuxers.
/// <para/>
/// Streams are listed as FFmpeg's demuxer lists them: every video representation, then every audio
/// one, then every subtitle one, each in document order. A multi-period presentation is played period
/// after period, the representations of later periods matched to the first period's by position and
/// their timestamps moved by the period's start, so the film runs on without restarting its clock.
/// <para/>
/// <c>ContentProtection</c> is detected and reported — <see cref="DashRepresentation.IsEncrypted"/> —
/// and the encrypted samples are demuxed as the ciphertext they are; decrypting common encryption
/// needs the DRM system's key, which an MPD never carries. Local only: segments are read from files
/// and <c>data:</c> URIs, never fetched from the network; a dynamic (live) MPD is read as far as its
/// stated segments go.
/// </remarks>
[FormatDetectionPriority(60)]
[FormatMimeType("application/dash+xml")]
public sealed class DashContainer : IVideoContainerReader<DashContainer> {

  private readonly Lazy<(MediaStreamInfo[] Streams, List<_Track> Tracks)> _opened;

  /// <summary>One representation as a run of periods, and where its streams sit among all of them.</summary>
  private sealed record _Track(DashRepresentation[] PerPeriod, SegmentMedia First, int FirstStream);

  private DashContainer(string text, string? location) {
    this.Manifest = DashManifest.Parse(text, location);
    this.Location = location;
    if (this.Manifest.Periods.Count == 0 || this.Manifest.Periods[0].Representations.Count == 0)
      throw new InvalidDataException("The MPD has no period with a representation in it.");

    this._opened = new(this._Open);
  }

  /// <summary>The parsed MPD.</summary>
  public DashManifest Manifest { get; }

  /// <summary>The MPD's absolute URI, or <c>null</c> when it was handed over as bytes.</summary>
  public string? Location { get; }

  /// <summary>The representations whose streams make up the film — the first period's, in stream order.</summary>
  public IReadOnlyList<DashRepresentation> Representations => this._opened.Value.Tracks.Select(static t => t.PerPeriod[0]).ToArray();

  /// <summary>Whether any representation states content protection.</summary>
  public bool IsEncrypted => this.Manifest.Periods.SelectMany(static p => p.Representations).Any(static r => r.IsEncrypted);

  public static string PrimaryExtension => ".mpd";
  public static string[] FileExtensions => [".mpd"];

  /// <summary>An XML document whose root is <c>&lt;MPD&gt;</c> in the DASH namespace.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    var span = header.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? header[3..] : header;
    var first = 0;
    while (first < span.Length && span[first] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
      ++first;
    if (first >= span.Length || span[first] != '<')
      return false;

    return DashManifest.LooksLikeManifest(span) ? true : null;
  }

  public static DashContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  /// <summary>Opens an MPD from its bytes; only absolute references can be followed.</summary>
  public static DashContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(_Text(data), null);
  }

  /// <summary>Opens an MPD file, resolving its references against the folder it is in.</summary>
  public static DashContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("MPD not found.", file.FullName);

    return new(_Text(File.ReadAllBytes(file.FullName)), ManifestResources.BaseOf(file));
  }

  /// <summary>The MPD with an absolute <c>BaseURL</c>, so its bytes still lead to the segments beside the file.</summary>
  public static byte[] ReadSelfContained(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return Encoding.UTF8.GetBytes(DashManifest.Rebase(_Text(File.ReadAllBytes(file.FullName)), ManifestResources.BaseOf(file)));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(DashContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._opened.Value.Streams;
  }

  /// <summary>Every packet of every representation, period after period, interleaved by decode time.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(DashContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Walk(startSeconds: null);
  }

  /// <summary>
  /// The packets from the segment holding <paramref name="seconds"/> on, found through the
  /// representation's own segment times — its <c>SegmentTimeline</c>, its template durations, or the
  /// subsegments its <c>sidx</c> lists — starting at a key frame.
  /// </summary>
  public static IEnumerable<CodedPacket> ReadPacketsFrom(DashContainer container, double seconds) {
    ArgumentNullException.ThrowIfNull(container);
    var streams = container._opened.Value.Streams;
    var started = new bool[streams.Length];
    foreach (var packet in container._Walk(seconds)) {
      if (streams[packet.StreamIndex].Kind == MediaStreamKind.Video && !started[packet.StreamIndex]) {
        if (!packet.IsKeyFrame)
          continue;
        started[packet.StreamIndex] = true;
      }

      yield return packet;
    }
  }

  public static VideoMetadata Metadata(DashContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var streams = container._opened.Value.Streams;
    var manifest = container.Manifest;
    var duration = manifest.Duration ?? manifest.Periods.Sum(static p => p.Duration ?? 0);
    return new() {
      Duration = duration > 0 ? TimeSpan.FromSeconds(duration) : null,
      Streams = streams.Select(static s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec, s.Language, s.Name)).ToArray(),
    };
  }

  // ------------------------------------------------------------------------------------------

  private static string _Text(byte[] data) {
    var text = Encoding.UTF8.GetString(data);
    return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
  }

  /// <summary>The order FFmpeg lists representations in: video, then audio, then subtitles, then anything else.</summary>
  private static int _Rank(DashRepresentation representation) => representation.ContentType switch {
    "video" => 0,
    "audio" => 1,
    "text" => 2,
    _ => 3,
  };

  private (MediaStreamInfo[] Streams, List<_Track> Tracks) _Open() {
    var periods = this.Manifest.Periods;
    var first = periods[0].Representations.OrderBy(_Rank).ToList(); // OrderBy is stable: document order within a rank.

    var streams = new List<MediaStreamInfo>();
    var tracks = new List<_Track>();
    for (var r = 0; r < first.Count; ++r) {
      var perPeriod = new DashRepresentation[periods.Count];
      perPeriod[0] = first[r];
      for (var p = 1; p < periods.Count; ++p) {
        var later = periods[p].Representations.OrderBy(_Rank).ToList();
        if (later.Count != first.Count || _Rank(later[r]) != _Rank(first[r]))
          throw new NotSupportedException(
            $"Period {p} of the MPD offers {later.Count} representations where period 0 offers {first.Count}, or in another order of content types; periods that change the set of streams cannot be played as one film.");
        perPeriod[p] = later[r];
      }

      var media = _OpenRepresentation(first[r], 0);
      tracks.Add(new(perPeriod, media, streams.Count));
      foreach (var stream in media.Streams) {
        var described = StreamingMedia.Reindex(stream, streams.Count, first[r].Language, first[r].Id);
        streams.Add(first[r].IsEncrypted ? _Encrypted(described) : described);
      }
    }

    return ([.. streams], tracks);
  }

  /// <summary>An encrypted stream keeps its geometry but no decoder will be offered its ciphertext.</summary>
  private static MediaStreamInfo _Encrypted(MediaStreamInfo stream)
    => new() {
      Index = stream.Index,
      Kind = stream.Kind,
      Codec = stream.Codec,
      Handler = stream.Handler,
      CodecId = "encrypted:" + (stream.CodecId ?? stream.Codec.ToString()),
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = stream.BitsPerPixel,
      SampleRate = stream.SampleRate,
      Channels = stream.Channels,
      BitsPerSample = stream.BitsPerSample,
      CodecPrivateData = stream.CodecPrivateData,
      ContainerPrivateData = stream.ContainerPrivateData,
      Language = stream.Language,
      Name = stream.Name,
    };

  /// <summary>Puts a representation's initialisation segment and media segments, from <paramref name="firstSegment"/> on, end to end and opens them.</summary>
  private static SegmentMedia _OpenRepresentation(DashRepresentation representation, int firstSegment) {
    using var buffer = new MemoryStream();
    if (representation.Initialization is { } init)
      buffer.Write(ManifestResources.Fetch(init.Uri, init.Offset, init.Length));

    // SegmentBase without a sidx: the whole file, of which the initialisation range is the head.
    var segments = representation.Segments;
    if (segments.Count == 0)
      throw new InvalidDataException($"Representation '{representation.Id}' addresses no media segment.");

    for (var i = firstSegment; i < segments.Count; ++i) {
      var segment = segments[i];
      buffer.Write(ManifestResources.Fetch(segment.Uri, segment.Offset, segment.Length));
    }

    return StreamingMedia.Open(buffer.ToArray(), $"representation '{representation.Id}'");
  }

  private static int _SegmentAt(DashRepresentation representation, double seconds) {
    var segments = representation.Segments;
    for (var i = segments.Count - 1; i >= 0; --i)
      if (segments[i].Time is { } time
          && (double)(time - representation.PresentationTimeOffset) / representation.Timescale <= seconds + 1e-9)
        return i;

    return 0;
  }

  private IEnumerable<CodedPacket> _Walk(double? startSeconds) {
    var (streams, tracks) = this._opened.Value;
    var periods = this.Manifest.Periods;
    var parts = new List<(int, IReadOnlyList<MediaStreamInfo>, Func<IEnumerable<CodedPacket>>)>();

    foreach (var track in tracks) {
      var count = track.First.Streams.Count;
      var local = streams.Skip(track.FirstStream).Take(count).ToArray();
      parts.Add((track.FirstStream, local, () => this._TrackPackets(track, local, periods, startSeconds)));
    }

    return StreamingMedia.Interleave(parts);
  }

  private IEnumerable<CodedPacket> _TrackPackets(_Track track, MediaStreamInfo[] local, IReadOnlyList<DashPeriod> periods, double? startSeconds) {
    var origin = periods[0].Start - (double)track.PerPeriod[0].PresentationTimeOffset / track.PerPeriod[0].Timescale;
    for (var p = 0; p < periods.Count; ++p) {
      var representation = track.PerPeriod[p];
      var periodEnd = periods[p].Start + (periods[p].Duration ?? double.PositiveInfinity);
      if (startSeconds is { } seek && seek >= periodEnd)
        continue;

      SegmentMedia media;
      if (startSeconds is { } within && within > periods[p].Start)
        media = _OpenRepresentation(representation, _SegmentAt(representation, within - periods[p].Start + (double)representation.PresentationTimeOffset / representation.Timescale));
      else
        media = p == 0 ? track.First : _OpenRepresentation(representation, 0);

      // A later period's media counts from its own presentationTimeOffset; on the presentation's
      // timeline it starts at the period's start.
      var shiftSeconds = p == 0 ? 0 : periods[p].Start - (double)representation.PresentationTimeOffset / representation.Timescale - origin;
      foreach (var packet in media.Packets()) {
        if ((uint)packet.StreamIndex >= (uint)local.Length)
          continue;

        var timeBase = local[packet.StreamIndex].TimeBase;
        if (shiftSeconds == 0 || !timeBase.IsKnown) {
          yield return packet;
          continue;
        }

        var shift = (long)Math.Round(shiftSeconds * timeBase.Denominator / timeBase.Numerator);
        yield return packet with {
          PresentationTimestamp = packet.PresentationTimestamp + shift,
          DecodeTimestamp = packet.DecodeTimestamp + shift,
        };
      }
    }
  }
}
