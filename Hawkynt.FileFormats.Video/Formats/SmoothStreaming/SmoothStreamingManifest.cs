using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using FileFormat.Core;

namespace FileFormat.SmoothStreaming;

/// <summary>One <c>StreamIndex</c> of a Smooth Streaming client manifest: one stream of the film, cut
/// into fragments ("chunks"), with one <c>QualityLevel</c> per rendition.</summary>
/// <remarks>
/// The element carries the fragment timeline — the <c>c</c> children, expanded — and the addressing
/// pattern its fragment files are found through. MS-SSTR §2.2.4.
/// </remarks>
public sealed record SmoothStreamingStreamIndex {

  internal const string Element = "StreamIndex";

  /// <summary>The stream's kind: <c>video</c>, <c>audio</c> or <c>text</c>.</summary>
  public required string Type { get; init; }

  /// <summary>The stream's name, where the manifest states one.</summary>
  public string? Name { get; init; }

  /// <summary>The stream's language, where the manifest states one.</summary>
  public string? Language { get; init; }

  /// <summary>The time scale the <c>c</c> elements' times count in; the manifest's when it states none.</summary>
  public long TimeScale { get; init; } = SmoothStreamingManifest.DefaultTimeScale;

  /// <summary>The largest picture width and height the quality levels of this stream reach.</summary>
  public int MaxWidth { get; init; }

  public int MaxHeight { get; init; }

  public int DisplayWidth { get; init; }

  public int DisplayHeight { get; init; }

  /// <summary>The addressing pattern of the fragment files, with its <c>{bitrate}</c> and
  /// <c>{start time}</c> placeholders intact.</summary>
  public required string Url { get; init; }

  /// <summary>The fragment timeline, with every <c>c</c> element expanded to its own entry.</summary>
  public IReadOnlyList<SmoothStreamingChunk> Chunks { get; init; } = [];

  /// <summary>The renditions of this stream, in index order.</summary>
  public IReadOnlyList<SmoothStreamingQualityLevel> QualityLevels { get; init; } = [];

  /// <summary>Whether the stream's manifest output carries sample data inline (the <c>f</c> elements).</summary>
  public bool ManifestOutput { get; init; }

  /// <summary>The fragment timeline as whole numbers: the start time and duration of every fragment,
  /// in the stream's time scale, with <c>r</c> repeats expanded.</summary>
  internal IReadOnlyList<(long Start, long Duration)> Times =>
    [.. this.Chunks.Select(static c => (c.Start, c.Duration))];
}

/// <summary>One <c>QualityLevel</c> (a rendition) of a stream: one track's codec configuration and
/// bitrate.</summary>
/// <remarks>MS-SSTR §2.2.4.2. The attributes a stream index's type demands differ: video states its
/// picture size and codec private data, audio its sampling rate, channels, bits per sample, packet
/// size and audio tag.</remarks>
public sealed record SmoothStreamingQualityLevel {

  internal const string Element = "QualityLevel";

  /// <summary>The rendition's index within its stream index; zero-based and dense in what is written.</summary>
  public required int Index { get; init; }

  /// <summary>The rendition's average bitrate in bits per second.</summary>
  public required long Bitrate { get; init; }

  /// <summary>The codec's four-character code: <c>H264</c>, <c>WVC1</c>, <c>AACL</c>, <c>WMAP</c>, <c>MP3</c>, <c>PCM</c>…</summary>
  public required string FourCC { get; init; }

  /// <summary>The codec's out-of-band configuration, hex coded as the manifest states it: an
  /// Annex B parameter set pair for <c>H264</c>, whatever the codec needs for the rest.</summary>
  public byte[] CodecPrivateData { get; init; } = [];

  public int MaxWidth { get; init; }

  public int MaxHeight { get; init; }

  public long SamplingRate { get; init; }

  public int Channels { get; init; }

  public int BitsPerSample { get; init; }

  public int PacketSize { get; init; }

  /// <summary>The wave-format tag of an audio rendition: 1 PCM, 85 MP3, 353 WMA, 255 AAC, 65534
  /// extensible. MS-SSTR §2.2.4.2.</summary>
  public int AudioTag { get; init; } = -1;
}

/// <summary>One expanded <c>c</c> element: one fragment of one quality level's timeline.</summary>
/// <remarks>
/// MS-SSTR §2.2.4.3 codes a fragment either by its start time and the next fragment's start, or by
/// its duration and an implicit start; <c>r</c> repeats an identical fragment <c>r</c> times. What is
/// kept here is the expansion: the fragment's number, its start and duration in the stream's time
/// scale, and the sample data where the manifest carries it inline.
/// </remarks>
public sealed record SmoothStreamingChunk {

  internal const string Element = "c";

