using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using FileFormat.Core;
using FileFormat.Mxf;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Imf;

/// <summary>
/// An Interoperable Master Format composition (SMPTE ST 2067): a Composition Playlist (CPL) that plays
/// MXF track files, found through the package's asset map, along a timeline of segments and sequences.
/// </summary>
/// <remarks>
/// The file opened is the CPL (ST 2067-3). Its segments each hold sequences — the main image sequence and
/// the main audio sequences, one virtual track each across all segments, joined by <c>TrackId</c> — and
/// each sequence lists resources: a track file named by UUID, an entry point and a source duration in the
/// resource's edit rate (the CPL's unless the resource states its own), repeated <c>RepeatCount</c> times.
/// The asset map (ST 429-9, <c>ASSETMAP.xml</c> beside the CPL) turns each UUID into a path. Each track
/// file is an MXF holding one stream, read by the MXF demuxer.
/// <para/>
/// Packets follow FFmpeg's LGPL-2.1-or-later <c>libavformat/imfdec.c</c>: a virtual track's packets are the
/// track file's packets from the entry point on, shifted to the resource's place on the timeline and cut at
/// its end — the last 24-bit PCM packet shortened to the samples that remain — and tracks are interleaved by
/// always reading the one whose playback time is least, the first such track on a tie. A sound resource
/// entering part-way into a track file starts its packets at the entry sample, not at the edit unit holding
/// it, as FFmpeg's MXF demuxer does after seeking.
/// <para/>
/// Bytes alone carry no folder, so <see cref="ReadSelfContained(FileInfo)"/> (and <see cref="FromFile(FileInfo)"/>) embed the
/// asset map in the CPL with every path made absolute; a CPL with no asset map embedded can still be opened
/// if it carries one whose paths are <c>data:</c> URIs, which is what <see cref="ImfWriter.Finish"/> makes.
/// A supplemental package plays track files of the package it adds to; those are found through that package's asset
/// map, given by the caller or in a folder next to this one.
/// </remarks>
[FormatDetectionPriority(60)]
[FormatMimeType("application/x-imf-cpl+xml")]
public sealed class ImfContainer : IVideoContainerReader<ImfContainer> {

  internal const string CPL_NAMESPACE_PREFIX = "http://www.smpte-ra.org/schemas/2067-3/";
  internal const string ASSETMAP_NAMESPACE = "http://www.smpte-ra.org/schemas/429-9/2007/AM";

  /// <summary>Upper bound on resources after repetition, so a hostile <c>RepeatCount</c> cannot exhaust memory.</summary>
  private const long _MAXIMUM_RESOURCES = 1_000_000;

  /// <summary>One resource on a virtual track, after its repetitions are unrolled.</summary>
  internal sealed record Resource(string TrackFileId, Rational EditRate, long EntryPoint, long Duration, Fraction Start, Fraction End);

  /// <summary>One virtual track: its kind, its resources in timeline order, and the track files they use.</summary>
  internal sealed record VirtualTrack(string TrackId, MediaStreamKind Kind, IReadOnlyList<Resource> Resources);

  private readonly Dictionary<string, MxfContainer> _trackFiles;
  private readonly MediaStreamInfo[] _streams;

  public string Id { get; }
  public string? ContentTitle { get; }
  public Rational EditRate { get; }
  internal IReadOnlyList<VirtualTrack> Tracks { get; }

