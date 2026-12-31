using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using FileFormat.Core;
using FileFormat.Mp4;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Dash;

/// <summary>How a DASH presentation is cut.</summary>
public sealed record DashWriterOptions {

  /// <summary>The defaults: segments of about four seconds — FFmpeg's <c>dash</c> muxer's <c>seg_duration</c> default is five; four keeps a two-second GOP whole.</summary>
  public static readonly DashWriterOptions Default = new();

  /// <summary>The duration a segment is cut at, at the first video key frame on or after it.</summary>
  public double SegmentDuration { get; init; } = 4.0;
}

/// <summary>
/// Writes a static MPEG-DASH presentation (ISO/IEC 23009-1, ISOBMFF live profile): one fMP4
/// representation per stream, each an initialisation segment and media segments addressed by a
/// <c>SegmentTemplate</c> with <c>$Number$</c> and a <c>SegmentTimeline</c>.
/// </summary>
/// <remarks>
/// The layout is the one FFmpeg's LGPL-2.1-or-later <c>libavformat/dashenc.c</c> writes by default —
/// an adaptation set per stream, <c>init-stream$RepresentationID$.m4s</c> and
/// <c>chunk-stream$RepresentationID$-$Number%05d$.m4s</c> — prefixed here with the MPD's own name so
/// two presentations can share a folder. Every representation is cut at the same instants: the first
/// video key frame at least <see cref="DashWriterOptions.SegmentDuration"/> after the previous cut,
/// which keeps segments aligned across adaptation sets (<c>segmentAlignment</c>). The fragments
/// themselves are written by <see cref="Mp4Writer"/>'s fragment builder, so the samples carry the
/// timestamps the classic MP4 writer would give them.
/// <para/>
/// <see cref="FinishFiles"/> is the presentation as stored. <see cref="Finish"/> has to answer with
/// one array, so it addresses the same segments through a <c>SegmentList</c> of RFC 2397
/// <c>data:</c> URIs — an MPD this package's reader opens on its own, which players fetching over
/// the network will not follow.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class DashWriter : IVideoContainerWriter<DashWriter> {

  private static readonly XNamespace _Mpd = DashManifest.Namespace;

  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly VideoMetadata _metadata;
  private readonly DashWriterOptions _options;
  private readonly List<CodedPacket> _packets = [];
  private bool _finished;

  /// <summary>One stream cut into its representation's segments.</summary>
  private sealed record _Representation(MediaStreamInfo Stream, long Timescale, byte[] Init, List<(byte[] Data, long Time, long Duration)> Segments, long Bytes);

  private DashWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata, DashWriterOptions options) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    ArgumentNullException.ThrowIfNull(options);
    if (streams.Count == 0)
      throw new ArgumentException("A DASH presentation needs at least one stream.", nameof(streams));
    if (options.SegmentDuration is <= 0 or > 86_400 || !double.IsFinite(options.SegmentDuration))
      throw new ArgumentOutOfRangeException(nameof(options), options.SegmentDuration, "Segment duration must be a positive number of seconds.");

    // Every stream becomes a representation of its own, so each has to be one an MP4 track can hold.
    foreach (var stream in streams)
      _ = new Mp4Writer.FragmentBuilder([StreamingMedia.Reindex(stream, 0)], metadata, []);

    this._streams = streams;
    this._metadata = metadata;
    this._options = options;
  }

  public static string PrimaryExtension => ".mpd";
  public static string[] FileExtensions => [".mpd"];

  public static DashWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata, DashWriterOptions.Default);

  /// <summary>Begins a presentation cut as <paramref name="options"/> asks.</summary>
  public static DashWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata, DashWriterOptions options) => new(streams, metadata, options);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("DASH writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Count)
      throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex, "Packet names no declared stream.");

    this._packets.Add(packet);
  }

  /// <summary>The presentation as one self-contained MPD, its segments inlined as <c>data:</c> URIs in a <c>SegmentList</c>.</summary>
  public byte[] Finish() {
    var (representations, duration) = this._Cut();
    var mpd = this._BuildMpd(representations, duration, (period, index, representation) => {
      var list = new XElement(_Mpd + "SegmentList",
        new XAttribute("timescale", representation.Timescale),
        new XElement(_Mpd + "Initialization", new XAttribute("sourceURL", ManifestResources.DataUri("video/mp4", representation.Init))));
      foreach (var segment in representation.Segments)
        list.Add(new XElement(_Mpd + "SegmentURL", new XAttribute("media", ManifestResources.DataUri("video/iso.segment", segment.Data))));
      return list;
    });

    return Encoding.UTF8.GetBytes(mpd);
  }

  /// <summary>The MPD named <paramref name="fileName"/> and, beside it, every representation's initialisation and media segments.</summary>
  public IReadOnlyList<ContainerFile> FinishFiles(string fileName) {
    ArgumentException.ThrowIfNullOrEmpty(fileName);
    var (representations, duration) = this._Cut();
    var stem = Path.GetFileNameWithoutExtension(fileName);
    var initTemplate = stem + "-init-stream$RepresentationID$.m4s";
    var mediaTemplate = stem + "-chunk-stream$RepresentationID$-$Number%05d$.m4s";

    var mpd = this._BuildMpd(representations, duration, (_, _, representation) => {
      var timeline = new XElement(_Mpd + "SegmentTimeline");
      XElement? last = null;
      var expected = representation.Segments.Count == 0 ? 0 : representation.Segments[0].Time;
      foreach (var (_, time, length) in representation.Segments) {
        if (last != null && time == expected && (long)last.Attribute("d")! == length) {
          last.SetAttributeValue("r", ((long?)last.Attribute("r") ?? 0) + 1);
        } else {
          last = new XElement(_Mpd + "S", new XAttribute("t", time), new XAttribute("d", length));
          timeline.Add(last);
        }

        expected = time + length;
      }

      return new XElement(_Mpd + "SegmentTemplate",
        new XAttribute("timescale", representation.Timescale),
        new XAttribute("initialization", initTemplate),
        new XAttribute("media", mediaTemplate),
        new XAttribute("startNumber", 1),
        timeline);
    });

    var files = new List<ContainerFile> { new(fileName, Encoding.UTF8.GetBytes(mpd)) };
    var values = new Dictionary<string, string>(StringComparer.Ordinal);
    for (var r = 0; r < representations.Count; ++r) {
      values["RepresentationID"] = r.ToString(CultureInfo.InvariantCulture);
      files.Add(new(DashManifest._Substitute(initTemplate, values, null, null), representations[r].Init));
      for (var s = 0; s < representations[r].Segments.Count; ++s)
        files.Add(new(DashManifest._Substitute(mediaTemplate, values, s + 1, representations[r].Segments[s].Time), representations[r].Segments[s].Data));
    }

    return files;
  }

  // ------------------------------------------------------------------------------------------

  /// <summary>Cuts every stream at the same instants and writes each as a fragmented MP4 representation.</summary>
  private (List<_Representation> Representations, double Duration) _Cut() {
    if (this._finished)
      throw new InvalidOperationException("DASH writer has already been finished.");
    if (this._packets.Count == 0)
      throw new InvalidDataException("A DASH presentation needs at least one packet.");
    this._finished = true;

    var times = this._packets.Select(p => StreamingMedia._Seconds(p, this._streams)).ToArray();
    for (var i = 0; i < times.Length; ++i)
      if (!double.IsFinite(times[i]))
        times[i] = i == 0 ? 0 : times[i - 1];

    // The cut instants, from the first video stream's key frames, or from any packet without video.
    var video = this._streams.FirstOrDefault(static s => s.Kind == MediaStreamKind.Video)?.Index;
    var cuts = new List<double>();
    double? last = null;
    for (var i = 0; i < this._packets.Count; ++i) {
      var packet = this._packets[i];
      var eligible = video == null || packet.StreamIndex == video && packet.IsKeyFrame;
      if (!eligible)
        continue;
      if (last == null) {
        last = times[i];
        continue;
      }

      if (times[i] - last.Value >= this._options.SegmentDuration - 1e-9) {
        cuts.Add(times[i]);
        last = times[i];
      }
    }

    var representations = new List<_Representation>(this._streams.Count);
    var duration = 0.0;
    for (var s = 0; s < this._streams.Count; ++s) {
      var stream = StreamingMedia.Reindex(this._streams[s], 0);
      var own = new List<CodedPacket>();
      var ownTimes = new List<double>();
      for (var i = 0; i < this._packets.Count; ++i)
        if (this._packets[i].StreamIndex == s) {
          own.Add(this._packets[i] with { StreamIndex = 0 });
          ownTimes.Add(times[i]);
        }

      var builder = new Mp4Writer.FragmentBuilder([stream], this._metadata, own);
      var timescale = builder.Timescale(0);
      var segments = new List<(byte[], long, long)>();
      var bytes = 0L;
      var start = 0;
      for (var c = 0; c <= cuts.Count && start < own.Count; ++c) {
        var stop = start;
        while (stop < own.Count && (c == cuts.Count || ownTimes[stop] < cuts[c] - 1e-9))
          ++stop;
        if (stop == start)
          continue;

        var indices = Enumerable.Range(start, stop - start).ToList();
        var data = builder.MediaSegment(checked((uint)segments.Count + 1), indices);
        var segmentTime = builder.DecodeTime(start);
        var segmentEnd = stop < own.Count ? builder.DecodeTime(stop) : builder.DecodeTime(stop - 1) + builder.Duration(stop - 1);
        segments.Add((data, segmentTime, Math.Max(1, segmentEnd - segmentTime)));
        bytes += data.Length;
        start = stop;
      }

      if (segments.Count != 0) {
        var (_, firstTime, _) = segments[0];
        var (_, lastTime, lastLength) = segments[^1];
        duration = Math.Max(duration, (double)(lastTime + lastLength) / timescale);
        _ = firstTime;
      }

      representations.Add(new(this._streams[s], timescale, builder.InitSegment(), segments, bytes));
    }

    return (representations, duration);
  }

  private string _BuildMpd(List<_Representation> representations, double duration, Func<int, int, _Representation, XElement> addressing) {
    var period = new XElement(_Mpd + "Period", new XAttribute("id", "0"), new XAttribute("start", "PT0.0S"));
    for (var r = 0; r < representations.Count; ++r) {
      var representation = representations[r];
      var stream = representation.Stream;
      var contentType = stream.Kind switch {
        MediaStreamKind.Video => "video",
        MediaStreamKind.Audio => "audio",
        MediaStreamKind.Subtitle => "text",
        _ => "application",
      };
      var mimeType = contentType is "video" or "audio" ? contentType + "/mp4" : "application/mp4";
      var seconds = representation.Segments.Sum(static s => (double)s.Duration) / representation.Timescale;
      var bandwidth = seconds > 0 ? (long)Math.Ceiling(representation.Bytes * 8 / seconds) : 0;

      var set = new XElement(_Mpd + "AdaptationSet",
        new XAttribute("id", r),
        new XAttribute("contentType", contentType),
        new XAttribute("startWithSAP", 1),
        new XAttribute("segmentAlignment", "true"));
      if (!string.IsNullOrEmpty(stream.Language))
        set.Add(new XAttribute("lang", stream.Language));

      var element = new XElement(_Mpd + "Representation",
        new XAttribute("id", r),
        new XAttribute("mimeType", mimeType),
        new XAttribute("bandwidth", bandwidth));
      if (_Codecs(stream) is { } codecs)
        element.Add(new XAttribute("codecs", codecs));
      if (stream.Kind == MediaStreamKind.Video && stream.Width > 0 && stream.Height > 0) {
        element.Add(new XAttribute("width", stream.Width), new XAttribute("height", stream.Height));
        if (stream.FrameRate is { Numerator: > 0, Denominator: > 0 } rate)
          element.Add(new XAttribute("frameRate", rate.Denominator == 1 ? rate.Numerator.ToString(CultureInfo.InvariantCulture) : $"{rate.Numerator}/{rate.Denominator}"));
      }

      if (stream.Kind == MediaStreamKind.Audio && stream.SampleRate > 0)
        element.Add(new XAttribute("audioSamplingRate", stream.SampleRate));

      element.Add(addressing(0, r, representation));
      set.Add(element);
      period.Add(set);
    }

    var mpd = new XElement(_Mpd + "MPD",
      new XAttribute("profiles", "urn:mpeg:dash:profile:isoff-live:2011"),
      new XAttribute("type", "static"),
      new XAttribute("mediaPresentationDuration", _Duration(duration)),
      new XAttribute("minBufferTime", _Duration(this._options.SegmentDuration)));
    if (!string.IsNullOrEmpty(this._metadata.Title))
      mpd.Add(new XElement(_Mpd + "ProgramInformation", new XElement(_Mpd + "Title", this._metadata.Title)));
    mpd.Add(period);

    return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + mpd.ToString() + "\n";
  }

  private static string _Duration(double seconds)
    => "PT" + seconds.ToString("0.0##", CultureInfo.InvariantCulture) + "S";

  /// <summary>
  /// The RFC 6381 <c>codecs</c> value where the sample entry states it without decoding anything:
  /// <c>avc1.PPCCLL</c> from <c>avcC</c>'s profile, compatibility and level bytes, and
  /// <c>apv1.apvf33.apvl60.apvb3</c> from <c>apvC</c> as OpenAPV's binding defines it; otherwise none,
  /// which the attribute's being optional allows.
  /// </summary>
  private static string? _Codecs(MediaStreamInfo stream) {
    var entry = stream.CodecPrivateData.Span;
    if (entry.Length < 8)
      return null;

    var type = Encoding.ASCII.GetString(entry.Slice(4, 4));
    if (type is "avc1" or "avc3") {
      var avcC = entry.IndexOf("avcC"u8);
      if (avcC > 0 && avcC + 8 <= entry.Length)
        return $"{type}.{entry[avcC + 5]:X2}{entry[avcC + 6]:X2}{entry[avcC + 7]:X2}";
    }

    if (type is "apv1" && FileFormat.ApvVideo.ApvConfigurationRecord.TryReadSampleEntry(entry, out var apv))
      return $"{type}.apvf{apv.ProfileIdc}.apvl{apv.LevelIdc}.apvb{apv.BandIdc}";

    return null;
  }
}
