using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Hawkynt.FileFormats.Video;
using static Hawkynt.FileFormats.Video.ContainerWriterTools;

namespace FileFormat.Hds;

/// <summary>A named fragment and its clock in the fragment run table's time scale.</summary>
public readonly record struct HdsFragment(uint Segment, uint Number, ulong Timestamp, uint Duration);

/// <summary>The abst Profile field (Adobe FLV 10.1 §2.11.2): how a client addresses fragments.</summary>
public enum HdsBootstrapProfile : byte {
  /// <summary>Named access: every fragment is its own <c>SegN-FragM</c> resource.</summary>
  Named = 0,

  /// <summary>
  /// Range access. Adobe never specified the request form (F4M 1.01 lists the profile as unimplemented)
  /// and no client branches on it, so it is read like named access with a segment-file fallback.
  /// </summary>
  RangeAccess = 1,
}

/// <summary>Adobe named-access bootstrap information.</summary>
public sealed class HdsBootstrap {
  private const int _MAX_FRAGMENTS = 1_000_000;
  public required uint TimeScale { get; init; }
  public string? QualityModifier { get; init; }
  public required IReadOnlyList<HdsFragment> Fragments { get; init; }

  /// <summary>The BootstrapinfoVersion of the snapshot the fragment list came from.</summary>
  public uint Version { get; init; }

  /// <summary>Whether the snapshot declares a live presentation.</summary>
  public bool IsLive { get; init; }

  /// <summary>CurrentMediaTime in <see cref="MediaTimeScale"/> units.</summary>
  public ulong CurrentMediaTime { get; init; }

  /// <summary>The abst TimeScale that <see cref="CurrentMediaTime"/> counts in.</summary>
  public uint MediaTimeScale { get; init; }

  public HdsBootstrapProfile Profile { get; init; }

  /// <summary>
  /// The bootstrap carried the update flag but no earlier full bootstrap. OSMF replaces its
  /// bootstrap wholesale, AdobeHDS.php merges into empty tables and yt-dlp ignores the flag, so all
  /// three read it as a complete bootstrap; this flag records that the reader did the same.
  /// </summary>
  public bool IsIsolatedUpdate { get; init; }

  /// <summary>Number of zero-duration gap markers (discontinuity indicators 1 to 3) in the selected run table.</summary>
  public int GapCount { get; init; }

  /// <summary>Whether the selected run table ends with an end-of-presentation marker (indicator 0).</summary>
  public bool IsComplete { get; init; }

  public static HdsBootstrap Parse(ReadOnlySpan<byte> bytes) => _Parse(bytes, null, null, false);

  /// <summary>Selects the run tables for a named quality modifier, or the first advertised quality.</summary>
  public static HdsBootstrap Parse(ReadOnlySpan<byte> bytes, string? quality) => _Parse(bytes, quality, null, false);

  internal static HdsBootstrap ForMedia(ReadOnlySpan<byte> bytes, string mediaUrl, bool allowDrm = false) => _Parse(bytes, null, mediaUrl, allowDrm);

  private sealed record _Snapshot(uint Version, bool Live, uint Scale, ulong Current, string[] Qualities,
    string? Quality, List<(uint First, uint Count)> Segments, uint FragmentScale,
    List<(uint First, ulong Start, uint Duration, byte Indicator)> Runs, HdsBootstrapProfile Profile, bool Isolated);

  private static HdsBootstrap _Parse(ReadOnlySpan<byte> bytes, string? quality, string? mediaUrl, bool allowDrm) {
    var source = new HdsCursor(bytes);
    _Snapshot? baseline = null;
    _Snapshot? latest = null;
    while (source.Remaining != 0) {
      var box = source.Box();
      if (box.Type != "abst")
        throw new InvalidDataException("Expected abst bootstrap boxes.");
      var snapshot = _ReadSnapshot(box.Data, quality, mediaUrl, baseline, allowDrm, out var update);
      if (!update || snapshot.Isolated) {
        baseline = latest = snapshot;
      } else if (latest == null || snapshot.Current >= latest.Current)
        latest = snapshot;
    }
    if (latest == null)
      throw new InvalidDataException("Expected an abst bootstrap box.");
    return _Expand(latest);
  }