  private ImfContainer(XDocument cpl, IReadOnlyDictionary<string, string> locations) {
    var root = cpl.Root ?? throw new InvalidDataException("The IMF CPL is empty.");
    var ns = root.Name.Namespace;
    if (root.Name.LocalName != "CompositionPlaylist" || !ns.NamespaceName.StartsWith(CPL_NAMESPACE_PREFIX, StringComparison.Ordinal))
      throw new NotSupportedException("The document is not an SMPTE ST 2067-3 Composition Playlist.");

    this.Id = _Uuid(root.Element(ns + "Id")?.Value) ?? throw new InvalidDataException("The IMF CPL has no Id.");
    this.ContentTitle = root.Element(ns + "ContentTitle")?.Value.Trim();
    this.EditRate = _EditRate(root.Element(ns + "EditRate")?.Value) ?? throw new InvalidDataException("The IMF CPL has no valid EditRate.");

    // Sequences of the same TrackId across segments form one virtual track, each segment starting where
    // the longest track of the one before it ended.
    var tracks = new List<(string Id, MediaStreamKind Kind, List<Resource> Resources)>();
    var segmentStart = Fraction.Zero;
    var count = 0L;
    var segments = root.Element(ns + "SegmentList")?.Elements(ns + "Segment") ?? throw new InvalidDataException("The IMF CPL has no SegmentList.");
    foreach (var segment in segments) {
      var segmentEnd = segmentStart;
      foreach (var sequence in segment.Element(ns + "SequenceList")?.Elements() ?? []) {
        var kind = sequence.Name.LocalName switch {
          "MainImageSequence" => MediaStreamKind.Video,
          "MainAudioSequence" => MediaStreamKind.Audio,
          _ => MediaStreamKind.Unknown,
        };
        if (kind == MediaStreamKind.Unknown)
          continue;

        var sns = sequence.Name.Namespace == ns ? ns : _ChildNamespace(sequence, ns);
        var trackId = _Uuid(sequence.Element(sns + "TrackId")?.Value) ?? throw new InvalidDataException("An IMF sequence has no TrackId.");
        var track = tracks.FindIndex(t => t.Id == trackId);
        if (track < 0) {
          tracks.Add((trackId, kind, []));
          track = tracks.Count - 1;
        } else if (tracks[track].Kind != kind)
          throw new InvalidDataException($"IMF virtual track {trackId} is both image and audio.");

        var resources = tracks[track].Resources;
        var at = resources.Count == 0 ? segmentStart : Fraction.Max(resources[^1].End, segmentStart);
        foreach (var resource in sequence.Element(sns + "ResourceList")?.Elements() ?? []) {
          var rns = resource.Name.Namespace;
          var fileId = _Uuid(resource.Element(rns + "TrackFileId")?.Value) ?? throw new InvalidDataException("An IMF resource names no TrackFileId.");
          var rate = _EditRate(resource.Element(rns + "EditRate")?.Value) ?? this.EditRate;
          var intrinsic = _Number(resource.Element(rns + "IntrinsicDuration")?.Value) ?? throw new InvalidDataException("An IMF resource has no IntrinsicDuration.");
          var entry = _Number(resource.Element(rns + "EntryPoint")?.Value) ?? 0;
          var duration = _Number(resource.Element(rns + "SourceDuration")?.Value) ?? intrinsic - entry;
          var repeat = _Number(resource.Element(rns + "RepeatCount")?.Value) ?? 1;
          if (entry < 0 || duration <= 0 || entry + duration > intrinsic || repeat < 1)
            throw new InvalidDataException($"IMF resource of track file {fileId} has entry point {entry}, duration {duration} of {intrinsic} and repeat count {repeat}.");
          if ((count += repeat) > _MAXIMUM_RESOURCES)
            throw new InvalidDataException($"The IMF CPL plays more than {_MAXIMUM_RESOURCES} resources.");

          var length = new Fraction(duration * rate.Denominator, rate.Numerator);
          for (var r = 0; r < repeat; ++r) {
            var end = at + length;
            resources.Add(new(fileId, rate, entry, duration, at, end));
            at = end;
          }
        }

        if (resources.Count > 0 && resources[^1].End > segmentEnd)
          segmentEnd = resources[^1].End;
      }

      segmentStart = segmentEnd;
    }

    // The image track first, then the audio tracks in the order they first appear.
    var ordered = tracks.Where(static t => t.Kind == MediaStreamKind.Video && t.Resources.Count > 0).Take(1)
      .Concat(tracks.Where(static t => t.Kind == MediaStreamKind.Audio && t.Resources.Count > 0)).ToArray();
    if (ordered.Length == 0)
      throw new InvalidDataException("The IMF CPL plays no image or audio resource.");

    this.Tracks = [.. ordered.Select(static t => new VirtualTrack(t.Id, t.Kind, t.Resources))];
    this._trackFiles = new(StringComparer.Ordinal);
    foreach (var id in ordered.SelectMany(static t => t.Resources).Select(static r => r.TrackFileId).Distinct()) {
      if (!locations.TryGetValue(id, out var location))
        throw new InvalidDataException($"The IMF asset map does not locate track file {id}; open the CPL from its folder beside ASSETMAP.xml.");

      var mxf = MxfContainer.FromBytes(ManifestResources.Fetch(location));
      if (MxfContainer.Streams(mxf).Count == 0)
        throw new InvalidDataException($"IMF track file {id} holds no stream.");

      this._trackFiles[id] = mxf;
    }

    this._streams = new MediaStreamInfo[this.Tracks.Count];
    for (var i = 0; i < this._streams.Length; ++i) {
      var first = MxfContainer.Streams(this._trackFiles[this.Tracks[i].Resources[0].TrackFileId])[0];
      if (first.Kind != this.Tracks[i].Kind)
        throw new InvalidDataException($"IMF virtual track {this.Tracks[i].TrackId} plays a {first.Kind} track file in a {this.Tracks[i].Kind} sequence.");

      this._streams[i] = new() {
        Index = i,
        Kind = first.Kind,
        Codec = first.Codec,
        Handler = first.Handler,
        CodecId = first.CodecId,
        TimeBase = first.TimeBase,
        FrameRate = first.FrameRate,
        Width = first.Width,
        Height = first.Height,
        BitsPerPixel = first.BitsPerPixel,
        SampleRate = first.SampleRate,
        Channels = first.Channels,
        BitsPerSample = first.BitsPerSample,
        CodecPrivateData = first.CodecPrivateData,
        ContainerPrivateData = first.ContainerPrivateData,
        Language = first.Language,
        Name = first.Name,
      };
    }
  }

