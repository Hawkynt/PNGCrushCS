using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Dash;

/// <summary>A <c>ContentProtection</c> descriptor (ISO/IEC 23009-1 §5.8.4.1, ISO/IEC 23001-7 §11).</summary>
/// <param name="SchemeIdUri">The scheme: <c>urn:mpeg:dash:mp4protection:2011</c> or a DRM system's <c>urn:uuid:</c>.</param>
/// <param name="Value">The scheme's value — <c>cenc</c>, <c>cbcs</c>, or a DRM system's name.</param>
/// <param name="DefaultKeyId">The <c>cenc:default_KID</c>, where one is stated.</param>
public sealed record DashContentProtection(string SchemeIdUri, string? Value, string? DefaultKeyId);

/// <summary>One addressable piece of a representation: a URL and, optionally, a byte range of it.</summary>
/// <param name="Uri">The absolute reference.</param>
/// <param name="Offset">Where the range starts.</param>
/// <param name="Length">How long it is, or <c>null</c> for the rest of the resource.</param>
/// <param name="Time">Its start in the segment information's time scale, where the addressing states one.</param>
/// <param name="Duration">Its duration in that time scale, where stated.</param>
public sealed record DashSegment(string Uri, long Offset, long? Length, long? Time, long? Duration);

/// <summary>One representation of an adaptation set, with every inherited attribute resolved.</summary>
public sealed class DashRepresentation {

  internal DashRepresentation() { }

  /// <summary><c>@id</c>.</summary>
  public required string Id { get; init; }

  /// <summary>The index of the period it belongs to.</summary>
  public required int PeriodIndex { get; init; }

  /// <summary>What it carries: <c>video</c>, <c>audio</c>, <c>text</c> or another content type.</summary>
  public required string ContentType { get; init; }

  /// <summary><c>@mimeType</c>, from the representation or its adaptation set.</summary>
  public string? MimeType { get; init; }

  /// <summary><c>@codecs</c>, from the representation or its adaptation set.</summary>
  public string? Codecs { get; init; }

  /// <summary><c>@bandwidth</c> in bits per second.</summary>
  public long Bandwidth { get; init; }

  /// <summary><c>@width</c>.</summary>
  public int Width { get; init; }

  /// <summary><c>@height</c>.</summary>
  public int Height { get; init; }

  /// <summary><c>@frameRate</c>, as written.</summary>
  public string? FrameRate { get; init; }

  /// <summary><c>@audioSamplingRate</c>.</summary>
  public int AudioSamplingRate { get; init; }

  /// <summary><c>@lang</c> of the adaptation set.</summary>
  public string? Language { get; init; }

  /// <summary>Which addressing scheme the segments were derived from: <c>SegmentBase</c>, <c>SegmentList</c>, <c>SegmentTemplate</c> or <c>BaseURL</c>.</summary>
  public required string Addressing { get; init; }

  /// <summary>The initialisation segment, or <c>null</c> where the media segments are self-initialising.</summary>
  public DashSegment? Initialization { get; init; }

  /// <summary>
  /// The index segment of <c>SegmentBase@indexRange</c> — a <c>sidx</c> for ISO base media, the
  /// <c>Cues</c> for WebM — or <c>null</c>.
  /// </summary>
  public DashSegment? Index { get; init; }

  /// <summary>The media segments, in order — for <c>SegmentBase</c>, the subsegments its <c>sidx</c> lists.</summary>
  public required IReadOnlyList<DashSegment> Segments { get; init; }

  /// <summary>The time scale segment times and durations are counted in.</summary>
  public long Timescale { get; init; } = 1;

  /// <summary><c>@presentationTimeOffset</c>, in <see cref="Timescale"/>.</summary>
  public long PresentationTimeOffset { get; init; }

  /// <summary>The <c>ContentProtection</c> descriptors in force, from the representation and its adaptation set.</summary>
  public IReadOnlyList<DashContentProtection> ContentProtection { get; init; } = [];

  /// <summary>Whether the representation states content protection: its media is encrypted (ISO/IEC 23001-7) and is demuxed as the ciphertext it is.</summary>
  public bool IsEncrypted => this.ContentProtection.Count != 0;
}

/// <summary>One period of a presentation.</summary>
/// <param name="Id"><c>@id</c>.</param>
/// <param name="Start">When it starts, in seconds from the presentation's start.</param>
/// <param name="Duration">How long it lasts, where known.</param>
/// <param name="Representations">Its representations, adaptation set by adaptation set.</param>
public sealed record DashPeriod(string? Id, double Start, double? Duration, IReadOnlyList<DashRepresentation> Representations);