  private static _Snapshot _ReadSnapshot(ReadOnlySpan<byte> bytes, string? quality, string? mediaUrl,
    _Snapshot? baseline, bool allowDrm, out bool update) {
    var body = new HdsCursor(bytes);
    body.FullBox();
    var version = body.UInt32();
    var flags = body.Byte();
    // Profile 1 is range access; the remaining profile bit is reserved (Adobe FLV 10.1 §2.11.2).
    if ((flags & 0x80) != 0)
      throw new NotSupportedException("HDS reserved bootstrap profile.");
    var profile = (HdsBootstrapProfile)(flags >> 6);
    if ((flags & 15) != 0)
      throw new InvalidDataException("Reserved HDS bootstrap flags are set.");
    update = (flags & 0x10) != 0;
    // An update with no full bootstrap before it stands alone: its tables, merged into empty ones,
    // are the whole bootstrap. This is what every examined client does (see IsIsolatedUpdate).
    var isolated = update && baseline == null;
    if (update && !isolated && baseline!.Version != version)
      throw new InvalidDataException("HDS bootstrap update version does not match the full bootstrap.");
    var live = (flags & 0x20) != 0;
    var scale = body.UInt32();
    if (scale == 0)
      throw new InvalidDataException("HDS bootstrap timescale is zero.");
    if (update && !isolated && baseline!.Scale != scale)
      throw new InvalidDataException("HDS bootstrap update changes the baseline timescale.");
    var current = body.UInt64();
    _ = body.UInt64();
    _ = body.String();
    body.Strings();
    var qualities = body.Strings();
    if (update && !isolated && qualities.Length == 0)
      qualities = baseline!.Qualities;
    // F4M media URLs already name a rendition. Choose its advertised modifier when
    // possible; a standalone bootstrap defaults to its highest advertised quality.
    quality ??= mediaUrl == null ? qualities.FirstOrDefault() : qualities
      .Where(q => mediaUrl.EndsWith(q, StringComparison.Ordinal))
      .OrderByDescending(q => q.Length).FirstOrDefault() ?? qualities.FirstOrDefault();
    if (quality != null && !qualities.Contains(quality, StringComparer.Ordinal))
      throw new InvalidDataException($"HDS bootstrap does not advertise quality '{quality}'.");
    if (body.String().Length != 0 && !allowDrm)
      throw new NotSupportedException("HDS DRM bootstrap data; open the presentation with its Adobe Access content key.");
    _ = body.String();

    List<(uint First, uint Count)>? segments = null;
    var segmentTables = body.Byte();
    for (var table = 0; table < segmentTables; ++table) {
      var asrt = body.Box();
      if (asrt.Type != "asrt")
        throw new InvalidDataException("Expected asrt segment run table.");
      var sr = new HdsCursor(asrt.Data);
      var delta = sr.FullBox(update) == 1;
      var names = sr.Strings();
      var entries = new List<(uint First, uint Count)>();
      var segmentCount = sr.Count(8);
      for (var i = 0; i < segmentCount; ++i) {
        var first = sr.UInt32();
        var count = sr.UInt32();
        if (first == 0 || count == 0 || entries.Count > 0 && first <= entries[^1].First)
          throw new InvalidDataException("Invalid asrt segment run.");
        entries.Add((first, count));
      }
      if (entries.Count == 0 || sr.Remaining != 0)
        throw new InvalidDataException("Empty or malformed asrt table.");
      if (names.Length == 0 || quality != null && names.Contains(quality, StringComparer.Ordinal)) {
        if (segments != null)
          throw new InvalidDataException("Overlapping HDS segment quality tables.");
        segments = delta ? _Merge(baseline?.Segments ?? [], entries, static entry => entry.First) : entries;
      }
    }

    List<(uint First, ulong Start, uint Duration, byte Indicator)>? runs = null;
    uint fragmentScale = 0;
    var fragmentTables = body.Byte();
    for (var table = 0; table < fragmentTables; ++table) {
      var afrt = body.Box();
      if (afrt.Type != "afrt")
        throw new InvalidDataException("Expected afrt fragment run table.");
      var fr = new HdsCursor(afrt.Data);
      var delta = fr.FullBox(update) == 1;
      var tableScale = fr.UInt32();
      if (tableScale == 0)
        throw new InvalidDataException("HDS fragment timescale is zero.");
      var names = fr.Strings();
      var entries = new List<(uint First, ulong Start, uint Duration, byte Indicator)>();
      var runCount = fr.Count(16);
      for (var i = 0; i < runCount; ++i) {
        var first = fr.UInt32();
        var start = fr.UInt64();
        var duration = fr.UInt32();
        if (entries.Count > 0 && first <= entries[^1].First)
          throw new InvalidDataException("HDS fragment identifiers must increase, including across discontinuities.");
        var indicator = duration == 0 ? fr.Byte() : (byte)0;
        if (indicator > 3)
          throw new InvalidDataException("Invalid HDS fragment discontinuity indicator.");
        entries.Add((first, start, duration, indicator));
      }
      if (entries.Count == 0 || fr.Remaining != 0)
        throw new InvalidDataException("Empty or malformed afrt table.");
      if (names.Length == 0 || names.Contains(quality, StringComparer.Ordinal)) {
        if (runs != null)
          throw new InvalidDataException("Overlapping HDS fragment quality tables.");
        if (delta && baseline != null && baseline.FragmentScale != tableScale)
          throw new InvalidDataException("HDS fragment table update changes the baseline timescale.");
        runs = delta ? _Merge(baseline?.Runs ?? [], entries, static entry => entry.First) : entries;
        fragmentScale = tableScale;
      }
    }
    if (update && !isolated) {
      // Updates are cumulative relative to the full version, not incremental
      // relative to the last received update (Adobe FLV 10.1 §2.11.2).
      var full = baseline!;
      if (!string.Equals(quality, full.Quality, StringComparison.Ordinal))
        throw new NotSupportedException("HDS update changes the selected quality of the full bootstrap.");
      segments ??= full.Segments;
      if (runs == null) {
        runs = full.Runs;
        fragmentScale = full.FragmentScale;
      }
    }
    if (segments == null || runs == null || body.Remaining != 0)
      throw new InvalidDataException("Missing matching HDS quality run tables or trailing bootstrap data.");
    for (var i = 0; i < runs.Count; ++i)
      if (runs[i].Duration == 0 && (runs[i].Indicator == 0) != (i == runs.Count - 1))
        throw new InvalidDataException("Invalid HDS fragment discontinuity or end marker.");
    return new(version, live, scale, current, qualities, quality, segments, fragmentScale, runs, profile, isolated);
  }