  public static string PrimaryExtension => ".xml";
  public static string[] FileExtensions => [".xml"];

  /// <summary>An XML document whose root is a Composition Playlist in an ST 2067-3 namespace.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    var span = header.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? header[3..] : header;
    var first = 0;
    while (first < span.Length && span[first] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
      ++first;
    if (first >= span.Length || span[first] != '<')
      return false;

    var text = Encoding.UTF8.GetString(span[first..]);
    return text.Contains("CompositionPlaylist", StringComparison.Ordinal) && text.Contains(CPL_NAMESPACE_PREFIX, StringComparison.Ordinal) ? true : null;
  }

  public static ImfContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  /// <summary>Opens a CPL from its bytes; the asset map must be embedded in it (see <see cref="ReadSelfContained(FileInfo)"/>).</summary>
  public static ImfContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    var cpl = _Parse(data);
    return new(cpl, _Locations(cpl.Root!.Elements().Where(static e => e.Name == _AssetMapName), null));
  }

  /// <summary>Opens a CPL file, finding its track files through the asset maps <see cref="ReadSelfContained(FileInfo)"/> names.</summary>
  public static ImfContainer FromFile(FileInfo file) => FromFile(file, []);

  /// <summary>Opens a CPL file whose track files may also be listed in <paramref name="assetMaps"/>, those of the packages it supplements.</summary>
  public static ImfContainer FromFile(FileInfo file, IReadOnlyList<FileInfo> assetMaps) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("IMF CPL not found.", file.FullName);

    return FromBytes(ReadSelfContained(file, assetMaps));
  }

  /// <summary>
  /// The CPL with the package's asset map embedded and its paths made absolute, so the bytes still lead to
  /// the track files wherever they are held. Track files the package does not hold itself, as in a supplemental
  /// package, are looked for in the asset maps of the folders next to the package's.
  /// </summary>
  public static byte[] ReadSelfContained(FileInfo file) => ReadSelfContained(file, []);

  /// <summary>As <see cref="ReadSelfContained(FileInfo)"/>, with the asset maps of other packages, which are asked before the folders next to this one.</summary>
  public static byte[] ReadSelfContained(FileInfo file, IReadOnlyList<FileInfo> assetMaps) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(assetMaps);
    var cpl = _Parse(File.ReadAllBytes(file.FullName));
    if (cpl.Root!.Element(_AssetMapName) != null)
      return Encoding.UTF8.GetBytes(cpl.ToString(SaveOptions.DisableFormatting));

    var folder = file.Directory ?? throw new InvalidDataException("The CPL has no folder to find ASSETMAP.xml in.");
    var own = _AssetMapIn(folder);
    if (own == null && assetMaps.Count == 0)
      throw new FileNotFoundException("No ASSETMAP.xml beside the CPL.", Path.Combine(folder.FullName, "ASSETMAP.xml"));

    var missing = cpl.Descendants().Where(static e => e.Name.LocalName == "TrackFileId").Select(static e => _Uuid(e.Value)).OfType<string>().ToHashSet(StringComparer.Ordinal);
    void Embed(XElement assetMap) {
      missing.ExceptWith(_Locations([assetMap], null).Keys);
      cpl.Root!.Add(assetMap);
    }

    foreach (var given in own == null ? assetMaps : [own, .. assetMaps])
      Embed(_AbsoluteAssetMap(given));

    if (missing.Count > 0)
      foreach (var neighbour in _Neighbours(folder)) {
        XElement assetMap;
        try {
          assetMap = _AbsoluteAssetMap(neighbour);
          if (!_Locations([assetMap], null).Keys.Any(missing.Contains))
            continue;
        } catch (Exception e) when (e is InvalidDataException or NotSupportedException or IOException or UnauthorizedAccessException) {
          continue; // a folder that has nothing to do with this package
        }

        Embed(assetMap);
        if (missing.Count == 0)
          break;
      }

    return Encoding.UTF8.GetBytes(cpl.ToString(SaveOptions.DisableFormatting));
  }

  private static readonly XName _AssetMapName = XName.Get("AssetMap", ASSETMAP_NAMESPACE);

  /// <summary>Folders next to a package that are asked for the track files it lacks.</summary>
  private const int _MAXIMUM_NEIGHBOURS = 256;

  private static FileInfo? _AssetMapIn(DirectoryInfo folder) {
    FileInfo? withoutExtension = null;
    foreach (var file in folder.EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = true }))
      if (string.Equals(file.Name, "ASSETMAP.xml", StringComparison.OrdinalIgnoreCase))
        return file;
      else if (string.Equals(file.Name, "ASSETMAP", StringComparison.OrdinalIgnoreCase))
        withoutExtension = file;

    return withoutExtension;
  }

  private static IEnumerable<FileInfo> _Neighbours(DirectoryInfo folder)
    => folder.Parent == null
      ? []
      : folder.Parent.EnumerateDirectories("*", new EnumerationOptions { IgnoreInaccessible = true })
        .Where(d => d.FullName != folder.FullName)
        .Take(_MAXIMUM_NEIGHBOURS)
        .OrderBy(static d => d.Name, StringComparer.Ordinal)
        .Select(_AssetMapIn)
        .OfType<FileInfo>();

  private static XElement _AbsoluteAssetMap(FileInfo file) {
    var assetMap = _Parse(File.ReadAllBytes(file.FullName)).Root!;
    if (assetMap.Name != _AssetMapName)
      throw new InvalidDataException($"{file.Name} is not an SMPTE ST 429-9 asset map.");

    var baseUri = ManifestResources.BaseOf(file);
    foreach (var path in assetMap.Descendants(XName.Get("Path", ASSETMAP_NAMESPACE)))
      path.Value = ManifestResources.Resolve(path.Value.Trim(), baseUri);

    return assetMap;
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(ImfContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static VideoMetadata Metadata(ImfContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var end = container.Tracks.Max(static t => t.Resources[^1].End);
    return new() {
      Title = container.ContentTitle,
      Duration = (double)end.Numerator / end.Denominator is var seconds && seconds < TimeSpan.MaxValue.TotalSeconds ? TimeSpan.FromSeconds(seconds) : null,
      Streams = [.. container._streams.Select(static s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec))],
    };
  }

  public static IEnumerable<CodedPacket> ReadPackets(ImfContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  /// <summary>Every virtual track's packets, read from the track whose playback time is least.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(ImfContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var players = container.Tracks.Select((t, i) => new _Player(container, i, t)).ToArray();
    while (true) {
      _Player? next = null;
      foreach (var player in players)
        if (!player.Finished && (next == null || player.Current < next.Current))
          next = player;

      if (next == null)
        yield break;

      if (next.Read() is { } packet)
        yield return packet;
    }
  }

  /// <summary>Plays one virtual track resource by resource, as FFmpeg's IMF demuxer does.</summary>
  private sealed class _Player(ImfContainer container, int index, VirtualTrack track) {
    private readonly Rational _timeBase = container._streams[index].TimeBase.IsKnown ? container._streams[index].TimeBase : new(1, 1);
    private int _resource = -1;
    private IEnumerator<CodedPacket>? _packets;
    private long _shift;

    public Fraction Current { get; private set; } = Fraction.Zero;
    public bool Finished { get; private set; }

    public CodedPacket? Read() {
      var resourceIndex = this._ResourceAt(this.Current);
      if (resourceIndex < 0) {
        this.Finished = true;
        return null;
      }

      var resource = track.Resources[resourceIndex];
      if (resourceIndex != this._resource)
        this._Open(resourceIndex, resource);

      if (!this._packets!.MoveNext()) {
        // The track file ran out before the resource did; FFmpeg ends the track there.
        this.Finished = true;
        return null;
      }

      var packet = this._packets.Current;
      var duration = packet.Duration ?? 1;
      var next = this.Current + new Fraction(duration * this._timeBase.Numerator, this._timeBase.Denominator);
      var data = packet.Data;
      if (next > resource.End) {
        var remaining = resource.End - this.Current;
        var units = remaining * new Fraction(this._timeBase.Denominator, this._timeBase.Numerator);
        if (units.IsInteger)
          duration = units.Numerator;

        var stream = container._streams[index];
        if (_IsPcm(stream) && stream.BitsPerSample == 24) {
          var samples = new Fraction(duration * this._timeBase.Numerator * stream.SampleRate, this._timeBase.Denominator).Floor();
          data = data[..(int)Math.Min(data.Length, samples * stream.Channels * 3)];
        }

        next = resource.End;
      }

      this.Current = next;
      return packet with {
        StreamIndex = index,
        Data = data,
        Duration = duration,
        PresentationTimestamp = packet.PresentationTimestamp + this._shift,
        DecodeTimestamp = packet.DecodeTimestamp + this._shift,
      };
    }

    private int _ResourceAt(Fraction time) {
      for (var i = Math.Max(0, this._resource); i < track.Resources.Count; ++i)
        if (track.Resources[i].End > time)
          return i;

      return -1;
    }

    private void _Open(int resourceIndex, Resource resource) {
      this._packets?.Dispose();
      this._resource = resourceIndex;
      var mxf = container._trackFiles[resource.TrackFileId];
      var stream = MxfContainer.Streams(mxf)[0];

      // ts_offset: where the track file's time zero falls on the composition timeline.
      var offset = resource.Start - new Fraction(resource.EntryPoint * resource.EditRate.Denominator, resource.EditRate.Numerator);
      var shift = offset * new Fraction(this._timeBase.Denominator, this._timeBase.Numerator);
      this._shift = shift.IsInteger ? shift.Numerator : 0;

      // The seek target: the playback time relative to the track file, in its stream's time base.
      var seek = (this.Current - offset) * new Fraction(this._timeBase.Denominator, this._timeBase.Numerator);
      var target = seek.IsInteger ? seek.Numerator : seek.Floor();
      this._packets = _IsPcm(stream)
        ? _Samples(mxf, stream, target).GetEnumerator()
        : _Units(mxf, target).GetEnumerator();
    }

    /// <summary>Little-endian PCM, as the MXF demuxer labels it (FFmpeg's <c>pcm_s16le</c>/<c>pcm_s24le</c>).</summary>
    private static bool _IsPcm(MediaStreamInfo stream)
      => stream.Kind == MediaStreamKind.Audio
         && (stream.Codec.Value == 1 || string.Equals(stream.CodecId, "A_PCM/INT/LIT", StringComparison.OrdinalIgnoreCase)
             || stream.CodecId is { } id && id.StartsWith("pcm_", StringComparison.Ordinal));

    /// <summary>The track file's packets from the one presented at or after <paramref name="target"/>.</summary>
    private static IEnumerable<CodedPacket> _Units(MxfContainer mxf, long target) {
      var index = 0L;
      foreach (var packet in MxfContainer.ReadPackets(mxf, 0)) {
        if (index++ >= target)
          yield return packet;
      }
    }

    /// <summary>
    /// PCM from sample <paramref name="target"/> on, in packets of as many samples as the track file's own
    /// first packet: the cut FFmpeg's MXF demuxer makes after a seek into the middle of an edit unit.
    /// </summary>
    private static IEnumerable<CodedPacket> _Samples(MxfContainer mxf, MediaStreamInfo stream, long target) {
      var frame = Math.Max(1, stream.Channels * ((stream.BitsPerSample + 7) / 8));
      long? size = null;
      var pending = new MemoryStream();
      var position = 0L;
      var emitted = target;
      foreach (var packet in MxfContainer.ReadPackets(mxf, 0)) {
        size ??= packet.Data.Length / frame;
        var samples = packet.Data.Length / frame;
        var skip = Math.Clamp(target - position, 0, samples);
        position += samples;
        pending.Write(packet.Data.Span[(int)(skip * frame)..(samples * frame)]);
        while (size > 0 && pending.Length >= size * frame) {
          var buffer = pending.ToArray();
          var length = (int)(size.Value * frame);
          yield return new(0, buffer.AsMemory(0, length), emitted, emitted, size.Value, IsKeyFrame: true);
          emitted += size.Value;
          pending = new();
          pending.Write(buffer, length, buffer.Length - length);
        }
      }

      if (pending.Length > 0)
        yield return new(0, pending.ToArray(), emitted, emitted, pending.Length / frame, IsKeyFrame: true);
    }
  }

  // ------------------------------------------------------------------------------------------

  private static XDocument _Parse(byte[] data) {
    try {
      using var stream = new MemoryStream(data, false);
      using var reader = XmlReader.Create(stream, new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
      return XDocument.Load(reader);
    } catch (XmlException e) {
      throw new InvalidDataException("The IMF document is not well-formed XML: " + e.Message, e);
    }
  }

  /// <summary>Asset UUID to absolute location, from asset maps whose paths are absolute or <c>data:</c> URIs.</summary>
  private static Dictionary<string, string> _Locations(IEnumerable<XElement> assetMaps, string? baseUri) {
    var result = new Dictionary<string, string>(StringComparer.Ordinal);
    XNamespace am = ASSETMAP_NAMESPACE;
    foreach (var map in assetMaps)
      foreach (var asset in map.Element(am + "AssetList")?.Elements(am + "Asset") ?? []) {
        var id = _Uuid(asset.Element(am + "Id")?.Value);
        var path = asset.Element(am + "ChunkList")?.Elements(am + "Chunk").Select(c => c.Element(am + "Path")?.Value).FirstOrDefault();
        if (id != null && path != null)
          result.TryAdd(id, ManifestResources.Resolve(path, baseUri));
      }

    return result;
  }

  private static XNamespace _ChildNamespace(XElement sequence, XNamespace fallback)
    => sequence.Elements().FirstOrDefault(static e => e.Name.LocalName == "TrackId")?.Name.Namespace ?? fallback;

  /// <summary>A UUID in its canonical lower-case <c>urn:uuid:</c> form, or null.</summary>
  internal static string? _Uuid(string? text) {
    if (text == null)
      return null;

    text = text.Trim();
    if (text.StartsWith("urn:uuid:", StringComparison.OrdinalIgnoreCase))
      text = text[9..];

    return Guid.TryParse(text, out var guid) ? "urn:uuid:" + guid.ToString("D") : null;
  }

  private static long? _Number(string? text)
    => text != null && long.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

  private static Rational? _EditRate(string? text) {
    if (text == null)
      return null;

    var parts = text.Split((char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
    if (parts.Length != 2 || _Number(parts[0]) is not { } numerator || _Number(parts[1]) is not { } denominator
        || numerator is <= 0 or > int.MaxValue || denominator is <= 0 or > int.MaxValue)
      return null;

    return new(numerator, denominator);
  }
}

/// <summary>An exact non-negative-denominator fraction for timeline arithmetic.</summary>
internal readonly record struct Fraction : IComparable<Fraction> {
  public long Numerator { get; }
  public long Denominator { get; }

  public Fraction(long numerator, long denominator) {
    if (denominator == 0)
      throw new InvalidDataException("A time with a zero denominator.");
    if (denominator < 0) {
      numerator = -numerator;
      denominator = -denominator;
    }

    var gcd = (long)System.Numerics.BigInteger.GreatestCommonDivisor(numerator, denominator);
    this.Numerator = numerator / Math.Max(1, gcd);
    this.Denominator = denominator / Math.Max(1, gcd);
  }

  public static Fraction Zero => new(0, 1);
  public bool IsInteger => this.Denominator == 1;
  public long Floor() => this.Numerator >= 0 ? this.Numerator / this.Denominator : -((-this.Numerator + this.Denominator - 1) / this.Denominator);

  public static Fraction operator +(Fraction a, Fraction b) => _From((Int128)a.Numerator * b.Denominator + (Int128)b.Numerator * a.Denominator, (Int128)a.Denominator * b.Denominator);
  public static Fraction operator -(Fraction a, Fraction b) => _From((Int128)a.Numerator * b.Denominator - (Int128)b.Numerator * a.Denominator, (Int128)a.Denominator * b.Denominator);
  public static Fraction operator *(Fraction a, Fraction b) => _From((Int128)a.Numerator * b.Numerator, (Int128)a.Denominator * b.Denominator);
  public static bool operator <(Fraction a, Fraction b) => a.CompareTo(b) < 0;
  public static bool operator >(Fraction a, Fraction b) => a.CompareTo(b) > 0;
  public static bool operator <=(Fraction a, Fraction b) => a.CompareTo(b) <= 0;
  public static bool operator >=(Fraction a, Fraction b) => a.CompareTo(b) >= 0;
  public static Fraction Max(Fraction a, Fraction b) => a >= b ? a : b;

  public int CompareTo(Fraction other) => ((Int128)this.Numerator * other.Denominator).CompareTo((Int128)other.Numerator * this.Denominator);

  private static Fraction _From(Int128 numerator, Int128 denominator) {
    var a = Int128.Abs(numerator);
    var b = Int128.Abs(denominator);
    while (b != 0)
      (a, b) = (b, a % b);

    if (a > 1) {
      numerator /= a;
      denominator /= a;
    }

    if (numerator > long.MaxValue || numerator < long.MinValue || denominator > long.MaxValue || denominator < long.MinValue)
      throw new InvalidDataException("An IMF timeline position overflows 64 bits.");

    return new((long)numerator, (long)denominator);
  }
}