  /// <summary>The fragment's number within its stream index; zero-based.</summary>
  public required int Number { get; init; }

  /// <summary>The fragment's start time in the stream's time scale.</summary>
  public required long Start { get; init; }

  /// <summary>The fragment's duration in the stream's time scale.</summary>
  public required long Duration { get; init; }

  /// <summary>Whether the manifest stated the start time explicitly (start-time coding) or it was
  /// counted up from the durations (duration coding).</summary>
  public bool StartTimeStated { get; init; }

  /// <summary>The repeat count the <c>c</c> element carried; one where it carried none.</summary>
  public int Repeat { get; init; } = 1;

  /// <summary>The fragment's sample data, where the stream states <c>ManifestOutput</c> and the
  /// fragment carries an <c>f</c> element: track index to bytes.</summary>
  public IReadOnlyDictionary<int, byte[]>? Samples { get; init; }
}

/// <summary>One <c>ProtectionHeader</c> of the manifest's <c>Protection</c> element: a DRM system's
/// header, base64 coded. MS-SSTR §2.2.6.</summary>
/// <param name="SystemId">The DRM system's GUID, braces and all as the manifest states them.</param>
/// <param name="Data">The header's bytes.</param>
public sealed record SmoothStreamingProtectionHeader(string SystemId, byte[] Data);

/// <summary>A Microsoft Smooth Streaming client manifest (MS-SSTR): the <c>SmoothStreamingMedia</c>
/// document that describes a film as a timeline of fragments per stream, with the fragment files
/// addressed through URL patterns.</summary>
/// <remarks>
/// The parse keeps what the document states and expands what it codes: <c>c</c> elements into whole
/// fragment times, <c>CodecPrivateData</c> from hex, the <c>Url</c> pattern's placeholders left intact
/// for the reader to fill per fragment. The server manifest (a SMIL document) is a different document
/// and is not this; a manifest whose root is not <c>SmoothStreamingMedia</c> is refused.
/// </remarks>
public sealed class SmoothStreamingManifest {

  /// <summary>The element name the client manifest's root carries.</summary>
  internal const string Root = "SmoothStreamingMedia";

  /// <summary>The time scale MS-SSTR counts fragments in when nothing else is stated: 10 million
  /// ticks per second. §2.2.4.</summary>
  public const long DefaultTimeScale = 10_000_000;

  /// <summary>The manifest's major version; 2 is the only one MS-SSTR defines.</summary>
  public int MajorVersion { get; init; } = 2;

  /// <summary>The manifest's minor version; 2 is what permits <c>c</c> elements to repeat.</summary>
  public int MinorVersion { get; init; }

  /// <summary>The presentation's duration in the manifest's time scale.</summary>
  public long Duration { get; init; }

  /// <summary>The manifest's time scale; 10 million when it states none.</summary>
  public long TimeScale { get; init; } = DefaultTimeScale;

  /// <summary>Whether the manifest describes a live presentation.</summary>
  public bool IsLive { get; init; }

  /// <summary>The live presentation's DVR window length in ticks, where stated.</summary>
  public long? DvrWindowLength { get; init; }

  /// <summary>The live presentation's lookahead fragment count, where stated.</summary>
  public int? LookaheadCount { get; init; }

  /// <summary>The stream indices, in document order.</summary>
  public IReadOnlyList<SmoothStreamingStreamIndex> StreamIndices { get; init; } = [];

  /// <summary>The protection headers of the manifest's <c>Protection</c> element, where it has one.</summary>
  public IReadOnlyList<SmoothStreamingProtectionHeader> ProtectionHeaders { get; init; } = [];

  /// <summary>Whether the manifest states any content protection at all.</summary>
  public bool IsEncrypted => this.ProtectionHeaders.Count != 0;

  /// <summary>The duration in seconds, or <c>null</c> where the manifest states none it can use.</summary>
  public double? Seconds => this.TimeScale > 0 && this.Duration > 0 ? (double)this.Duration / this.TimeScale : null;

  /// <summary>Whether the given bytes open as a Smooth Streaming client manifest: an XML document
  /// whose root is <c>SmoothStreamingMedia</c>.</summary>
  /// <remarks>
  /// The check is the root element's name and nothing else — the same test FFmpeg's muxer's output
  /// passes and any other XML document fails. A SMIL server manifest has a different root and is
  /// refused by the parse rather than mistaken for one of these.
  /// </remarks>
  public static bool LooksLikeManifest(ReadOnlySpan<byte> data) {
    var head = Encoding.UTF8.GetString(data[..Math.Min(data.Length, 4096)]);
    var root = head.IndexOf('<' + Root, StringComparison.Ordinal);
    if (root < 0)
      root = head.IndexOf("<" + Root, StringComparison.Ordinal);

    return root >= 0 && head.AsSpan(0, root).Trim().ToString() is var before
           && (before.Length == 0 || before.StartsWith('<') || before.StartsWith('﻿'));
  }