  private static List<T> _Merge<T>(List<T> baseline, List<T> delta, Func<T, uint> key) {
    var entries = baseline.ToDictionary(key);
    foreach (var entry in delta)
      entries[key(entry)] = entry;
    if (entries.Count > _MAX_FRAGMENTS)
      throw new InvalidDataException("HDS updated run table exceeds the supported entry limit.");
    return entries.Values.OrderBy(key).ToList();
  }

  private static HdsBootstrap _Expand(_Snapshot snapshot) {
    var (version, live, scale, current, _, quality, segments, fragmentScale, runs, profile, isolated) = snapshot;
    var clock = (UInt128)current * fragmentScale / scale;
    var fragments = new List<HdsFragment>();
    for (var i = 0; i < runs.Count; ++i) {
      var (first, start, duration, _) = runs[i];
      // A zero-duration run is a gap or end marker, not a downloadable fragment.
      if (duration == 0)
        continue;
      UInt128 count;
      if (i + 1 < runs.Count)
        count = runs[i + 1].First - first;
      else if (segments.Count == 1 && segments[0].Count != uint.MaxValue && !live && current == 0)
        count = segments[0].Count > (uint)fragments.Count ? segments[0].Count - (uint)fragments.Count : 0u;
      else {
        var elapsed = clock > start ? clock - start : 0;
        count = live ? elapsed / duration + 1 : (elapsed + duration - 1) / duration;
        if (count == 0)
          count = 1;
      }
      if (count > (uint)(_MAX_FRAGMENTS - fragments.Count) || count > (UInt128)uint.MaxValue - first + 1)
        throw new InvalidDataException("HDS fragment run exceeds the supported expansion limit.");
      for (uint j = 0; j < (uint)count; ++j) {
        var number = first + j;
        var time = (UInt128)start + (UInt128)j * duration;
        if (time > ulong.MaxValue)
          throw new InvalidDataException("HDS fragment timestamp overflows.");
        fragments.Add(new(_Segment(segments, (uint)fragments.Count), number, (ulong)time, duration));
      }
    }
    if (fragments.Count == 0)
      throw new InvalidDataException("HDS bootstrap contains no media fragments.");

    return new() {
      TimeScale = fragmentScale,
      Fragments = fragments,
      QualityModifier = quality,
      Version = version,
      IsLive = live,
      CurrentMediaTime = current,
      MediaTimeScale = scale,
      Profile = profile,
      IsIsolatedUpdate = isolated,
      GapCount = runs.Count(static run => run.Duration == 0 && run.Indicator != 0),
      IsComplete = runs[^1] is { Duration: 0, Indicator: 0 },
    };
  }