/// <summary>
/// A DASH Media Presentation Description (ISO/IEC 23009-1): periods, adaptation sets and
/// representations, with every segment URL worked out.
/// </summary>
/// <remarks>
/// The addressing rules are ISO/IEC 23009-1 §5.3.9; the reading of them follows FFmpeg's
/// LGPL-2.1-or-later <c>libavformat/dashdec.c</c>, converted: <c>BaseURL</c> resolved level by level
/// from the MPD down to the representation, segment information inherited attribute by attribute
/// from period to adaptation set to representation, <c>$RepresentationID$</c>, <c>$Number$</c>,
/// <c>$Bandwidth$</c> and <c>$Time$</c> substituted with their <c>%0Nd</c> widths, a
/// <c>SegmentTimeline</c>'s <c>@r</c> repeating a duration (and <c>-1</c> repeating it to the next
/// <c>S</c> or the end of the period), and a template without a timeline counting
/// <c>ceil(period duration / segment duration)</c> segments. <c>SegmentBase@indexRange</c> is read as
/// the <c>sidx</c> (ISO/IEC 14496-12 §8.16.3) it names, and its subsegments become the media segments.
/// </remarks>
public sealed class DashManifest {

  /// <summary>The MPD namespace.</summary>
  public const string Namespace = "urn:mpeg:dash:schema:mpd:2011";

  private static readonly XNamespace _Mpd = Namespace;

  /// <summary><c>@type</c>: <c>static</c> or <c>dynamic</c>.</summary>
  public string Type { get; private init; } = "static";

  /// <summary><c>@profiles</c>.</summary>
  public string? Profiles { get; private init; }

  /// <summary><c>@mediaPresentationDuration</c> in seconds, where stated.</summary>
  public double? Duration { get; private init; }

  /// <summary>The periods, in order.</summary>
  public IReadOnlyList<DashPeriod> Periods { get; private init; } = [];

  /// <summary>Whether the bytes are an XML document whose root is an MPD.</summary>
  public static bool LooksLikeManifest(ReadOnlySpan<byte> data) {
    var head = Encoding.UTF8.GetString(data[..Math.Min(data.Length, 4096)]);
    var root = head.IndexOf("<MPD", StringComparison.Ordinal);
    if (root < 0)
      root = head.IndexOf(":MPD", StringComparison.Ordinal);
    return root >= 0 && head.AsSpan(0, root).Trim().ToString() is var before
           && (before.Length == 0 || before.StartsWith('<') || before.StartsWith('﻿'))
           && head.Contains(Namespace, StringComparison.Ordinal);
  }

  /// <summary>Parses an MPD whose relative references resolve against <paramref name="location"/>.</summary>
  /// <param name="text">The MPD.</param>
  /// <param name="location">Its absolute URI, or <c>null</c> when only absolute references can be followed.</param>
  public static DashManifest Parse(string text, string? location) {
    XDocument document;
    try {
      document = XDocument.Parse(text, LoadOptions.None);
    } catch (XmlException e) {
      throw new InvalidDataException("The MPD is not well-formed XML.", e);
    }

    var mpd = document.Root;
    if (mpd == null || mpd.Name != _Mpd + "MPD")
      throw new InvalidDataException($"The document's root is not <MPD xmlns=\"{Namespace}\">.");

    var type = (string?)mpd.Attribute("type") ?? "static";
    var duration = _Seconds((string?)mpd.Attribute("mediaPresentationDuration"));
    var mpdBase = _BaseUrl(mpd, location);

    var periodElements = mpd.Elements(_Mpd + "Period").ToList();
    var periods = new List<DashPeriod>();
    var previousEnd = 0.0;
    for (var p = 0; p < periodElements.Count; ++p) {
      var period = periodElements[p];
      var start = _Seconds((string?)period.Attribute("start")) ?? previousEnd;
      var periodDuration = _Seconds((string?)period.Attribute("duration"));
      if (periodDuration == null) {
        var nextStart = p + 1 < periodElements.Count ? _Seconds((string?)periodElements[p + 1].Attribute("start")) : null;
        periodDuration = nextStart != null ? nextStart - start : duration != null ? duration - start : null;
      }

      var periodBase = _BaseUrl(period, mpdBase);
      var representations = new List<DashRepresentation>();
      foreach (var set in period.Elements(_Mpd + "AdaptationSet")) {
        var setBase = _BaseUrl(set, periodBase);
        foreach (var representation in set.Elements(_Mpd + "Representation"))
          representations.Add(_Representation(p, period, set, representation, _BaseUrl(representation, setBase), periodDuration));
      }

      periods.Add(new((string?)period.Attribute("id"), start, periodDuration, representations));
      previousEnd = start + (periodDuration ?? 0);
    }

    return new() {
      Type = type,
      Profiles = (string?)mpd.Attribute("profiles"),
      Duration = duration,
      Periods = periods,
    };
  }