  /// <summary>Parses a client manifest whose relative references resolve against <paramref name="location"/>.</summary>
  /// <param name="text">The manifest.</param>
  /// <param name="location">Its absolute URI, or <c>null</c> when only absolute references can be followed.</param>
  public static SmoothStreamingManifest Parse(string text, string? location) {
    ArgumentNullException.ThrowIfNull(text);

    XDocument document;
    try {
      document = XDocument.Parse(text, LoadOptions.None);
    } catch (XmlException e) {
      throw new InvalidDataException("The Smooth Streaming manifest is not well-formed XML.", e);
    }

    var root = document.Root;
    if (root == null || root.Name.LocalName != Root)
      throw new InvalidDataException(
        $"The document's root is '{root?.Name.LocalName ?? "nothing"}', where a Smooth Streaming client manifest is '<{Root}>'. "
        + "A server manifest (SMIL) is a different document and is not read here.");

    var major = _Int(root, "MajorVersion", 2);
    var minor = _Int(root, "MinorVersion", 0);
    if (major != 2)
      throw new NotSupportedException($"Smooth Streaming manifest major version {major} is not supported; MS-SSTR defines version 2.");

    var manifest = new SmoothStreamingManifest {
      MajorVersion = major,
      MinorVersion = minor,
      Duration = _Long(root, "Duration", 0),
      TimeScale = _Long(root, "TimeScale", DefaultTimeScale),
      IsLive = _Bool(root, "IsLive", false),
      DvrWindowLength = _NullableLong(root, "DVRWindowLength"),
      LookaheadCount = _NullableInt(root, "LookaheadCount"),
    };

    var indices = new List<SmoothStreamingStreamIndex>();
    var protections = new List<SmoothStreamingProtectionHeader>();
    foreach (var element in root.Elements()) {
      switch (element.Name.LocalName) {
        case SmoothStreamingStreamIndex.Element:
          indices.Add(_StreamIndex(element, manifest.TimeScale, minor));
          break;
        case "Protection":
          foreach (var header in element.Elements()) {
            if (header.Name.LocalName != "ProtectionHeader")
              continue;

            var systemId = header.Attribute("SystemID")?.Value ?? "";
            var data = _Base64(header.Value);
            protections.Add(new SmoothStreamingProtectionHeader(systemId, data));
          }

          break;
      }
    }

    if (indices.Count == 0)
      throw new InvalidDataException("The Smooth Streaming manifest states no StreamIndex.");

    return new SmoothStreamingManifest {
      MajorVersion = manifest.MajorVersion,
      MinorVersion = manifest.MinorVersion,
      Duration = manifest.Duration,
      TimeScale = manifest.TimeScale,
      IsLive = manifest.IsLive,
      DvrWindowLength = manifest.DvrWindowLength,
      LookaheadCount = manifest.LookaheadCount,
      StreamIndices = indices,
      ProtectionHeaders = protections,
    };
  }