  private static uint _Segment(List<(uint First, uint Count)> runs, uint ordinal) {
    // Segment runs count stored fragments, not the numerical distance from an assumed
    // fragment 1. Naming discontinuities skip identifiers without creating fragments.
    ulong remaining = ordinal;
    for (var i = 0; i < runs.Count; ++i) {
      var (first, count) = runs[i];
      if (i + 1 < runs.Count) {
        var capacity = (ulong)(runs[i + 1].First - first) * count;
        if (remaining >= capacity) {
          remaining -= capacity;
          continue;
        }
      }
      var segment = first + remaining / count;
      if (segment > uint.MaxValue)
        throw new InvalidDataException("HDS segment number overflows.");
      return (uint)segment;
    }
    throw new InvalidDataException("Missing HDS segment run.");
  }

  internal static byte[] Write(IReadOnlyList<HdsFragment> fragments)
    => Write(fragments, (uint)fragments.Count, false, checked(fragments[^1].Timestamp + fragments[^1].Duration), (uint)fragments.Count);

  /// <summary>
  /// A one-segment named-access bootstrap listing <paramref name="fragments"/>: version, live flag
  /// (0x20), CurrentMediaTime and the asrt's fragments per segment as given (FFmpeg's HDS muxer writes
  /// 0xFFFFFFFF there while live and the total fragment count once recorded).
  /// </summary>
  internal static byte[] Write(IReadOnlyList<HdsFragment> fragments, uint version, bool live, ulong currentMediaTime, uint fragmentsPerSegment)
    => Write(fragments, version, live, currentMediaTime, [(1u, fragmentsPerSegment)]);

