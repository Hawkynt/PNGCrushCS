using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using FileFormat.Core;
using FileFormat.Flv;
using FileFormat.Mp4;
using Hawkynt.FileFormats.Video;
using static Hawkynt.FileFormats.Video.ContainerWriterTools;

namespace FileFormat.Hds;

/// <summary>Adobe HTTP Dynamic Streaming manifest or FLV-tag F4F fragment.</summary>
[FormatDetectionPriority(55)]
[FormatMimeType("application/f4m", "video/f4f")]
public sealed class HdsContainer : IVideoContainerReader<HdsContainer> {
  private const string _NAMESPACE = "http://ns.adobe.com/f4m/";
  private sealed record _FragmentLocation(double Seconds, int Offset, bool AudioOnly = false);
  private readonly record struct _GlobalAccess(double Seconds, uint Segment, uint Fragment, ulong AfraOffset, ulong SampleOffset);
  private readonly record struct _MediaRange(int AfraOffset, int PayloadOffset, int Length, int OutputOffset);
  private sealed record _Rendition(FlvContainer? Flv, IReadOnlyList<_FragmentLocation> Fragments, TimeSpan? Duration, Mp4Container? Mp4 = null) {
    internal IReadOnlyList<MediaStreamInfo> Streams => this.Flv is { } flv ? FlvContainer.Streams(flv) : Mp4Container.Streams(this.Mp4!);
    internal VideoMetadata Metadata => this.Flv is { } flv ? FlvContainer.Metadata(flv) : Mp4Container.Metadata(this.Mp4!);
    internal IEnumerable<CodedPacket> Packets() => this.Flv is { } flv ? FlvContainer.ReadPackets(flv) : Mp4Container.ReadPackets(this.Mp4!);
  }

  /// <summary>Per-call reading context: the optional content key and the live-session state.</summary>
  internal sealed class _Context {
    /// <summary>The content key for a DRM additional header (null when the presentation names none); null reads filtered tags as opaque packets.</summary>
    internal Func<HdsDrmHeader?, byte[]>? Keys;
    internal HdsLiveSession? Live;
    internal readonly List<HdsDrmHeader> Headers = [];
  }

  private readonly Lazy<(MediaStreamInfo[] Streams, List<_Rendition> Renditions, VideoMetadata Metadata)> _opened;

  private readonly _Context _context;

  private HdsContainer(byte[] data, string? location, _Context? context = null) {
    this._context = context ?? new();
    this._opened = new(() => _Open(data, location, this._context));
  }

  internal static HdsContainer _ForLive(byte[] data, string location, HdsLiveSession live) => new(data, location, new() { Live = live });

  /// <summary>Whether the presentation turned out to contain any media for a live poll.</summary>
  internal bool _HasMedia => this._opened.Value.Renditions.Count != 0;

  public static string PrimaryExtension => ".f4m";
  public static string[] FileExtensions => [".f4m", ".f4f"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length >= 8) {
      var type = header.Slice(4, 4);
      if (type.SequenceEqual("afra"u8) || type.SequenceEqual("abst"u8))
        return true;
      // mdat alone is also an ISO media box. Require at least one complete, unfiltered FLV
      // tag with a matching trailing size. The registry supplies only the first 4096 bytes.
      if (type.SequenceEqual("mdat"u8))
        return _MatchesMediaPrefix(header) ? true : null;
    }