  private static SmoothStreamingStreamIndex _StreamIndex(XElement element, long manifestTimeScale, int minorVersion) {
    var type = element.Attribute("Type")?.Value ?? throw new InvalidDataException("A StreamIndex states no Type.");
    var url = element.Attribute("Url")?.Value ?? throw new InvalidDataException($"The {type} StreamIndex states no Url.");
    var timeScale = _Long(element, "TimeScale", manifestTimeScale);

    var levels = new List<SmoothStreamingQualityLevel>();
    foreach (var level in element.Elements(SmoothStreamingQualityLevel.Element)) {
      var fourCC = level.Attribute("FourCC")?.Value ?? throw new InvalidDataException($"A {type} QualityLevel states no FourCC.");
      levels.Add(new SmoothStreamingQualityLevel {
        Index = _Int(level, "Index", levels.Count),
        Bitrate = _Long(level, "Bitrate", 0),
        FourCC = fourCC,
        CodecPrivateData = _Hex(level.Attribute("CodecPrivateData")?.Value),
        MaxWidth = _Int(level, "MaxWidth", 0),
        MaxHeight = _Int(level, "MaxHeight", 0),
        SamplingRate = _Long(level, "SamplingRate", 0),
        Channels = _Int(level, "Channels", 0),
        BitsPerSample = _Int(level, "BitsPerSample", 0),
        PacketSize = _Int(level, "PacketSize", 0),
        AudioTag = level.Attribute("AudioTag") is { } tag ? _Int(level, "AudioTag", -1) : -1,
      });
    }

    // The fragment timeline: every c element, expanded. Start-time coding states a start and lets the
    // duration be the gap to the next fragment; duration coding states a duration and lets the start
    // be counted up from zero. r repeats an identical fragment. MS-SSTR §2.2.4.3.
    var chunks = new List<SmoothStreamingChunk>();
    var counted = 0L;
    var lastEnd = 0L;
    foreach (var c in element.Elements(SmoothStreamingChunk.Element)) {
      var stated = _NullableLong(c, "t");
      var duration = _Long(c, "d", 0);
      var number = _Int(c, "n", chunks.Count);
      var repeat = _Int(c, "r", 1);
      if (repeat < 1)
        throw new InvalidDataException($"A c element at number {number} repeats {repeat} times; r counts from one.");
      if (repeat > 1 && minorVersion < 2)
        throw new NotSupportedException($"A c element repeats {repeat} times, but minor version {minorVersion} does not permit repeats (MS-SSTR requires minor version 2 for r).");

      // Start-time coding states a start and lets the duration be the gap to the next fragment;
      // duration coding states a duration and lets the start be counted up from zero. With neither
      // t nor d the fragment has no stated length and the parse refuses it below.
      var start = stated ?? counted;
      if (duration == 0 && stated == null)
        throw new InvalidDataException($"The c element at number {number} states neither a start time (t) nor a duration (d).");

      var samples = _Samples(c);
      for (var r = 0; r < repeat; ++r) {
        chunks.Add(new SmoothStreamingChunk {
          Number = number,
          Start = start,
          Duration = duration,
          StartTimeStated = stated != null,
          Repeat = 1,
          Samples = samples,
        });
        counted = start + duration;
        lastEnd = counted;
        start = counted;
      }
    }

    // Start-coded fragments — a t and no d — take their duration from the gap to the next fragment's
    // start, and the last one's from where the counted timeline ends.
    for (var i = 0; i < chunks.Count; ++i) {
      if (chunks[i].Duration != 0)
        continue;

      var end = i + 1 < chunks.Count ? chunks[i + 1].Start : lastEnd;
      chunks[i] = chunks[i] with { Duration = Math.Max(0, end - chunks[i].Start) };
    }

    return new SmoothStreamingStreamIndex {
      Type = type,
      Name = element.Attribute("Name")?.Value,
      Language = element.Attribute("Language")?.Value,
      TimeScale = timeScale,
      MaxWidth = _Int(element, "MaxWidth", 0),
      MaxHeight = _Int(element, "MaxHeight", 0),
      DisplayWidth = _Int(element, "DisplayWidth", 0),
      DisplayHeight = _Int(element, "DisplayHeight", 0),
      Url = url,
      Chunks = chunks,
      QualityLevels = levels,
      ManifestOutput = _Bool(element, "ManifestOutput", false),
    };
  }

  private static IReadOnlyDictionary<int, byte[]>? _Samples(XElement c) {
    XElement? f = null;
    foreach (var child in c.Elements()) {
      if (child.Name.LocalName == "f") {
        f = child;
        break;
      }
    }

    if (f == null)
      return null;

    var track = _Int(f, "i", 0);
    return new Dictionary<int, byte[]> { [track] = _Base64(f.Value) };
  }

  // ------------------------------------------------------------------------------------------
  // Attribute readers
  // ------------------------------------------------------------------------------------------

  private static int _Int(XElement element, string name, int fallback)
    => element.Attribute(name) is { } attribute && int.TryParse(attribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
      ? value
      : fallback;

  private static int? _NullableInt(XElement element, string name)
    => element.Attribute(name) is { } attribute && int.TryParse(attribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
      ? value
      : null;

  private static long _Long(XElement element, string name, long fallback)
    => element.Attribute(name) is { } attribute && long.TryParse(attribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
      ? value
      : fallback;

  private static long? _NullableLong(XElement element, string name)
    => element.Attribute(name) is { } attribute && long.TryParse(attribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
      ? value
      : null;

  private static bool _Bool(XElement element, string name, bool fallback)
    => element.Attribute(name) is { } attribute && bool.TryParse(attribute.Value, out var value)
      ? value
      : fallback;

  private static byte[] _Hex(string? value) {
    if (string.IsNullOrEmpty(value))
      return [];

    value = value.Trim();
    if (value.Length % 2 != 0)
      throw new InvalidDataException($"A codec private data field of {value.Length} hex characters is not a whole number of bytes.");

    var result = new byte[value.Length / 2];
    for (var i = 0; i < result.Length; ++i)
      result[i] = byte.Parse(value.AsSpan(2 * i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    return result;
  }

  private static byte[] _Base64(string value) {
    value = value.Trim();
    if (value.Length == 0)
      return [];

    try {
      return Convert.FromBase64String(value);
    } catch (FormatException e) {
      throw new InvalidDataException("A manifest field stated as base64 is not.", e);
    }
  }
}