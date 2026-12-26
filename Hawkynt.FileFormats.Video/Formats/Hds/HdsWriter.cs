using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using FileFormat.Core;
using FileFormat.Flv;
using Hawkynt.FileFormats.Video;
using static Hawkynt.FileFormats.Video.ContainerWriterTools;

namespace FileFormat.Hds;

/// <summary>What each named fragment written by <see cref="HdsWriter"/> contains.</summary>
public enum HdsFragmentLayout {
  /// <summary>One <c>mdat</c> of FLV tags, the layout FFmpeg's HDS muxer writes.</summary>
  MediaDataOnly,

  /// <summary>
  /// The full HTTP streaming fragment of Adobe FLV 10.1 Annex C.3: <c>afra</c> (one local entry per
  /// random-access tag), <c>abst</c> (the presentation bootstrap), <c>moof</c> (<c>mfhd</c> with the
  /// fragment number, <c>traf</c> with a <c>tfhd</c> for track 1) and <c>mdat</c>.
  /// </summary>
  Complete,
}

/// <summary>
/// How <see cref="HdsWriter"/> lays out a presentation: the fragment layout and an optional sliding
/// window, as FFmpeg's HDS muxer keeps one with <c>-window_size</c> and <c>-extra_window_size</c>.
/// </summary>
public sealed record HdsWriterOptions {
  /// <summary>What each named fragment contains.</summary>
  public HdsFragmentLayout Layout { get; init; } = HdsFragmentLayout.MediaDataOnly;

  /// <summary>How many of the last fragments the bootstrap lists; 0 lists every fragment.</summary>
  public int WindowSize { get; init; }

  /// <summary>How many fragments before the window are still written as files without being listed (FFmpeg's default is 5).</summary>
  public int ExtraWindowSize { get; init; } = 5;

  /// <summary>
  /// Writes the presentation as a running live stream (F4M <c>streamType</c> live, no duration, abst
  /// live flag, open-ended segment run, CurrentMediaTime at the last fragment's start), the state
  /// FFmpeg's muxer leaves after publishing a fragment; otherwise it is recorded, the state FFmpeg
  /// leaves when it closes.
  /// </summary>
  public bool Live { get; init; }
}

/// <summary>Writes FFmpeg-style named-access HDS with FLV-tag mdat fragments, recorded or as a live window.</summary>
[VerifiedBy(ConformanceOracle.YtDlp)]
public sealed class HdsWriter : IVideoContainerWriter<HdsWriter> {
  private const uint _TARGET_DURATION = 10_000;
  private static readonly XNamespace _NS = "http://ns.adobe.com/f4m/1.0";

  private sealed class _Rendition {
    internal required FlvWriter Writer { get; init; }
    internal required bool HasVideo { get; init; }
    internal int Packets;
  }

  private readonly List<_Rendition> _renditions = [];
  private readonly (int Rendition, int Index)[] _routes;
  private readonly HdsWriterOptions _options;
  private bool _finished;

