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

/// <summary>Adobe named-access bootstrap information.</summary>
public sealed class HdsBootstrap {
  private const int _MAX_FRAGMENTS = 1_000_000;
  public required uint TimeScale { get; init; }
  public string? QualityModifier { get; init; }
  public required IReadOnlyList<HdsFragment> Fragments { get; init; }

  public static HdsBootstrap Parse(ReadOnlySpan<byte> bytes) => _Parse(bytes, null, null);

  /// <summary>Selects the run tables for a named quality modifier, or the first advertised quality.</summary>
  public static HdsBootstrap Parse(ReadOnlySpan<byte> bytes, string? quality) => _Parse(bytes, quality, null);

  internal static HdsBootstrap ForMedia(ReadOnlySpan<byte> bytes, string mediaUrl) => _Parse(bytes, null, mediaUrl);

  private static HdsBootstrap _Parse(ReadOnlySpan<byte> bytes, string? quality, string? mediaUrl) {
    var source = new HdsCursor(bytes);
    var box = source.Box();
    if (box.Type != "abst" || source.Remaining != 0)
      throw new InvalidDataException("Expected a single abst bootstrap box.");
    var body = new HdsCursor(box.Data);
    body.FullBox();
    _ = body.UInt32();
    var flags = body.Byte();
    if ((flags & 0xC0) != 0)
      throw new NotSupportedException("HDS range-access or reserved bootstrap profile.");
    if ((flags & 0x10) != 0)
      throw new NotSupportedException("HDS bootstrap update requires an earlier full bootstrap.");
    var live = (flags & 0x20) != 0;
    var scale = body.UInt32();
    if (scale == 0)
      throw new InvalidDataException("HDS bootstrap timescale is zero.");
    var current = body.UInt64();
    _ = body.UInt64();
    _ = body.String();
    body.Strings();
    var qualities = body.Strings();
    // F4M media URLs already name a rendition. Choose its advertised modifier when
    // possible; a standalone bootstrap defaults to its highest advertised quality.
    quality ??= mediaUrl == null ? qualities.FirstOrDefault() : qualities
      .Where(q => mediaUrl.EndsWith(q, StringComparison.Ordinal))
      .OrderByDescending(q => q.Length).FirstOrDefault() ?? qualities.FirstOrDefault();
    if (quality != null && !qualities.Contains(quality, StringComparer.Ordinal))
      throw new InvalidDataException($"HDS bootstrap does not advertise quality '{quality}'.");
    if (body.String().Length != 0)
      throw new NotSupportedException("HDS DRM bootstrap data.");
    _ = body.String();

    List<(uint First, uint Count)>? segments = null;
    var segmentTables = body.Byte();
    for (var table = 0; table < segmentTables; ++table) {
      var asrt = body.Box();
      if (asrt.Type != "asrt")
        throw new InvalidDataException("Expected asrt segment run table.");
      var sr = new HdsCursor(asrt.Data);
      sr.FullBox();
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
        segments = entries;
      }
    }

    List<(uint First, ulong Start, uint Duration)>? runs = null;
    uint fragmentScale = 0;
    var fragmentTables = body.Byte();
    for (var table = 0; table < fragmentTables; ++table) {
      var afrt = body.Box();
      if (afrt.Type != "afrt")
        throw new InvalidDataException("Expected afrt fragment run table.");
      var fr = new HdsCursor(afrt.Data);
      fr.FullBox();
      var tableScale = fr.UInt32();
      if (tableScale == 0)
        throw new InvalidDataException("HDS fragment timescale is zero.");
      var names = fr.Strings();
      var entries = new List<(uint First, ulong Start, uint Duration)>();
      var runCount = fr.Count(16);
      for (var i = 0; i < runCount; ++i) {
        var first = fr.UInt32();
        var start = fr.UInt64();
        var duration = fr.UInt32();
        if (first == 0 || entries.Count > 0 && first <= entries[^1].First)
          throw new InvalidDataException("Invalid afrt fragment run number.");
        if (duration == 0) {
          var indicator = fr.Byte();
          if (indicator > 3 || (indicator == 0) != (i == runCount - 1))
            throw new InvalidDataException("Invalid HDS fragment discontinuity or end marker.");
        }
        entries.Add((first, start, duration));
      }
      if (entries.Count == 0 || fr.Remaining != 0)
        throw new InvalidDataException("Empty or malformed afrt table.");
      if (names.Length == 0 || names.Contains(quality, StringComparer.Ordinal)) {
        if (runs != null)
          throw new InvalidDataException("Overlapping HDS fragment quality tables.");
        runs = entries;
        fragmentScale = tableScale;
      }
    }
    if (segments == null || runs == null || body.Remaining != 0)
      throw new InvalidDataException("Missing matching HDS quality run tables or trailing bootstrap data.");

    var clock = (UInt128)current * fragmentScale / scale;
    var fragments = new List<HdsFragment>();
    for (var i = 0; i < runs.Count; ++i) {
      var (first, start, duration) = runs[i];
      // A zero-duration run is a gap or end marker, not a downloadable fragment.
      if (duration == 0)
        continue;
      UInt128 count;
      if (i + 1 < runs.Count)
        count = runs[i + 1].First - first;
      else if (segments.Count == 1 && segments[0].First == 1 && segments[0].Count != uint.MaxValue && !live && current == 0)
        count = segments[0].Count >= first ? segments[0].Count - first + 1u : 0u;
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
        fragments.Add(new(_Segment(segments, number), number, (ulong)time, duration));
      }
    }
    if (fragments.Count == 0)
      throw new InvalidDataException("HDS bootstrap contains no media fragments.");

    return new() { TimeScale = fragmentScale, Fragments = fragments, QualityModifier = quality };
  }

  private static uint _Segment(List<(uint First, uint Count)> runs, uint fragment) {
    ulong remaining = fragment - 1UL;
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

  internal static byte[] Write(IReadOnlyList<HdsFragment> fragments) => Build(output => WriteBox(output, "abst", body => {
    WriteUInt32BigEndian(body, 0);
    WriteUInt32BigEndian(body, (uint)fragments.Count);
    body.WriteByte(0);
    WriteUInt32BigEndian(body, 1000);
    WriteUInt64BigEndian(body, checked(fragments[^1].Timestamp + fragments[^1].Duration));
    WriteUInt64BigEndian(body, 0);
    body.Write(new byte[5]); // movie identifier, servers, qualities, DRM and metadata
    body.WriteByte(1);
    WriteBox(body, "asrt", table => {
      WriteUInt32BigEndian(table, 0);
      table.WriteByte(0);
      WriteUInt32BigEndian(table, 1);
      WriteUInt32BigEndian(table, 1);
      WriteUInt32BigEndian(table, (uint)fragments.Count);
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
  internal void FullBox() {
    var value = this.UInt32();
    if ((value >> 24) > 1 || (value & 0xFFFFFF) != 0)
      throw new NotSupportedException("HDS unsupported full-box version or update flags.");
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