  /// <summary>
  /// Makes an MPD's relative references absolute against <paramref name="location"/>, so its bytes
  /// still lead to its segments wherever they are held: every relative MPD-level <c>BaseURL</c> is
  /// resolved, and an MPD with none gets one naming the folder it is in.
  /// </summary>
  public static string Rebase(string text, string location) {
    var document = XDocument.Parse(text, LoadOptions.PreserveWhitespace);
    var mpd = document.Root ?? throw new InvalidDataException("The MPD has no root element.");
    var bases = mpd.Elements(_Mpd + "BaseURL").ToList();
    if (bases.Count == 0)
      mpd.AddFirst(new XElement(_Mpd + "BaseURL", location));
    else
      foreach (var element in bases)
        if (ManifestResources.IsRelative(element.Value.Trim()))
          element.Value = ManifestResources.Resolve(element.Value.Trim(), location);

    var declaration = document.Declaration?.ToString();
    return (declaration != null ? declaration + "\n" : string.Empty) + document.Root!.ToString(SaveOptions.DisableFormatting);
  }

  // ------------------------------------------------------------------------------------------

  private static DashRepresentation _Representation(
    int periodIndex, XElement period, XElement set, XElement representation, string? baseUrl, double? periodDuration) {
    var id = (string?)representation.Attribute("id") ?? string.Empty;
    var mimeType = _Inherited(representation, set, "mimeType");
    var codecs = _Inherited(representation, set, "codecs");
    var contentType = (string?)set.Attribute("contentType")
                      ?? mimeType?.Split('/')[0]
                      ?? (codecs != null && (codecs.StartsWith("mp4a", StringComparison.Ordinal) || codecs.StartsWith("ac-3", StringComparison.Ordinal) || codecs.StartsWith("ec-3", StringComparison.Ordinal) || codecs.StartsWith("opus", StringComparison.Ordinal) || codecs.StartsWith("vorbis", StringComparison.Ordinal)) ? "audio" : "video");
    if (contentType == "application" && mimeType != null && (mimeType.Contains("ttml") || mimeType.Contains("vtt")))
      contentType = "text";

    var bandwidth = long.TryParse((string?)representation.Attribute("bandwidth"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) ? b : 0;
    var protection = set.Elements(_Mpd + "ContentProtection").Concat(representation.Elements(_Mpd + "ContentProtection"))
      .Select(static e => new DashContentProtection(
        (string?)e.Attribute("schemeIdUri") ?? string.Empty,
        (string?)e.Attribute("value"),
        e.Attributes().FirstOrDefault(static a => a.Name.LocalName == "default_KID")?.Value))
      .ToList();

    var substitutions = new Dictionary<string, string>(StringComparer.Ordinal) {
      ["RepresentationID"] = id,
      ["Bandwidth"] = bandwidth.ToString(CultureInfo.InvariantCulture),
    };

    // Segment information, nearest level first.
    var levels = new[] { representation, set, period };
    var template = _Merge(levels, "SegmentTemplate");
    var list = _Merge(levels, "SegmentList");
    var segmentBase = _Merge(levels, "SegmentBase");

    string addressing;
    DashSegment? init = null, index = null;
    List<DashSegment> segments;
    long timescale = 1, offset = 0;

    if (template != null) {
      addressing = "SegmentTemplate";
      (init, segments, timescale, offset) = _FromTemplate(template, baseUrl, substitutions, periodDuration, id);
    } else if (list != null) {
      addressing = "SegmentList";
      (init, segments, timescale, offset) = _FromList(list, baseUrl);
    } else {
      var media = baseUrl ?? throw new InvalidDataException($"Representation '{id}' has neither segment information nor a BaseURL naming its media.");
      if (segmentBase != null) {
        addressing = "SegmentBase";
        var stated = _Long(segmentBase.Attributes, "timescale");
        offset = _Long(segmentBase.Attributes, "presentationTimeOffset") ?? 0;
        if (segmentBase.Initialization is { } initialization)
          init = _Ranged(media, initialization.Attribute("range")?.Value, initialization.Attribute("sourceURL")?.Value, baseUrl);
        if (segmentBase.Attributes.TryGetValue("indexRange", out var indexRange))
          index = _Ranged(media, indexRange, null, baseUrl);
        // The sidx counts in its own timescale; where the MPD states none, that one is the representation's.
        (segments, var indexed) = _Subsegments(media, init, index);
        timescale = stated ?? indexed ?? 1;
        if (stated is { } wanted && indexed is { } counted && wanted != counted)
          segments = segments.Select(s => s with {
            Time = s.Time * wanted / counted,
            Duration = s.Duration * wanted / counted,
          }).ToList();
      } else {
        addressing = "BaseURL";
        segments = [new(media, 0, null, null, null)];
      }
    }

    return new() {
      Id = id,
      PeriodIndex = periodIndex,
      ContentType = contentType,
      MimeType = mimeType,
      Codecs = codecs,
      Bandwidth = bandwidth,
      Width = _Int(_Inherited(representation, set, "width")),
      Height = _Int(_Inherited(representation, set, "height")),
      FrameRate = _Inherited(representation, set, "frameRate"),
      AudioSamplingRate = _Int(_Inherited(representation, set, "audioSamplingRate")),
      Language = (string?)set.Attribute("lang"),
      Addressing = addressing,
      Initialization = init,
      Index = index,
      Segments = segments,
      Timescale = timescale,
      PresentationTimeOffset = offset,
      ContentProtection = protection,
    };
  }

  /// <summary>Segment information merged across levels: the nearest level's attribute wins, and children come from the nearest level that has them.</summary>
  private sealed record SegmentInformation(Dictionary<string, string> Attributes, XElement? Initialization, XElement? Timeline, List<XElement> Urls);

  private static SegmentInformation? _Merge(XElement[] levels, string name) {
    SegmentInformation? result = null;
    for (var i = levels.Length - 1; i >= 0; --i) {
      var element = levels[i].Element(_Mpd + name);
      if (element == null)
        continue;

      result ??= new(new(StringComparer.Ordinal), null, null, []);
      foreach (var attribute in element.Attributes())
        result.Attributes[attribute.Name.LocalName] = attribute.Value;

      var initialization = element.Element(_Mpd + "Initialization") ?? element.Element(_Mpd + "RepresentationIndex");
      var timeline = element.Element(_Mpd + "SegmentTimeline");
      var urls = element.Elements(_Mpd + "SegmentURL").ToList();
      result = result with {
        Initialization = element.Element(_Mpd + "Initialization") ?? result.Initialization,
        Timeline = timeline ?? result.Timeline,
        Urls = urls.Count != 0 ? urls : result.Urls,
      };
      _ = initialization;
    }

    return result;
  }

  private static (DashSegment? Init, List<DashSegment> Segments, long Timescale, long Offset) _FromTemplate(
    SegmentInformation template, string? baseUrl, Dictionary<string, string> substitutions, double? periodDuration, string id) {
    var timescale = _Long(template.Attributes, "timescale") ?? 1;
    var offset = _Long(template.Attributes, "presentationTimeOffset") ?? 0;
    var startNumber = _Long(template.Attributes, "startNumber") ?? 1;

    DashSegment? init = null;
    if (template.Attributes.TryGetValue("initialization", out var initTemplate))
      init = new(ManifestResources.Resolve(_Substitute(initTemplate, substitutions, null, null), baseUrl), 0, null, null, null);
    else if (template.Initialization is { } element && element.Attribute("sourceURL")?.Value is { } source)
      init = _Ranged(ManifestResources.Resolve(source, baseUrl), element.Attribute("range")?.Value, null, baseUrl);

    if (!template.Attributes.TryGetValue("media", out var mediaTemplate))
      throw new InvalidDataException($"Representation '{id}' has a SegmentTemplate with no @media.");

    var segments = new List<DashSegment>();
    if (template.Timeline is { } timeline) {
      var number = startNumber;
      var time = 0L;
      var entries = timeline.Elements(_Mpd + "S").ToList();
      var periodEnd = periodDuration is { } pd ? offset + (long)Math.Round(pd * timescale) : (long?)null;
      for (var e = 0; e < entries.Count; ++e) {
        var entry = entries[e];
        if (_Long(entry, "t") is { } t)
          time = t;
        var duration = _Long(entry, "d") ?? throw new InvalidDataException($"Representation '{id}' has a SegmentTimeline S without @d.");
        if (duration <= 0)
          throw new InvalidDataException($"Representation '{id}' has a SegmentTimeline S with @d={duration}.");
        var repeat = _Long(entry, "r") ?? 0;
        if (repeat < 0) {
          var end = e + 1 < entries.Count && _Long(entries[e + 1], "t") is { } next ? next : periodEnd;
          if (end == null)
            throw new InvalidDataException($"Representation '{id}' repeats a SegmentTimeline S to the end of a period of unknown length.");
          repeat = Math.Max(0, (end.Value - time + duration - 1) / duration - 1);
        }

        if (repeat > 1_000_000)
          throw new InvalidDataException($"Representation '{id}' repeats a SegmentTimeline S {repeat} times.");

        for (var r = 0L; r <= repeat; ++r) {
          segments.Add(new(ManifestResources.Resolve(_Substitute(mediaTemplate, substitutions, number, time), baseUrl), 0, null, time, duration));
          ++number;
          time += duration;
        }
      }
    } else {
      var duration = _Long(template.Attributes, "duration");
      if (duration is not > 0)
        throw new InvalidDataException($"Representation '{id}' has a SegmentTemplate with neither a SegmentTimeline nor a positive @duration.");

      long? count = null;
      if (periodDuration is { } pd)
        count = (long)Math.Ceiling(pd * timescale / duration.Value - 1e-9);
      if (_Long(template.Attributes, "endNumber") is { } endNumber)
        count = endNumber - startNumber + 1;
      if (count is > 1_000_000)
        throw new InvalidDataException($"Representation '{id}' would have {count} segments.");

      for (var n = 0L; count == null || n < count; ++n) {
        var uri = ManifestResources.Resolve(_Substitute(mediaTemplate, substitutions, startNumber + n, n * duration.Value), baseUrl);
        // No length is stated anywhere: a local presentation's segments are counted by which exist.
        if (count == null && !ManifestResources.Exists(uri))
          break;
        segments.Add(new(uri, 0, null, offset + n * duration.Value, duration.Value));
        if (count == null && n > 1_000_000)
          break;
      }
    }

    return (init, segments, timescale, offset);
  }

  private static (DashSegment? Init, List<DashSegment> Segments, long Timescale, long Offset) _FromList(SegmentInformation list, string? baseUrl) {
    var timescale = _Long(list.Attributes, "timescale") ?? 1;
    var offset = _Long(list.Attributes, "presentationTimeOffset") ?? 0;
    var duration = _Long(list.Attributes, "duration");

    DashSegment? init = null;
    if (list.Initialization is { } element) {
      var source = element.Attribute("sourceURL")?.Value;
      var target = source != null ? ManifestResources.Resolve(source, baseUrl) : baseUrl ?? throw new InvalidDataException("A SegmentList Initialization names no source and no BaseURL is in force.");
      init = _Ranged(target, element.Attribute("range")?.Value, null, baseUrl);
    }

    var segments = new List<DashSegment>();
    var time = offset;
    foreach (var url in list.Urls) {
      var media = url.Attribute("media")?.Value;
      var target = media != null ? ManifestResources.Resolve(media, baseUrl) : baseUrl ?? throw new InvalidDataException("A SegmentURL names no media and no BaseURL is in force.");
      var ranged = _Ranged(target, url.Attribute("mediaRange")?.Value, null, baseUrl);
      segments.Add(ranged with { Time = duration != null ? time : null, Duration = duration });
      time += duration ?? 0;
    }

    return (init, segments, timescale, offset);
  }

  /// <summary>The subsegments a <c>sidx</c> lists, or the whole resource after the initialisation range where there is none.</summary>
  private static (List<DashSegment> Segments, long? Timescale) _Subsegments(string media, DashSegment? init, DashSegment? index) {
    if (index != null) {
      var sidx = ManifestResources.Fetch(index.Uri, index.Offset, index.Length);
      if (sidx.Length >= 8 && sidx.AsSpan(4, 4).SequenceEqual("sidx"u8)) {
        var references = FileFormat.Mp4.Mp4SegmentIndex.Parse(sidx, index.Offset);
        if (references.Count != 0)
          return (references.Select(r => new DashSegment(media, r.Offset, r.Size, r.Time, r.Duration)).ToList(), references[0].Timescale);
      }
    }

    // No sidx (or a WebM Cues index, which addresses clusters and not byte-ranged subsegments): the
    // media is everything after the initialisation range.
    var start = init is { } i && i.Uri == media ? i.Offset + (i.Length ?? 0) : 0;
    return ([new(media, start, null, null, null)], null);
  }

  private static DashSegment _Ranged(string uri, string? range, string? sourceUrl, string? baseUrl) {
    var target = sourceUrl != null ? ManifestResources.Resolve(sourceUrl, baseUrl) : uri;
    if (string.IsNullOrWhiteSpace(range))
      return new(target, 0, null, null, null);

    var dash = range.IndexOf('-');
    if (dash < 0
        || !long.TryParse(range[..dash], NumberStyles.Integer, CultureInfo.InvariantCulture, out var first)
        || !long.TryParse(range[(dash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var last)
        || first < 0 || last < first)
      throw new InvalidDataException($"Byte range '{range}' is not 'first-last'.");

    return new(target, first, last - first + 1, null, null);
  }

  /// <summary>Substitutes the template identifiers of ISO/IEC 23009-1 §5.3.9.4.4, with their <c>%0Nd</c> widths.</summary>
  internal static string _Substitute(string template, Dictionary<string, string> values, long? number, long? time) {
    var result = new StringBuilder(template.Length + 16);
    var at = 0;
    while (at < template.Length) {
      var open = template.IndexOf('$', at);
      if (open < 0) {
        result.Append(template, at, template.Length - at);
        break;
      }

      result.Append(template, at, open - at);
      var close = template.IndexOf('$', open + 1);
      if (close < 0)
        throw new InvalidDataException($"Template '{template}' has an unclosed '$'.");

      var token = template[(open + 1)..close];
      at = close + 1;
      if (token.Length == 0) {
        result.Append('$');
        continue;
      }

      var percent = token.IndexOf('%');
      var name = percent < 0 ? token : token[..percent];
      var format = percent < 0 ? null : token[percent..];
      string? value = name switch {
        "Number" => number?.ToString(CultureInfo.InvariantCulture),
        "Time" => time?.ToString(CultureInfo.InvariantCulture),
        _ => values.GetValueOrDefault(name),
      };
      if (value == null)
        throw new InvalidDataException($"Template '{template}' uses ${name}$, which has no value here.");

      if (format != null && format.Length >= 3 && format[^1] is 'd' or 'i' or 'u' && format[1] == '0'
          && int.TryParse(format[2..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var width))
        value = value.PadLeft(width, '0');

      result.Append(value);
    }

    return result.ToString();
  }

  private static string? _BaseUrl(XElement element, string? parent) {
    var child = element.Element(_Mpd + "BaseURL");
    if (child == null)
      return parent;

    var text = child.Value.Trim();
    return text.Length == 0 ? parent : ManifestResources.Resolve(text, parent);
  }

  private static string? _Inherited(XElement representation, XElement set, string name)
    => (string?)representation.Attribute(name) ?? (string?)set.Attribute(name);

  private static int _Int(string? text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

  private static long? _Long(XElement element, string name)
    => long.TryParse((string?)element.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

  private static long? _Long(Dictionary<string, string> attributes, string name)
    => attributes.TryGetValue(name, out var text) && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

  /// <summary>An <c>xs:duration</c> in seconds.</summary>
  internal static double? _Seconds(string? text) {
    if (string.IsNullOrWhiteSpace(text))
      return null;

    try {
      return XmlConvert.ToTimeSpan(text.Trim()).TotalSeconds;
    } catch (FormatException) {
      // Fractional seconds beyond what TimeSpan holds, or years and months: read the parts by hand.
      return _SecondsByHand(text.Trim());
    } catch (OverflowException) {
      return _SecondsByHand(text.Trim());
    }
  }

  private static double? _SecondsByHand(string text) {
    if (!text.StartsWith('P'))
      return null;

    double total = 0, number = 0;
    var inTime = false;
    var start = 1;
    for (var i = 1; i < text.Length; ++i) {
      var c = text[i];
      if (c == 'T') {
        inTime = true;
        start = i + 1;
        continue;
      }

      if (char.IsDigit(c) || c == '.')
        continue;

      if (!double.TryParse(text[start..i], NumberStyles.Float, CultureInfo.InvariantCulture, out number))
        return null;
      total += c switch {
        'Y' => number * 365.25 * 86400,
        'M' when !inTime => number * 30.4375 * 86400,
        'W' => number * 7 * 86400,
        'D' => number * 86400,
        'H' => number * 3600,
        'M' => number * 60,
        'S' => number,
        _ => 0,
      };
      start = i + 1;
    }

    return total;
  }
}