  private HdsWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata, HdsWriterOptions options) {
    ArgumentNullException.ThrowIfNull(options);
    if (!Enum.IsDefined(options.Layout))
      throw new ArgumentOutOfRangeException(nameof(options), options.Layout, "Unknown HDS fragment layout.");
    if (options.WindowSize < 0 || options.ExtraWindowSize < 0)
      throw new ArgumentOutOfRangeException(nameof(options), "HDS window sizes cannot be negative.");
    this._options = options;
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count == 0)
      throw new ArgumentException("HDS requires at least one audio, video or data stream.", nameof(streams));

    this._routes = new (int, int)[streams.Count];
    var group = new List<MediaStreamInfo>();
    for (var i = 0; i < streams.Count; ++i) {
      var stream = streams[i];
      if (stream.Index != i)
        throw new ArgumentException("HDS streams must be indexed densely from zero.", nameof(streams));
      if (stream.Kind is not (MediaStreamKind.Video or MediaStreamKind.Audio or MediaStreamKind.Data))
        throw new NotSupportedException($"HDS cannot write {stream.Kind} stream {stream.Index} ({stream.Codec}).");
      if (group.Any(s => s.Kind == stream.Kind)) {
        this._Add(group, metadata);
        group.Clear();
      }
      this._routes[i] = (this._renditions.Count, group.Count);
      group.Add(StreamingMedia.Reindex(stream, group.Count));
    }
    this._Add(group, metadata);
  }

  private void _Add(List<MediaStreamInfo> group, VideoMetadata metadata) {
    // FlvWriter retains the stream list; take a snapshot before starting the next rendition.
    this._renditions.Add(new() { Writer = FlvWriter.CreateWithStreamMeasurements(group.ToArray(), metadata), HasVideo = group.Any(s => s.Kind == MediaStreamKind.Video) });
  }

  public static string PrimaryExtension => ".f4m";
  public static string[] FileExtensions => [".f4m", ".f4f"];

  public static HdsWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata, new());

  /// <summary>Writes a recorded presentation whose named fragments use <paramref name="layout"/>.</summary>
  public static HdsWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata, HdsFragmentLayout layout) => new(streams, metadata, new() { Layout = layout });

  /// <summary>Writes a presentation laid out as <paramref name="options"/> says.</summary>
  public static HdsWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata, HdsWriterOptions options) => new(streams, metadata, options);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("HDS writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._routes.Length)
      throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex, "Packet names no HDS stream.");

    var (rendition, index) = this._routes[packet.StreamIndex];
    var target = this._renditions[rendition];
    target.Writer.WritePacket(packet with { StreamIndex = index });
    ++target.Packets;
  }

  /// <summary>A standalone F4F fragment. Use FinishFiles with .f4m for a named-access presentation.</summary>
  public byte[] Finish() {
    if (this._renditions.Count != 1)
      throw new NotSupportedException("A standalone F4F fragment carries only one rendition; write an F4M presentation instead.");
    this._BeginFinish();
    return _Box(this._renditions[0].Writer.Finish()[13..]);
  }

  /// <summary>A standalone .f4f, or an F4M manifest and its named fragment files.</summary>
  public IReadOnlyList<ContainerFile> FinishFiles(string fileName) {
    ArgumentException.ThrowIfNullOrEmpty(fileName);
    if (Path.GetExtension(fileName).Equals(".f4f", StringComparison.OrdinalIgnoreCase))
      return [new(fileName, this.Finish())];

    this._BeginFinish();
    var options = this._options;
    var stem = Path.GetFileNameWithoutExtension(fileName);
    var root = new XElement(_NS + "manifest",
      new XElement(_NS + "id", stem),
      new XElement(_NS + "streamType", options.Live ? "live" : "recorded"),
      new XElement(_NS + "deliveryType", "streaming"));
    var files = new List<ContainerFile>();
    ulong duration = 0;
    for (var i = 0; i < this._renditions.Count; ++i) {
      var rendition = this._renditions[i];
      var flv = rendition.Writer.Finish();
      var (fragments, metadata) = _Cut(flv, rendition.HasVideo);

      // FFmpeg's window: the bootstrap lists the last WindowSize fragments, the files of the
      // ExtraWindowSize before them stay on disk, older ones are removed.
      var total = fragments.Count;
      var listedFrom = options.WindowSize == 0 ? 0 : Math.Max(0, total - options.WindowSize);
      var keptFrom = options.WindowSize == 0 ? 0 : Math.Max(0, total - options.WindowSize - options.ExtraWindowSize);
      var listed = fragments.Skip(listedFrom).Select(f => f.Index).ToArray();
      var last = listed[^1];
      var bootstrap = options.Live
        ? HdsBootstrap.Write(listed, (uint)total, true, last.Timestamp, uint.MaxValue)
        : HdsBootstrap.Write(listed, (uint)total, false, checked(last.Timestamp + last.Duration), (uint)total);

      var prefix = FormattableString.Invariant($"{stem}-stream{i}");
      var bootstrapId = FormattableString.Invariant($"bootstrap{i}");
      root.Add(new XElement(_NS + "bootstrapInfo", new XAttribute("id", bootstrapId), new XAttribute("profile", "named"), Convert.ToBase64String(bootstrap)));

      var end = last.Timestamp + last.Duration;
      duration = Math.Max(duration, end);
      var bytes = fragments.Skip(listedFrom).Sum(f => (long)f.Bytes.Length);
      var span = end - listed[0].Timestamp;
      var bitrate = Math.Max(1L, (long)((UInt128)(ulong)bytes * 8 / Math.Max(1UL, span)));
      var media = new XElement(_NS + "media", new XAttribute("url", Uri.EscapeDataString(prefix)),
        new XAttribute("bootstrapInfoId", bootstrapId), new XAttribute("bitrate", bitrate));
      if (metadata != null)
        media.Add(new XElement(_NS + "metadata", Convert.ToBase64String(metadata)));
      root.Add(media);
      foreach (var fragment in fragments.Skip(keptFrom))
        files.Add(new(FormattableString.Invariant($"{prefix}Seg{fragment.Index.Segment}-Frag{fragment.Index.Number}"),
          options.Layout == HdsFragmentLayout.Complete ? _Complete(fragment.Index, fragment.Bytes, bootstrap, rendition.HasVideo) : fragment.Bytes));
    }

    if (!options.Live)
      root.AddFirst(new XElement(_NS + "duration", (duration / 1000m).ToString(CultureInfo.InvariantCulture)));
    var manifest = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + root);
    files.Insert(0, new(fileName, manifest));
    return files;
  }

  private void _BeginFinish() {
    if (this._finished)
      throw new InvalidOperationException("HDS writer has already been finished.");
    if (this._renditions.Any(r => r.Packets == 0))
      throw new InvalidDataException("Every HDS rendition requires at least one packet.");
    this._finished = true;
  }

  /// <summary>Wraps an mdat-only fragment as afra, abst, moof and mdat (Adobe FLV 10.1 Annex C.3).</summary>
  private static byte[] _Complete(HdsFragment index, byte[] mdat, byte[] bootstrap, bool hasVideo) {
    var access = new List<(uint Time, int Offset)>();
    for (var at = 8; at < mdat.Length;) {
      var size = HdsContainer._TagLength(mdat.AsSpan(at));
      var tag = mdat.AsSpan(at, size);
      var kind = tag[0] & 31;
      var payload = tag[11..^4];
      var random = hasVideo
        ? kind == 9 && payload.Length != 0 && (payload[0] >> 4) == 1 && ((payload[0] & 15) != 7 || payload.Length >= 2 && payload[1] == 1)
        : kind == 8 && payload.Length != 0 && ((payload[0] >> 4) != 10 || payload.Length >= 2 && payload[1] == 1);
      if (random && (hasVideo || access.Count == 0))
        access.Add((_Timestamp(tag), at));
      at += size;
    }

    var movieFragment = Build(output => WriteBox(output, "moof", moof => {
      WriteBox(moof, "mfhd", header => {
        WriteUInt32BigEndian(header, 0);
        WriteUInt32BigEndian(header, index.Number);
      });
      WriteBox(moof, "traf", traf => WriteBox(traf, "tfhd", header => {
        WriteUInt32BigEndian(header, 0);
        WriteUInt32BigEndian(header, 1);
      }));
    }));
    // afra: full box, flags (4-byte IDs and offsets, no global entries), timescale, entries.
    var afraLength = 8 + 4 + 1 + 4 + 4 + access.Count * 12;
    var lead = afraLength + bootstrap.Length + movieFragment.Length;
    return Build(output => {
      WriteBox(output, "afra", afra => {
        WriteUInt32BigEndian(afra, 0);
        afra.WriteByte(0);
        WriteUInt32BigEndian(afra, 1000);
        WriteUInt32BigEndian(afra, (uint)access.Count);
        foreach (var (time, offset) in access) {
          WriteUInt64BigEndian(afra, time);
          WriteUInt32BigEndian(afra, checked((uint)(lead + offset)));
        }
      });
      output.Write(bootstrap);
      output.Write(movieFragment);
      output.Write(mdat);
    });
  }

  private static byte[] _Box(byte[] tags) => Build(output => WriteBox(output, "mdat", body => body.Write(tags)));

  private static uint _Timestamp(ReadOnlySpan<byte> tag)
    => (uint)tag[7] << 24 | (uint)tag[4] << 16 | (uint)tag[5] << 8 | tag[6];

  private static void _Timestamp(Span<byte> tag, uint value) {
    tag[4] = (byte)(value >> 16);
    tag[5] = (byte)(value >> 8);
    tag[6] = (byte)value;
    tag[7] = (byte)(value >> 24);
  }

  private static (List<(HdsFragment Index, byte[] Bytes)> Fragments, byte[]? Metadata) _Cut(byte[] flv, bool hasVideo) {
    var fragments = new List<(HdsFragment, byte[])>();
    var configurations = new List<byte[]>();
    byte[]? metadata = null;
    using var body = new MemoryStream();
    uint start = 0, last = 0, lastDelta = 1;
    var havePackets = false;
    var seenTimestamp = false;
    var haveVideo = false;

    void Flush(uint end) {
      var length = Math.Max(1u, end - start);
      var fragment = new HdsFragment(1, checked((uint)fragments.Count + 1), start, length);
      fragments.Add((fragment, _Box(body.ToArray())));
      body.SetLength(0);
      body.Position = 0;
      havePackets = false;
      haveVideo = false;
    }

    for (var at = 13; at < flv.Length;) {
      var size = HdsContainer._TagLength(flv.AsSpan(at));
      var tag = flv.AsSpan(at, size);
      at += size;
      var kind = tag[0] & 31;
      var payload = tag[11..^4];
      if (kind == 18 && FlvReader.IsMetadata(payload)) {
        metadata ??= payload.ToArray();
        continue;
      }

      if (payload.Length >= 2 && payload[1] == 0 && (kind == 9 && (payload[0] & 15) == 7 || kind == 8 && payload[0] >> 4 == 10)) {
        configurations.Add(tag.ToArray());
        continue;
      }
      var timestamp = _Timestamp(tag);
      var key = kind == 9 && payload.Length > 0 && (payload[0] >> 4) == 1;
      if (seenTimestamp && timestamp < last)
        throw new NotSupportedException("HDS muxing requires packets in nondecreasing decode time within a rendition.");

      if (havePackets && timestamp - start >= _TARGET_DURATION && (key || !hasVideo))
        Flush(timestamp);

      if (!havePackets) {
        start = timestamp;
        foreach (var config in configurations) {
          _Timestamp(config, start);
          body.Write(config);
        }
        havePackets = true;
      }

      if (kind == 9 && !haveVideo) {
        if (!key)
          throw new NotSupportedException("An HDS fragment must start its video on a key frame.");
        haveVideo = true;
      }

      if (seenTimestamp && timestamp > last)
        lastDelta = timestamp - last;
      last = timestamp;
      seenTimestamp = true;
      body.Write(tag);
    }

    if (!havePackets)
      throw new InvalidDataException("HDS rendition contains no media tags.");
    Flush(last + Math.Min(lastDelta, uint.MaxValue - last));
    return (fragments, metadata);
  }
}