    var prefix = header[..Math.Min(header.Length, 4096)];
    var sample = Encoding.UTF8.GetString(prefix);
    if (!sample.Contains(_NAMESPACE, StringComparison.Ordinal))
      return null;
    try {
      using var reader = XmlReader.Create(new StringReader(sample), _XmlSettings());
      reader.MoveToContent();
      return reader.LocalName == "manifest" && _IsNamespace(reader.NamespaceURI) ? true : null;
    } catch (XmlException) {
      return null;
    }
  }

  public static HdsContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static HdsContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data, null);
  }

  public static HdsContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return new(File.ReadAllBytes(file.FullName), ManifestResources.BaseOf(file));
  }

  /// <summary>
  /// Opens an Adobe Access protected presentation with its AES-128 content key. Filtered FLV tags
  /// (Adobe FLV 10.1 Annex F, filters <c>Encryption</c> and <c>SE</c>) are decrypted while the
  /// fragments are read; obtaining the key from a Flash Access licence server is the caller's matter.
  /// </summary>
  public static HdsContainer FromFile(FileInfo file, ReadOnlySpan<byte> contentKey) {
    ArgumentNullException.ThrowIfNull(file);
    var key = _CheckKey(contentKey);
    return new(File.ReadAllBytes(file.FullName), ManifestResources.BaseOf(file), new() { Keys = _ => key });
  }

  /// <summary>
  /// Opens a presentation that uses license rotation (F4M 3.0 §10, §11.8, §11.9): each
  /// <c>drmAdditionalHeader</c> a rendition refers to stands for one licence and its AES-128 content
  /// key. <paramref name="contentKeys"/> returns the key for a header, or for <see langword="null"/>
  /// when a fragment is read that no header covers; a filtered tag is decrypted with the key of the
  /// header whose <c>startTimestamp</c> is the latest one not after the tag's timestamp.
  /// </summary>
  public static HdsContainer FromFile(FileInfo file, Func<HdsDrmHeader?, byte[]> contentKeys) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(contentKeys);
    return new(File.ReadAllBytes(file.FullName), ManifestResources.BaseOf(file), new() { Keys = header => _CheckKey(contentKeys(header)) });
  }

  /// <summary>
  /// The DRM additional headers (F4M 3.0 §11.8) the renditions refer to, in manifest order, each with
  /// its set and start time. Reading a protected presentation without keys keeps its filtered tags as
  /// opaque packets; these headers are what a Flash Access client would ask its licence server about.
  /// </summary>
  public static IReadOnlyList<HdsDrmHeader> DrmHeaders(HdsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    _ = container._opened.Value;
    return container._context.Headers;
  }

  /// <summary>Opens a protected standalone F4F fragment or self-contained manifest with its AES-128 content key.</summary>
  public static HdsContainer FromBytes(byte[] data, ReadOnlySpan<byte> contentKey) {
    ArgumentNullException.ThrowIfNull(data);
    var key = _CheckKey(contentKey);
    return new(data, null, new() { Keys = _ => key });
  }

  private static byte[] _CheckKey(byte[]? key) => key != null ? _CheckKey(key.AsSpan()) : throw new ArgumentNullException(nameof(key), "No Adobe Access content key for this DRM header.");

  private static byte[] _CheckKey(ReadOnlySpan<byte> key) => key.Length == HdsEncryption.KEY_LENGTH
    ? key.ToArray()
    : throw new ArgumentException("An Adobe Access content key is 16 bytes (AES-128).", nameof(key));

  public static byte[] ReadSelfContained(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    var bytes = File.ReadAllBytes(file.FullName);
    if (!_IsXml(bytes))
      return bytes;
    var root = _Manifest(bytes);
    var location = _Base(root, ManifestResources.BaseOf(file));
    root.Elements(root.Name.Namespace + "baseURL").Remove();
    foreach (var element in root.Descendants())
      if (element.Name.Namespace == root.Name.Namespace && element.Name.LocalName is "media" or "bootstrapInfo")
        foreach (var attr in element.Attributes().Where(a => a.Name.LocalName is "url" or "href"))
          attr.Value = ManifestResources.Resolve(attr.Value, location);
    return Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(HdsContainer container) => container._opened.Value.Streams;
  public static VideoMetadata Metadata(HdsContainer container) => container._opened.Value.Metadata;
  public static IEnumerable<CodedPacket> ReadPackets(HdsContainer container) => _Walk(container, null);

  /// <summary>Seek through the bootstrap fragment timeline, then locate the preceding video key frame in that rendition.</summary>
  public static IEnumerable<CodedPacket> ReadPacketsFrom(HdsContainer container, double seconds) {
    ArgumentNullException.ThrowIfNull(container);
    if (!double.IsFinite(seconds) || seconds < 0)
      throw new ArgumentOutOfRangeException(nameof(seconds));
    return _Walk(container, seconds);
  }

  private static IEnumerable<CodedPacket> _Walk(HdsContainer container, double? seconds) {
    ArgumentNullException.ThrowIfNull(container);
    var parts = new List<(int FirstStream, IReadOnlyList<MediaStreamInfo> Streams, Func<IEnumerable<CodedPacket>> Packets)>();
    var first = 0;
    foreach (var rendition in container._opened.Value.Renditions) {
      var streams = rendition.Streams;
      parts.Add((first, streams, () => seconds is { } time ? _Seek(rendition, time) : rendition.Packets()));
      first += streams.Count;
    }
    return StreamingMedia.Interleave(parts);
  }

  private static IEnumerable<CodedPacket> _Seek(_Rendition rendition, double seconds) {
    if (rendition.Flv is not { } flv)
      return _SeekWhole(rendition, seconds);
    return _SeekFlv(rendition, flv, seconds);
  }

  /// <summary>Seek in a progressive whole-file rendition: start at the last video key frame not after the target.</summary>
  private static IEnumerable<CodedPacket> _SeekWhole(_Rendition rendition, double seconds) {
    var streams = rendition.Streams;
    var packets = rendition.Packets().ToArray();
    var hasVideo = streams.Any(s => s.Kind == MediaStreamKind.Video);
    var start = 0;
    for (var i = 0; i < packets.Length; ++i) {
      var packet = packets[i];
      if (StreamingMedia._Seconds(packet, streams) > seconds)
        break;
      if (!hasVideo || packet.IsKeyFrame && streams[packet.StreamIndex].Kind == MediaStreamKind.Video)
        start = i;
    }
    return packets.Skip(start);
  }

  private static IEnumerable<CodedPacket> _SeekFlv(_Rendition rendition, FlvContainer flv, double seconds) {
    var streams = FlvContainer.Streams(flv);
    var hasVideo = streams.Any(s => s.Kind == MediaStreamKind.Video);
    IReadOnlyList<_FragmentLocation> locations = hasVideo
      ? rendition.Fragments.Where(location => !location.AudioOnly).ToArray()
      : rendition.Fragments;
    var fragment = 0;
    // afrt clocks are monotonic within ordinary recorded runs. A linear search also handles
    // timestamp discontinuities without assuming that all quality levels share a timeline.
    for (var i = 0; i < locations.Count; ++i)
      if (locations[i].Seconds <= seconds)
        fragment = i;

    if (!hasVideo) {
      foreach (var packet in FlvReader.Walk(flv, null, locations[fragment].Offset))
        if (StreamingMedia._Seconds(packet, streams) >= seconds)
          yield return packet;
      yield break;
    }

    var skip = 0;
    var found = false;
    for (; fragment >= 0; --fragment) {
      var index = 0;
      foreach (var packet in FlvReader.Walk(flv, null, locations[fragment].Offset)) {
        if (StreamingMedia._Seconds(packet, streams) > seconds)
          break;
        if (packet.IsKeyFrame && streams[packet.StreamIndex].Kind == MediaStreamKind.Video) {
          skip = index;
          found = true;
        }
        ++index;
      }
      if (found)
        break;
    }

    var offset = locations[Math.Max(0, fragment)].Offset;
    foreach (var packet in FlvReader.Walk(flv, null, offset).Skip(skip)) {
      if (!found && streams[packet.StreamIndex].Kind == MediaStreamKind.Video) {
        if (!packet.IsKeyFrame)
          continue;
        found = true;
      }
      yield return packet;
    }
  }

  /// <summary>Reconstruct an ordinary FLV file from the original tags of one or more F4F boxes.</summary>
  public static byte[] ReconstructFlv(ReadOnlySpan<byte> fragment) {
    using var output = new MemoryStream();
    _Header(output);
    _AppendFragment(output, fragment, null);
    return _FinishFlv(output);
  }

  /// <summary>Reconstruct an ordinary, unfiltered FLV from protected F4F boxes with their AES-128 content key.</summary>
  public static byte[] ReconstructFlv(ReadOnlySpan<byte> fragment, ReadOnlySpan<byte> contentKey) {
    using var output = new MemoryStream();
    _Header(output);
    var key = _CheckKey(contentKey);
    _AppendFragment(output, fragment, _ => key);
    return _FinishFlv(output);
  }

  private static (MediaStreamInfo[], List<_Rendition>, VideoMetadata) _Open(byte[] bytes, string? location, _Context context) {
    var renditions = new List<_Rendition>();
    if (_IsXml(bytes)) {
      _OpenManifest(bytes, location, 0, renditions, context);
      if (context.Live != null && renditions.Count == 0)
        return ([], renditions, new());
    } else {
      using var output = new MemoryStream();
      _Header(output);
      var locations = new List<_FragmentLocation> { new(0, 9) };
      var ranges = new List<_MediaRange>();
      var global = new List<_GlobalAccess>();
      var keys = context.Keys;
      _AppendFragment(output, bytes, keys == null ? null : _ => keys(null), locations, ranges, global);
      var flv = _FinishFlv(output);
      _ResolveGlobal(flv, global, locations, ranges, null);
      renditions.Add(new(FlvReader.FromHdsBytesWithOpaqueFilteredTags(flv), locations, null));
    }

    var streams = new List<MediaStreamInfo>();
    foreach (var rendition in renditions)
      foreach (var stream in rendition.Streams)
        streams.Add(StreamingMedia.Reindex(stream, streams.Count));

    if (streams.Count == 0)
      throw new InvalidDataException("HDS presentation contains no audio, video or data streams.");
    var first = renditions[0].Metadata;
    var metadata = new VideoMetadata {
      Title = first.Title,
      Artist = first.Artist,
      Album = first.Album,
      EncodedBy = first.EncodedBy,
      CreationTime = first.CreationTime,
      TextEntries = first.TextEntries,
      CoverArt = first.CoverArt,
      Duration = renditions.Select(r => r.Duration ?? r.Metadata.Duration).Max(),
      Streams = streams.Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec, s.Language, s.Name)).ToArray(),
    };
    return ([.. streams], renditions, metadata);
  }

  private static bool _IsXml(ReadOnlySpan<byte> bytes) {
    if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
      bytes = bytes[3..];
    foreach (var b in bytes) {
      if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        continue;
      return b == '<';
    }
    return false;
  }

  private static bool _IsNamespace(string ns) => ns == _NAMESPACE + "1.0" || ns == _NAMESPACE + "2.0" || ns == _NAMESPACE + "3.0";

  private static XmlReaderSettings _XmlSettings() => new() {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 16 * 1024 * 1024,
  };

  private static XElement _Manifest(byte[] bytes) {
    try {
      using var input = new MemoryStream(bytes, writable: false);
      using var reader = XmlReader.Create(input, _XmlSettings());
      var root = XDocument.Load(reader).Root;
      if (root == null || root.Name.LocalName != "manifest" || !_IsNamespace(root.Name.NamespaceName))
        throw new InvalidDataException("Expected an Adobe F4M manifest root.");
      return root;
    } catch (XmlException e) {
      throw new InvalidDataException("Malformed F4M XML.", e);
    }
  }

  private static string? _Base(XElement root, string? location) {
    var value = (string?)root.Element(root.Name.Namespace + "baseURL");
    return string.IsNullOrWhiteSpace(value) ? location : ManifestResources.Resolve(value.TrimEnd('/') + "/", location);
  }

  private static byte[] _Base64(string text, string field) {
    try {
      return Convert.FromBase64String(text);
    } catch (FormatException e) {
      throw new InvalidDataException($"Malformed F4M {field} base64.", e);
    }
  }

  private static void _OpenManifest(byte[] data, string? location, int depth, List<_Rendition> renditions, _Context context) {
    if (depth >= 8)
      throw new InvalidDataException("F4M nested manifest depth exceeded.");
    var root = _Manifest(data);
    var ns = root.Name.Namespace;
    var basis = _Base(root, location);
    var drm = _DrmHeaders(root, ns, basis);
    var progressive = (string?)root.Element(ns + "deliveryType") is "progressive";

    var media = root.Descendants(ns + "media").ToArray();
    if (media.Length == 0 || media.Length > 1024 || renditions.Count + media.Length > 1024)
      throw new InvalidDataException("F4M media rendition count is empty or too large.");
    var bootstraps = root.Elements(ns + "bootstrapInfo").ToArray();
    foreach (var item in media) {
      if ((string?)item.Attribute("href") is { } href) {
        var reference = ManifestResources.Resolve(href, basis);
        _OpenManifest(ManifestResources.Fetch(reference), reference, depth + 1, renditions, context);
        continue;
      }

      var url = (string?)item.Attribute("url") ?? throw new InvalidDataException("F4M media has no URL.");
      if (progressive) {
        // F4M 3.0 §11.7: progressive media names a whole FLV, F4V or MP4 file, not a fragment prefix.
        renditions.Add(_OpenProgressive(ManifestResources.Fetch(ManifestResources.Resolve(url, basis)), root, ns));
        continue;
      }

      var id = (string?)item.Attribute("bootstrapInfoId");
      var matches = bootstraps.Where(b => (string?)b.Attribute("id") == id).ToArray();
      if (matches.Length != 1)
        throw new InvalidDataException("F4M media has no unique matching bootstrap.");
      var bootstrap = matches[0];
      // F4M 3.0 §11.4 leaves the profile string open. OSMF requires the attribute but never reads its
      // value, and yt-dlp ignores it; the abst Profile bits are what the reader acts on.
      var bootstrapBytes = (string?)bootstrap.Attribute("url") is { } bootstrapUrl
        ? ManifestResources.Fetch(ManifestResources.Resolve(bootstrapUrl, basis))
        : _Base64(bootstrap.Value, "bootstrapInfo");
      var table = HdsBootstrap.ForMedia(bootstrapBytes, url, allowDrm: true);
      var schedule = _DrmSchedule(item, drm);
      foreach (var header in schedule)
        if (!context.Headers.Contains(header))
          context.Headers.Add(header);
      Func<uint, byte[]>? keyAt = null;
      if (context.Keys is { } keys) {
        var cache = new Dictionary<int, byte[]>();
        keyAt = timestamp => {
          // F4M 3.0 §11.8: a header applies from its startTimestamp; before the first one, the first.
          var chosen = 0;
          for (var i = 1; i < schedule.Length; ++i)
            if ((schedule[i].StartTimestamp ?? 0) * 1000 <= timestamp)
              chosen = i;
          if (!cache.TryGetValue(chosen, out var key))
            cache.Add(chosen, key = keys(schedule.Length == 0 ? null : schedule[chosen]));
          return key;
        };
      }
      var prefix = ManifestResources.Resolve(url, basis);
      IEnumerable<HdsFragment> wanted = table.Fragments;
      if (context.Live is { } live) {
        table = live._Accept(prefix, table);
        wanted = live._Pending(prefix, table);
      }

      using var output = new MemoryStream();
      _Header(output);
      if (item.Element(ns + "metadata") is { } metadata)
        _Script(output, _Base64(metadata.Value, "metadata"));
      var locations = new List<_FragmentLocation>(table.Fragments.Count);
      var ranges = new Dictionary<(uint Segment, uint Fragment), List<_MediaRange>>();
      var global = new List<_GlobalAccess>();
      var segments = new Dictionary<uint, _Segment?>();
      var ordinals = _SegmentOrdinals(table.Fragments);
      var loaded = 0;
      foreach (var fragment in wanted) {
        var uri = new Uri(prefix);
        if (!uri.IsFile)
          throw new NotSupportedException($"HDS media uses {uri.Scheme}: resources; download the presentation first.");
        var mediaPath = uri.GetLeftPart(UriPartial.Path);
        if (table.QualityModifier is { Length: > 0 } quality && !Uri.UnescapeDataString(mediaPath).EndsWith(quality, StringComparison.Ordinal))
          mediaPath += string.Join("/", quality.Split('/').Select(Uri.EscapeDataString));
        var named = new Uri(mediaPath + FormattableString.Invariant($"Seg{fragment.Segment}-Frag{fragment.Number}") + uri.Query).AbsoluteUri;
        byte[] bytes;
        if (_Exists(named))
          bytes = ManifestResources.Fetch(named);
        else {
          // A packager writes whole segments (<name>Seg<N>.f4f, Adobe FLV 10.1 Annex C.2) that a
          // server cuts into named fragments with the segment's index, <name>Seg<N>.f4x (HDS 3.0
          // Annex B.4: one afra box of global entries, each giving a fragment's afra offset in the
          // segment). The index is used when it is there; otherwise a box scan of the segment finds
          // the same fragments in order.
          if (!segments.TryGetValue(fragment.Segment, out var segment)) {
            var segmentUri = new Uri(mediaPath + FormattableString.Invariant($"Seg{fragment.Segment}.f4f") + uri.Query).AbsoluteUri;
            var indexUri = new Uri(mediaPath + FormattableString.Invariant($"Seg{fragment.Segment}.f4x") + uri.Query).AbsoluteUri;
            if (_Exists(segmentUri)) {
              var segmentBytes = ManifestResources.Fetch(segmentUri);
              segment = _Exists(indexUri) ? _ReadSegmentIndex(ManifestResources.Fetch(indexUri), segmentBytes, fragment.Segment) : _ReadSegment(segmentBytes);
            } else
              segment = null;
            segments.Add(fragment.Segment, segment);
          }
          (int Offset, int Length) place = default;
          var located = false;
          if (segment is { } found) {
            if (found.Index != null)
              located = found.Index.TryGetValue(fragment.Number, out place);
            else if (ordinals[(fragment.Segment, fragment.Number)] is var ordinal && ordinal < found.Fragments.Count) {
              place = found.Fragments[ordinal];
              located = true;
            }
          }
          if (!located) {
            if (context.Live is { } missing) {
              // The live window moved on between reading the bootstrap and fetching the fragment.
              missing._Missed(prefix, fragment);
              continue;
            }
            throw new FileNotFoundException($"HDS fragment Seg{fragment.Segment}-Frag{fragment.Number} is neither a named resource nor in a segment file.", Uri.UnescapeDataString(new Uri(named).AbsolutePath));
          }
          bytes = segment!.Value.Bytes.AsSpan(place.Offset, place.Length).ToArray();
        }
        // FLV's scanner starts at the preceding PreviousTagSize, not at the tag header.
        locations.Add(new((double)fragment.Timestamp / table.TimeScale, checked((int)output.Position - 4)));
        var mediaRanges = new List<_MediaRange>();
        _AppendFragment(output, bytes, keyAt, locations, mediaRanges, global);
        ranges.Add((fragment.Segment, fragment.Number), mediaRanges);
        context.Live?._Delivered(prefix, fragment);
        ++loaded;
      }
      if (context.Live != null && loaded == 0)
        continue;
      var flv = _FinishFlv(output);
      _ResolveGlobal(flv, global, locations, null, ranges);
      var last = table.Fragments[^1];
      var durationSeconds = ((double)last.Timestamp + last.Duration) / table.TimeScale;
      var declared = (string?)root.Element(ns + "duration");
      if (double.TryParse(declared, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value > 0)
        durationSeconds = value;
      var duration = durationSeconds >= 0 && durationSeconds < TimeSpan.MaxValue.TotalSeconds
        ? TimeSpan.FromSeconds(durationSeconds) : (TimeSpan?)null;
      renditions.Add(new(FlvReader.FromHdsBytesWithOpaqueFilteredTags(flv), locations, duration));
    }
  }

  private static bool _Exists(string reference) {
    var uri = new Uri(reference);
    return !uri.IsFile || File.Exists(uri.LocalPath);
  }

  /// <summary>Position of each fragment among the fragments of its own segment, in bootstrap order.</summary>
  private static Dictionary<(uint Segment, uint Fragment), int> _SegmentOrdinals(IReadOnlyList<HdsFragment> fragments) {
    var result = new Dictionary<(uint, uint), int>(fragments.Count);
    var counts = new Dictionary<uint, int>();
    foreach (var fragment in fragments) {
      counts.TryGetValue(fragment.Segment, out var count);
      result[(fragment.Segment, fragment.Number)] = count;
      counts[fragment.Segment] = count + 1;
    }
    return result;
  }

  /// <summary>
  /// Splits an HTTP streaming segment (Adobe FLV 10.1 Annex C.2) into its fragments (C.3).
  /// </summary>
  /// <remarks>
  /// A segment is <c>ftyp</c>, optional <c>afra</c>/<c>abst</c>, <c>moov</c>, <c>rtmp</c> and an optional
  /// segment-level <c>mdat</c>, then fragments of <c>afra</c>, <c>abst</c>, <c>moof</c> and <c>mdat</c>
  /// with <c>afra</c> first. In a segment with a <c>moov</c> a fragment must have its <c>moof</c>, which
  /// separates fragments from the segment-level <c>mdat</c>; without one, every <c>mdat</c> closes a
  /// fragment, as in a concatenation of FFmpeg's mdat-only fragments.
  /// </remarks>
  internal static _Segment _ReadSegment(byte[] data) {
    var boxes = new List<(string Type, int Offset, int End)>();
    var cursor = new HdsCursor(data);
    while (cursor.Remaining != 0) {
      var offset = data.Length - cursor.Remaining;
      var box = cursor.Box();
      boxes.Add((box.Type, offset, data.Length - cursor.Remaining));
    }
    var segment = boxes.Any(static b => b.Type == "moov");
    var fragments = new List<(int, int)>();
    var start = -1;
    var hasMovieFragment = false;
    var afterMovie = !segment;
    foreach (var (type, offset, end) in boxes) {
      if (!afterMovie) {
        afterMovie = type == "moov";
        continue;
      }
      switch (type) {
        case "afra":
          start = offset;
          hasMovieFragment = false;
          break;
        case "abst" or "moof":
          if (start < 0)
            start = offset;
          hasMovieFragment |= type == "moof";
          break;
        case "mdat":
          if (!segment || hasMovieFragment)
            fragments.Add((start < 0 ? offset : start, end - (start < 0 ? offset : start)));
          start = -1;
          hasMovieFragment = false;
          break;
      }
    }
    if (fragments.Count == 0)
      throw new InvalidDataException("HDS segment file contains no fragments.");
    return new(data, fragments, null);
  }

  /// <summary>A segment file and where its fragments are: in order from a box scan, or by number from its index.</summary>
  internal readonly record struct _Segment(byte[] Bytes, List<(int Offset, int Length)> Fragments, Dictionary<uint, (int Offset, int Length)>? Index);

  /// <summary>
  /// Locates the fragments of segment <paramref name="number"/> through its F4X index (HDS 3.0 Annex
  /// B.4): a single <c>afra</c> box whose global entries give, per random-access point, the segment,
  /// the fragment and the offset of that fragment's <c>afra</c> box in the segment.
  /// </summary>
  /// <remarks>
  /// Every entry naming another segment is ignored. Each offset must address an <c>afra</c> box inside
  /// the segment, and a fragment's entries must agree on one offset; a fragment then runs to the next
  /// fragment's offset or to the end of the segment.
  /// </remarks>
  internal static _Segment _ReadSegmentIndex(byte[] index, byte[] data, uint number) {
    var cursor = new HdsCursor(index);
    var box = cursor.Box();
    if (box.Type != "afra" || cursor.Remaining != 0)
      throw new InvalidDataException("An HDS segment index (.f4x) must be a single afra box.");
    var entries = new List<_GlobalAccess>();
    _ReadAfra(box.Data, 0, 0, null, entries);

    var starts = new Dictionary<uint, int>();
    foreach (var entry in entries) {
      if (entry.Segment != number)
        continue;
      if (data.Length < 8 || entry.AfraOffset > (ulong)(data.Length - 8))
        throw new InvalidDataException($"HDS segment index points fragment {entry.Fragment} past the end of segment {number}.");
      var offset = (int)entry.AfraOffset;
      if (!data.AsSpan(offset + 4, 4).SequenceEqual("afra"u8))
        throw new InvalidDataException($"HDS segment index points fragment {entry.Fragment} at a box that is not afra.");
      if (starts.TryGetValue(entry.Fragment, out var known) && known != offset)
        throw new InvalidDataException($"HDS segment index gives fragment {entry.Fragment} two different offsets.");
      starts[entry.Fragment] = offset;
    }
    if (starts.Count == 0)
      throw new InvalidDataException($"HDS segment index lists no fragment of segment {number}.");

    var ordered = starts.Values.Distinct().Order().ToArray();
    if (ordered.Length != starts.Count)
      throw new InvalidDataException("HDS segment index gives two fragments the same offset.");
    var located = new Dictionary<uint, (int, int)>(starts.Count);
    foreach (var (fragment, offset) in starts) {
      var next = Array.BinarySearch(ordered, offset) + 1;
      var end = next < ordered.Length ? ordered[next] : data.Length;
      located.Add(fragment, (offset, end - offset));
    }
    return new(data, [], located);
  }

  private static _Rendition _OpenProgressive(byte[] bytes, XElement root, XNamespace ns) {
    TimeSpan? duration = null;
    if (double.TryParse((string?)root.Element(ns + "duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
        && double.IsFinite(seconds) && seconds > 0 && seconds < TimeSpan.MaxValue.TotalSeconds)
      duration = TimeSpan.FromSeconds(seconds);
    if (bytes.AsSpan().StartsWith("FLV"u8)) {
      var flv = FlvReader.FromHdsBytes(bytes);
      return new(flv, [new(0, flv.FirstTagOffset)], duration);
    }
    if (Mp4Container.MatchesSignature(bytes) == true)
      return new(null, [], duration, Mp4Container.FromBytes(bytes));
    throw new NotSupportedException("F4M progressive media is neither FLV nor F4V/MP4.");
  }

  private static void _Header(Stream output) => output.Write("FLV\x01\x05\0\0\0\x09\0\0\0\0"u8);

  private static byte[] _FinishFlv(MemoryStream output) {
    var bytes = output.ToArray();
    byte flags = 0;
    for (var offset = 13; offset < bytes.Length;) {
      var kind = bytes[offset] & 31;
      if (kind == 8) flags |= 4;
      if (kind == 9) flags |= 1;
      offset += _TagLength(bytes.AsSpan(offset), allowFiltered: true);
    }
    bytes[4] = flags;
    return bytes;
  }

  private static void _Script(Stream output, byte[] metadata) {
    if (metadata.Length > 0xFFFFFF)
      throw new InvalidDataException("F4M metadata exceeds FLV tag size.");
    output.WriteByte(18);
    WriteUInt24BigEndian(output, metadata.Length);
    output.Write(new byte[7]);
    output.Write(metadata);
    WriteUInt32BigEndian(output, (uint)metadata.Length + 11);
  }

  /// <summary>Every <c>drmAdditionalHeader</c> of a manifest with the set it belongs to (F4M 3.0 §11.8, §11.9).</summary>
  private static List<(XElement Element, HdsDrmHeader Header)> _DrmHeaders(XElement root, XNamespace ns, string? basis) {
    var result = new List<(XElement, HdsDrmHeader)>();
    foreach (var element in root.Descendants(ns + "drmAdditionalHeader")) {
      var parent = element.Parent!;
      if (parent != root && parent.Name != ns + "drmAdditionalHeaderSet")
        throw new InvalidDataException("F4M drmAdditionalHeader must belong to the manifest or a drmAdditionalHeaderSet.");
      var inSet = parent != root;
      var start = _Seconds(element, "startTimestamp");
      var deadline = _Seconds(element, "prefetchDeadline");
      if (inSet && start == null && deadline == null)
        throw new InvalidDataException("F4M drmAdditionalHeader in a set needs startTimestamp or prefetchDeadline.");
      var url = (string?)element.Attribute("url");
      var text = element.Value.Trim();
      if (url != null && text.Length != 0)
        throw new InvalidDataException("F4M drmAdditionalHeader has both a URL and inline data.");
      var data = url != null ? ManifestResources.Fetch(ManifestResources.Resolve(url, basis)) : _Base64(text, "drmAdditionalHeader");
      result.Add((element, new((string?)element.Attribute("id"), inSet ? (string?)parent.Attribute("id") : null, inSet, start, deadline, data)));
    }
    return result;
  }

  private static double? _Seconds(XElement element, string attribute) {
    if ((string?)element.Attribute(attribute) is not { } text)
      return null;
    return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value >= 0
      ? value
      : throw new InvalidDataException($"F4M drmAdditionalHeader {attribute} is not a time in seconds.");
  }

  /// <summary>
  /// The headers that apply to one media element, ordered by start time: the set it names
  /// (<c>drmAdditionalHeaderSetId</c>), the header it names (<c>drmAdditionalHeaderId</c>), or else the
  /// set or header without an ID, which applies to every media element that names none (§11.8, §11.9).
  /// </summary>
  private static HdsDrmHeader[] _DrmSchedule(XElement media, List<(XElement Element, HdsDrmHeader Header)> headers) {
    var setId = (string?)media.Attribute("drmAdditionalHeaderSetId");
    var headerId = (string?)media.Attribute("drmAdditionalHeaderId");
    if (setId != null && headerId != null)
      throw new InvalidDataException("F4M media names both a drmAdditionalHeader and a drmAdditionalHeaderSet.");
    IEnumerable<HdsDrmHeader> chosen;
    if (setId != null)
      chosen = headers.Where(h => h.Header.InSet && h.Header.SetId == setId).Select(h => h.Header);
    else if (headerId != null)
      chosen = headers.Where(h => !h.Header.InSet && h.Header.Id == headerId).Select(h => h.Header);
    else {
      var defaultSet = headers.Where(h => h.Header.InSet && h.Header.SetId == null).Select(h => h.Header).ToArray();
      chosen = defaultSet.Length != 0 ? defaultSet : headers.Where(h => !h.Header.InSet && h.Header.Id == null).Select(h => h.Header);
    }
    var result = chosen.OrderBy(h => h.StartTimestamp ?? 0).ToArray();
    if ((setId != null || headerId != null) && result.Length == 0)
      throw new InvalidDataException("F4M media names a DRM header or set the manifest does not have.");
    if (headerId != null && result.Length != 1)
      throw new InvalidDataException("F4M drmAdditionalHeader ID is not unique.");
    return result;
  }

  private static void _AppendFragment(Stream output, ReadOnlySpan<byte> data, Func<uint, byte[]>? key, List<_FragmentLocation>? locations = null,
    List<_MediaRange>? ranges = null, List<_GlobalAccess>? global = null) {
    var cursor = new HdsCursor(data);
    var access = new List<(double Seconds, ulong Offset)>();
    var afraOffset = -1;
    var found = false;
    while (cursor.Remaining != 0) {
      var boxOffset = data.Length - cursor.Remaining;
      var box = cursor.Box();
      switch (box.Type) {
        case "mdat":
          if (key != null && _HasFilteredTags(box.Data)) {
            // Decryption changes tag lengths, so AFRA byte offsets no longer address the output;
            // seeking falls back to the bootstrap timeline and the key-frame walk.
            output.Write(_Decrypt(box.Data, key));
            access.Clear();
            found = true;
            break;
          }
          _ValidateTags(box.Data);
          var payloadOffset = data.Length - cursor.Remaining - box.Data.Length;
          if (locations != null && access.Count != 0)
            _IndexTags(box.Data, payloadOffset, output.Position, access, locations);
          if (ranges != null && afraOffset >= 0)
            ranges.Add(new(afraOffset, payloadOffset, box.Data.Length, checked((int)output.Position)));
          output.Write(box.Data);
          access.Clear();
          found = true;
          break;
        case "afra":
          afraOffset = boxOffset;
          _ReadAfra(box.Data, boxOffset, data.Length, locations == null ? null : access, global);
          break;
        case "moof":
          _ValidateMoof(box.Data);
          break;
        // The manifest bootstrap is authoritative. Inline updates describe subsequent requests,
        // not a different representation of the tags already stored in this fragment.
        case "abst":
        case "free":
        case "skip":
        case "ftyp":
        case "moov":
        case "styp":
        case "sidx":
        case "mfra":
        case "rtmp":
          break;
        default:
          throw new NotSupportedException($"F4F box '{box.Type}'.");
      }
    }
    if (!found)
      throw new InvalidDataException("F4F fragment has no mdat.");
  }

  internal static int _TagLength(ReadOnlySpan<byte> data, bool allowFiltered = false) {
    if (data.Length < 15)
      throw new InvalidDataException("Truncated F4F FLV tag.");
    var size = (data[1] << 16) | (data[2] << 8) | data[3];
    if (size > data.Length - 15 || BinaryPrimitives.ReadUInt32BigEndian(data.Slice(11 + size, 4)) != size + 11)
      throw new InvalidDataException("F4F FLV tag length or PreviousTagSize is invalid.");
    if ((data[0] & 0x20) != 0 && !allowFiltered)
      throw new NotSupportedException("F4F encrypted (filtered) FLV tag; open the presentation with its Adobe Access content key.");
    // Other tag types (Akamai's 10 and 11) pass through verbatim, as yt-dlp writes them, and the
    // FLV demux steps over them, as FFmpeg's does.
    return size + 15;
  }

  private static bool _MatchesMediaPrefix(ReadOnlySpan<byte> header) {
    var length = (ulong)BinaryPrimitives.ReadUInt32BigEndian(header);
    var offset = 8;
    if (length == 1) {
      if (header.Length < 16)
        return false;
      length = BinaryPrimitives.ReadUInt64BigEndian(header[8..]);
      offset = 16;
    }
    if (length != 0 && length < (ulong)offset)
      return false;
    var limit = length == 0 ? header.Length : (int)Math.Min((ulong)header.Length, length);
    var tags = header[offset..limit];
    var complete = false;
    while (tags.Length >= 11) {
      if (tags[0] is not (8 or 9 or 18) || tags[8] != 0 || tags[9] != 0 || tags[10] != 0)
        return false;
      var size = 15 + ((tags[1] << 16) | (tags[2] << 8) | tags[3]);
      if (size > tags.Length)
        return complete && (length == 0 || length > (ulong)header.Length);
      if (BinaryPrimitives.ReadUInt32BigEndian(tags.Slice(size - 4, 4)) != size - 4)
        return false;
      complete = true;
      tags = tags[size..];
    }
    return complete && (tags.IsEmpty || length == 0 || length > (ulong)header.Length);
  }

  private static void _ValidateTags(ReadOnlySpan<byte> data) {
    while (!data.IsEmpty)
      data = data[_TagLength(data, allowFiltered: true)..];
  }

  private static bool _HasFilteredTags(ReadOnlySpan<byte> data) {
    var filtered = false;
    while (!data.IsEmpty) {
      var length = _TagLength(data, allowFiltered: true);
      filtered |= (data[0] & 0x20) != 0;
      data = data[length..];
    }
    return filtered;
  }

  private static byte[] _Decrypt(ReadOnlySpan<byte> data, Func<uint, byte[]> key) {
    using var output = new MemoryStream(data.Length);
    while (!data.IsEmpty) {
      var length = _TagLength(data, allowFiltered: true);
      var tag = data[..length];
      var timestamp = (uint)tag[7] << 24 | (uint)tag[4] << 16 | (uint)tag[5] << 8 | tag[6];
      output.Write((tag[0] & 0x20) != 0 ? HdsEncryption.DecryptTag(tag, key(timestamp)) : tag);
      data = data[length..];
    }
    return output.ToArray();
  }

  private static void _ReadAfra(ReadOnlySpan<byte> data, int boxOffset, int fragmentLength,
    List<(double Seconds, ulong Offset)>? access, List<_GlobalAccess>? globalAccess) {
    var cursor = new HdsCursor(data);
    cursor.FullBox();
    var flags = cursor.Byte();
    if ((flags & 31) != 0)
      throw new InvalidDataException("Reserved F4F afra flags are set.");
    var idLength = (flags & 0x80) != 0 ? 4 : 2;
    var offsetLength = (flags & 0x40) != 0 ? 8 : 4;
    var scale = cursor.UInt32();
    if (scale == 0)
      throw new InvalidDataException("F4F afra timescale is zero.");
    var count = cursor.Count(8 + offsetLength);
    for (var i = 0; i < count; ++i) {
      var time = cursor.UInt64();
      var offset = offsetLength == 8 ? cursor.UInt64() : cursor.UInt32();
      // Adobe FLV 10.1 §2.11.1: local offsets are relative to the AFRA box,
      // not to mdat. An offset outside the associated fragment is unusable.
      if (offset < (ulong)(fragmentLength - boxOffset))
        access?.Add(((double)time / scale, (ulong)boxOffset + offset));
    }
    if ((flags & 0x20) != 0) {
      var entrySize = 8 + idLength * 2 + offsetLength * 2;
      var countGlobal = cursor.Count(entrySize);
      if (globalAccess == null)
        _ = cursor.Take(countGlobal * entrySize);
      else {
        if (countGlobal > 1_000_000 - globalAccess.Count)
          throw new InvalidDataException("Too many F4F global access points.");
        for (var i = 0; i < countGlobal; ++i) {
          var time = cursor.UInt64();
          var segment = idLength == 4 ? cursor.UInt32() : BinaryPrimitives.ReadUInt16BigEndian(cursor.Take(2));
          var fragment = idLength == 4 ? cursor.UInt32() : BinaryPrimitives.ReadUInt16BigEndian(cursor.Take(2));
          var offset = offsetLength == 8 ? cursor.UInt64() : cursor.UInt32();
          var sample = offsetLength == 8 ? cursor.UInt64() : cursor.UInt32();
          globalAccess.Add(new((double)time / scale, segment, fragment, offset, sample));
        }
      }
    }
    if (cursor.Remaining != 0)
      throw new InvalidDataException("Malformed F4F afra index.");
  }

  private static void _ResolveGlobal(byte[] flv, List<_GlobalAccess> global, List<_FragmentLocation> locations,
    List<_MediaRange>? standalone, Dictionary<(uint Segment, uint Fragment), List<_MediaRange>>? named) {
    if (global.Count == 0)
      return;
    var byAfra = standalone?.ToLookup(range => (ulong)range.AfraOffset);
    var targets = new Dictionary<_MediaRange, List<(double Seconds, ulong Offset)>>();
    foreach (var entry in global) {
      IEnumerable<_MediaRange> candidates;
      if (named != null) {
        if (!named.TryGetValue((entry.Segment, entry.Fragment), out var fragment))
          continue;
        // A named resource is the fragment, not the segment: its sole AFRA box may
        // have a different file-relative offset than the segment-relative index.
        if (fragment.Count == 0)
          continue;
        var firstAfra = fragment[0].AfraOffset;
        candidates = fragment.All(range => range.AfraOffset == firstAfra)
          ? fragment
          : fragment.Where(range => (ulong)range.AfraOffset == entry.AfraOffset);
      } else
        candidates = byAfra![entry.AfraOffset];

      foreach (var range in candidates) {
        if (entry.SampleOffset > ulong.MaxValue - (ulong)range.AfraOffset)
          continue;
        var sample = (ulong)range.AfraOffset + entry.SampleOffset;
        if (sample < (ulong)range.PayloadOffset || sample - (ulong)range.PayloadOffset >= (ulong)range.Length)
          continue;
        if (!targets.TryGetValue(range, out var access))
          targets.Add(range, access = []);
        access.Add((entry.Seconds, sample));
        break;
      }
    }
    foreach (var (range, access) in targets)
      _IndexTags(flv.AsSpan(range.OutputOffset, range.Length), range.PayloadOffset, range.OutputOffset, access, locations);
    // Global entries may refer to a preceding fragment. Keep storage order for
    // the same discontinuity-aware selection as the local bootstrap index.
    locations.Sort(static (a, b) => a.Offset != b.Offset ? a.Offset.CompareTo(b.Offset) : a.Seconds.CompareTo(b.Seconds));
  }

  private static void _IndexTags(ReadOnlySpan<byte> tags, int payloadOffset, long outputOffset,
    List<(double Seconds, ulong Offset)> access, List<_FragmentLocation> locations) {
    // Match sample offsets to actual tag boundaries, in storage order, with
    // one linear walk after sorting the index. Never use an offset as a tag header.
    access.Sort(static (a, b) => a.Offset.CompareTo(b.Offset));
    var point = 0;
    for (var at = 0; at < tags.Length && point < access.Count;) {
      var length = _TagLength(tags[at..], allowFiltered: true);
      var tag = tags.Slice(at, length);
      var start = (ulong)payloadOffset + (uint)at;
      var end = start + (uint)length - 4;
      while (point < access.Count && access[point].Offset < start)
        ++point;

      var kind = tag[0] & 31;
      var payload = tag[11..^4];
      var video = kind == 9 && payload.Length != 0 && (payload[0] >> 4) == 1
        && ((payload[0] & 15) != 7 || payload.Length >= 2 && payload[1] == 1);
      var audio = kind == 8 && payload.Length != 0
        && ((payload[0] >> 4) != 10 || payload.Length >= 2 && payload[1] == 1);
      var timestamp = (uint)tag[7] << 24 | (uint)tag[4] << 16 | (uint)tag[5] << 8 | tag[6];
      while (point < access.Count && access[point].Offset < end) {
        if (video || audio)
          locations.Add(new(Math.Max(access[point].Seconds, timestamp / 1000.0),
            checked((int)(outputOffset + at - 4)), AudioOnly: audio));
        ++point;
      }
      at += length;
    }
  }

  private static void _ValidateMoof(ReadOnlySpan<byte> data) {
    var cursor = new HdsCursor(data);
    var foundMovieHeader = false;
    while (cursor.Remaining != 0) {
      var box = cursor.Box();
      if (box.Type == "mfhd") {
        if (foundMovieHeader || box.Data.Length != 8 || BinaryPrimitives.ReadUInt32BigEndian(box.Data) != 0)
          throw new InvalidDataException("Malformed or duplicate F4F mfhd.");
        foundMovieHeader = true;
        continue;
      }
      if (box.Type != "traf")
        continue;
      var track = new HdsCursor(box.Data);
      var foundHeader = false;
      var durationEmpty = false;
      var foundRun = false;
      while (track.Remaining != 0) {
        var child = track.Box();
        if (child.Type == "trun") {
          _ValidateTrun(child.Data);
          foundRun = true;
        } else if (child.Type == "tfhd") {
          if (foundHeader)
            throw new InvalidDataException("Duplicate F4F tfhd.");
          durationEmpty = _ValidateTfhd(child.Data);
          foundHeader = true;
        }
      }
      if (!foundHeader)
        throw new InvalidDataException("F4F traf has no tfhd.");
      if (durationEmpty && foundRun)
        throw new InvalidDataException("F4F duration-is-empty track has a sample run.");
    }
  }

  private static bool _ValidateTfhd(ReadOnlySpan<byte> data) {
    var header = new HdsCursor(data);
    var flags = header.UInt32();
    // Adobe FLV 10.1 §2.12.2.1, plus ISO BMFF default-base-is-moof.
    if ((flags & ~0x0003003Bu) != 0)
      throw new NotSupportedException("Unsupported F4F tfhd version or flags.");
    if (header.UInt32() == 0)
      throw new InvalidDataException("F4F tfhd track ID is zero.");
    if ((flags & 1) != 0)
      _ = header.UInt64();
    foreach (var flag in new uint[] { 2, 8, 16, 32 })
      if ((flags & flag) != 0)
        _ = header.UInt32();
    if (header.Remaining != 0)
      throw new InvalidDataException("Unexpected trailing F4F tfhd data.");
    return (flags & 0x10000) != 0;
  }

  private static void _ValidateTrun(ReadOnlySpan<byte> data) {
    var run = new HdsCursor(data);
    var versionFlags = run.UInt32();
    var flags = versionFlags & 0xFFFFFF;
    if (versionFlags >> 24 > 1 || (flags & ~0xF05u) != 0 || (flags & 0x404) == 0x404)
      throw new InvalidDataException("Invalid F4F trun version or flags.");
    var count = run.UInt32();
    if ((flags & 1) != 0)
      _ = run.UInt32();
    if ((flags & 4) != 0)
      _ = run.UInt32();
    var fields = System.Numerics.BitOperations.PopCount((flags >> 8) & 15u);
    // Compare the entire table's byte length without allocating or walking a
    // potentially enormous number of zero-width default sample records.
    if ((ulong)count * (uint)fields * 4 != (ulong)run.Remaining)
      throw new InvalidDataException("F4F trun sample count does not match its fields.");
  }
}