  /// <summary>As above with an explicit segment run table of (first segment, fragments per segment) entries.</summary>
  internal static byte[] Write(IReadOnlyList<HdsFragment> fragments, uint version, bool live, ulong currentMediaTime, IReadOnlyList<(uint First, uint Count)> segmentRuns) => Build(output => WriteBox(output, "abst", body => {
    WriteUInt32BigEndian(body, 0);
    WriteUInt32BigEndian(body, version);
    body.WriteByte(live ? (byte)0x20 : (byte)0);
    WriteUInt32BigEndian(body, 1000);
    WriteUInt64BigEndian(body, currentMediaTime);
    WriteUInt64BigEndian(body, 0);
    body.Write(new byte[5]); // movie identifier, servers, qualities, DRM and metadata
    body.WriteByte(1);
    WriteBox(body, "asrt", table => {
      WriteUInt32BigEndian(table, 0);
      table.WriteByte(0);
      WriteUInt32BigEndian(table, (uint)segmentRuns.Count);
      foreach (var (first, count) in segmentRuns) {
        WriteUInt32BigEndian(table, first);
        WriteUInt32BigEndian(table, count);
      }
    });
    body.WriteByte(1);
    WriteBox(body, "afrt", table => {
      WriteUInt32BigEndian(table, 0);
      WriteUInt32BigEndian(table, 1000);
      table.WriteByte(0);
      WriteUInt32BigEndian(table, (uint)fragments.Count);
      foreach (var fragment in fragments) {
        WriteUInt32BigEndian(table, fragment.Number);
        WriteUInt64BigEndian(table, fragment.Timestamp);
        WriteUInt32BigEndian(table, fragment.Duration);
      }
    });
  }));
}

/// <summary>Bounds-checked cursor for the HDS big-endian wire structures.</summary>
internal ref struct HdsCursor(ReadOnlySpan<byte> data) {
  private ReadOnlySpan<byte> _data = data;
  internal readonly int Remaining => this._data.Length;
  internal ReadOnlySpan<byte> Take(int length) {
    if (length < 0 || length > this.Remaining)
      throw new InvalidDataException("Truncated HDS box or field.");
    var result = this._data[..length];
    this._data = this._data[length..];
    return result;
  }

  internal byte Byte() => this.Take(1)[0];
  internal uint UInt32() => BinaryPrimitives.ReadUInt32BigEndian(this.Take(4));
  internal ulong UInt64() => BinaryPrimitives.ReadUInt64BigEndian(this.Take(8));
  internal string String() {
    var end = this._data.IndexOf((byte)0);
    if (end < 0)
      throw new InvalidDataException("Unterminated HDS string.");
    return Encoding.UTF8.GetString(this.Take(end + 1)[..end]);
  }
  internal string[] Strings() {
    var result = new string[this.Byte()];
    for (var i = 0; i < result.Length; ++i)
      result[i] = this.String();
    return result;
  }
  internal uint FullBox(bool allowUpdate = false) {
    var value = this.UInt32();
    var flags = value & 0xFFFFFF;
    if ((value >> 24) > 1 || flags > (allowUpdate ? 1u : 0u))
      throw new NotSupportedException("HDS unsupported full-box version or update flags.");
    return flags;
  }
  internal int Count(int minimumBytes) {
    var count = this.UInt32();
    if (count > this.Remaining / minimumBytes || count > 1_000_000)
      throw new InvalidDataException("HDS entry count exceeds box size or supported limit.");
    return (int)count;
  }
  internal HdsBox Box() {
    var length = (ulong)this.UInt32();
    var type = Encoding.ASCII.GetString(this.Take(4));
    var header = 8UL;
    if (length == 1) {
      length = this.UInt64();
      header = 16;
    } else if (length == 0)
      length = (ulong)this.Remaining + header;
    if (length < header || length - header > (ulong)this.Remaining)
      throw new InvalidDataException($"Invalid HDS {type} box length.");
    return new(type, this.Take((int)(length - header)));
  }
}

internal readonly ref struct HdsBox(string type, ReadOnlySpan<byte> data) {
  internal string Type { get; } = type;
  internal ReadOnlySpan<byte> Data { get; } = data;
}
