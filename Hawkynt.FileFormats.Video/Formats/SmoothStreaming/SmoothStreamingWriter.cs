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

namespace FileFormat.SmoothStreaming;

/// <summary>How a Smooth Streaming presentation is cut.</summary>
public sealed record SmoothStreamingWriterOptions {

  /// <summary>The defaults: fragments of at least five seconds — FFmpeg's <c>smoothstreaming</c>
  /// muxer's <c>min_fragment_duration</c> default is the same five.</summary>
  public static readonly SmoothStreamingWriterOptions Default = new();

  /// <summary>The duration a fragment is cut at, at the first video key frame on or after it.</summary>
  public double MinFragmentDuration { get; init; } = 5.0;
}

/// <summary>
/// Writes a Microsoft Smooth Streaming presentation (MS-SSTR): one client manifest and, per quality
/// level, a folder of <c>FragmentInfo</c> and <c>Fragments</c> files — each a <c>moof</c> and
/// <c>mdat</c> pair timed by a <c>tfxd</c> fragment extension — at key frames.
/// </summary>
/// <remarks>
/// The layout is the one FFmpeg's LGPL-2.1-or-later <c>libavformat/smoothstreamingenc.c</c> writes:
/// a <c>Manifest</c> beside <c>QualityLevels(bitrate)</c> folders holding
/// <c>FragmentInfo(track=start)</c> and <c>Fragments(track=start)</c> files, every time in ticks of
/// ten million per second — the time scale MS-SSTR counts fragments in and FFmpeg's Smooth Streaming
/// muxer forces. The fragments themselves are written by <see cref="Mp4Writer"/>'s fragment builder in its
/// Smooth Streaming mode: no <c>styp</c>, no <c>tfdt</c>, the clock in the <c>tfxd</c> instead.
/// <para/>
/// <see cref="FinishFiles"/> is the presentation as stored. <see cref="Finish"/> refuses: the
/// manifest's <c>Url</c> is an addressing pattern, not a place any per-fragment data can be inlined
/// into without inventing a convention no client follows, so a Smooth Streaming presentation is a
/// presentation on disk or not at all.
/// </remarks>
public sealed class SmoothStreamingWriter : IVideoContainerWriter<SmoothStreamingWriter> {

  /// <summary>The time scale every fragment time is counted in: MS-SSTR's default, ten million ticks
  /// per second.</summary>
  internal const long TimeScale = SmoothStreamingManifest.DefaultTimeScale;

  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly VideoMetadata _metadata;
  private readonly SmoothStreamingWriterOptions _options;
  private readonly List<CodedPacket> _packets = [];
  private bool _finished;

  /// <summary>One stream cut into its fragments.</summary>
  private sealed record _QualityLevel(
    MediaStreamInfo Stream,
    string FourCC,
    string CodecPrivateDataHex,
    List<(byte[] Moof, byte[] Fragment, long Start, long Duration)> Fragments,
    long Bitrate);

  private SmoothStreamingWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata, SmoothStreamingWriterOptions options) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    ArgumentNullException.ThrowIfNull(options);
    if (streams.Count == 0)
      throw new ArgumentException("A Smooth Streaming presentation needs at least one stream.", nameof(streams));
    if (options.MinFragmentDuration is <= 0 or > 86_400 || !double.IsFinite(options.MinFragmentDuration))
      throw new ArgumentOutOfRangeException(nameof(options), options.MinFragmentDuration, "Fragment duration must be a positive number of seconds.");

    // Every stream becomes a quality level of its own, so each has to be one a fragment can carry:
    // H.264 and VC-1 video, or anything an audio stream can be. Refused by name where it is not.
    foreach (var stream in streams)
      _FourCC(stream);

    this._streams = streams;
    this._metadata = metadata;
    this._options = options;
  }

  public static string PrimaryExtension => ".ismc";

  public static string[] FileExtensions => [".ismc", ".ism", ".isml"];

  public static SmoothStreamingWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata, SmoothStreamingWriterOptions.Default);

  /// <summary>Begins a presentation cut as <paramref name="options"/> asks.</summary>
  public static SmoothStreamingWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata, SmoothStreamingWriterOptions options) => new(streams, metadata, options);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("Smooth Streaming writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Count)
      throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex, "Packet names no declared stream.");

    this._packets.Add(packet);
  }

  /// <summary>
  /// Refused by name. A Smooth Streaming presentation is a manifest plus its fragment files; the
  /// manifest's <c>Url</c> is an addressing pattern with no sanctioned place to inline fragment data,
  /// so there is no honest one-array form. Write the presentation to files instead —
  /// <see cref="FinishFiles"/>, <c>VideoFormatRegistry.MuxToFile</c>, <c>VideoIO.Mux(FileInfo, …)</c>.
  /// </summary>
  public byte[] Finish()
    => throw new NotSupportedException(
      "A Smooth Streaming presentation is stored as a manifest plus its fragment files, which no single array holds: "
      + "the manifest's Url is an addressing pattern, not a reference any per-fragment data can be inlined into. "
      + "Write it to files with FinishFiles, VideoFormatRegistry.MuxToFile or VideoIO.Mux(FileInfo, …).");

  /// <summary>The manifest named <paramref name="fileName"/> and, beside it, every quality level's
  /// <c>QualityLevels(bitrate)</c> folder with its <c>FragmentInfo</c> and <c>Fragments</c> files.</summary>
  public IReadOnlyList<ContainerFile> FinishFiles(string fileName) {
    ArgumentException.ThrowIfNullOrEmpty(fileName);
    var (levels, duration) = this._Cut();

    var manifest = this._BuildManifest(levels, duration);
    var files = new List<ContainerFile> { new(fileName, Encoding.UTF8.GetBytes(manifest)) };
    foreach (var level in levels) {
      var folder = $"QualityLevels({level.Bitrate.ToString(CultureInfo.InvariantCulture)})";
      foreach (var (moof, fragment, start, _) in level.Fragments) {
        var tag = _StreamTypeTag(level.Stream.Kind);
        files.Add(new($"{folder}/FragmentInfo({tag}={start.ToString(CultureInfo.InvariantCulture)})", moof));
        files.Add(new($"{folder}/Fragments({tag}={start.ToString(CultureInfo.InvariantCulture)})", fragment));
      }
    }

    return files;
  }

  // ------------------------------------------------------------------------------------------

  /// <summary>The manifest's codec FourCC for a stream, or a refusal naming the codec.</summary>
  private static string _FourCC(MediaStreamInfo stream) => stream.Codec.ToString() switch {
    "avc1" or "avc3" or "H264" or "X264" or "DAVC" or "VSSH" => "H264",
    "WMV3" or "WMV9" or "WVC1" or "WMVA" => "WVC1",
    "mp4a" or "AAC" => "AACL",
    _ => throw new NotSupportedException(
      $"Smooth Streaming carries H.264, VC-1 or AAC audio; stream {stream.Index} is codec '{stream.Codec}', which is refused by name."),
  };

  /// <summary>The stream type tag a fragment file's name carries: <c>video</c> or <c>audio</c>.</summary>
  private static string _StreamTypeTag(MediaStreamKind kind) => kind switch {
    MediaStreamKind.Video => "video",
    MediaStreamKind.Audio => "audio",
    _ => "video",
  };

  /// <summary>Cuts every stream at the same instants and writes each as a run of ISM fragments.</summary>
  private (List<_QualityLevel> Levels, long Duration) _Cut() {
    if (this._finished)
      throw new InvalidOperationException("Smooth Streaming writer has already been finished.");
    if (this._packets.Count == 0)
      throw new InvalidDataException("A Smooth Streaming presentation needs at least one packet.");
    this._finished = true;

    var times = this._packets.Select(p => StreamingMedia._Seconds(p, this._streams)).ToArray();
    for (var i = 0; i < times.Length; ++i)
      if (!double.IsFinite(times[i]))
        times[i] = i == 0 ? 0 : times[i - 1];

    // The cut instants, from the first video stream's key frames, or from any packet without video —
    // the same rule FFmpeg's muxer applies, at the same five-second default.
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

      if (times[i] - last.Value >= this._options.MinFragmentDuration - 1e-9) {
        cuts.Add(times[i]);
        last = times[i];
      }
    }

    var levels = new List<_QualityLevel>(this._streams.Count);
    var duration = 0L;
    for (var s = 0; s < this._streams.Count; ++s) {
      var stream = this._streams[s];
      var fourCC = _FourCC(stream);
      var own = new List<CodedPacket>();
      var ownTimes = new List<double>();
      for (var i = 0; i < this._packets.Count; ++i)
        if (this._packets[i].StreamIndex == s) {
          own.Add(this._packets[i] with { StreamIndex = 0 });
          ownTimes.Add(times[i]);
        }

      // ISM counts in ticks of ten million; the packet timestamps are rescaled into them and the
      // stream restated on that clock, so the fragment builder's own mapping is the identity.
      var (rescaledStream, rescaledPackets) = _Rescale(stream, own);
      var builder = new Mp4Writer.FragmentBuilder([rescaledStream], this._metadata, rescaledPackets);
      var fragments = new List<(byte[] Moof, byte[] Fragment, long Start, long Duration)>();
      var bytes = 0L;
      var start = 0;
      for (var c = 0; c <= cuts.Count && start < own.Count; ++c) {
        var stop = start;
        while (stop < own.Count && (c == cuts.Count || ownTimes[stop] < cuts[c] - 1e-9))
          ++stop;
        if (stop == start)
          continue;

        var indices = Enumerable.Range(start, stop - start).ToList();
        var (moof, mdat) = builder.MediaFragment(checked((uint)fragments.Count + 1), indices);
        var fragmentStart = builder.DecodeTime(start);
        var fragmentEnd = stop < own.Count ? builder.DecodeTime(stop) : builder.DecodeTime(stop - 1) + builder.Duration(stop - 1);
        var fragmentDuration = Math.Max(1, fragmentEnd - fragmentStart);
        fragments.Add((moof, Concat(moof, mdat), fragmentStart, fragmentDuration));
        bytes += moof.Length + mdat.Length;
        start = stop;
      }

      if (fragments.Count != 0) {
        var (_, _, lastStart, lastDuration) = fragments[^1];
        duration = Math.Max(duration, lastStart + lastDuration);
      }

      // The bitrate FFmpeg's muxer states is the first fragment's: its bytes over its duration. The
      // quality level's folder is named after it, so it is known before a single fragment is written.
      var bitrate = fragments.Count == 0
        ? 0
        : (long)Math.Ceiling(fragments[0] switch { var f when f.Item2.Length > 0 => (double)f.Item2.Length * 8 * TimeScale / f.Item4, _ => 0 });
      if (bitrate <= 0)
        bitrate = 1;

      levels.Add(new(this._streams[s], fourCC, _PrivateDataHex(stream, fourCC), fragments, bitrate));
    }

    return (levels, duration);
  }

  /// <summary>One stream's packets with their timestamps rescaled into ticks of ten million, and the
  /// stream restated on that clock.</summary>
  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Rescale(MediaStreamInfo stream, List<CodedPacket> packets) {
    var from = stream.TimeBase;
    if (from.IsKnown && ContainerWriterTools.UnitsPerSecond(from) == TimeScale)
      return (StreamingMedia.Reindex(stream, 0), packets);

    var rescaled = new List<CodedPacket>(packets.Count);
    foreach (var packet in packets) {
      rescaled.Add(packet with {
        PresentationTimestamp = packet.PresentationTimestamp is { } pts ? _ToTicks(pts, from) : null,
        DecodeTimestamp = packet.DecodeTimestamp is { } dts ? _ToTicks(dts, from) : null,
        Duration = packet.Duration is { } duration ? _ToTicks(duration, from) : null,
      });
    }

    var restated = new MediaStreamInfo {
      Index = 0,
      Kind = stream.Kind,
      Codec = stream.Codec,
      Handler = stream.Handler,
      CodecId = stream.CodecId,
      TimeBase = new Rational(1, TimeScale),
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
    return (restated, rescaled);
  }

  /// <summary>One timestamp from the stream's time base into ticks, rounded to the nearest tick —
  /// truncation would drift a whole tick early on every negative timestamp a B-picture stream carries.</summary>
  private static long _ToTicks(long value, Rational from) {
    if (!from.IsKnown)
      return value * TimeScale;

    var numerator = (Int128)value * from.Numerator * TimeScale;
    var denominator = (Int128)from.Denominator;
    var quotient = numerator / denominator;
    var remainder = numerator - quotient * denominator;
    if (remainder * 2 >= denominator)
      ++quotient;
    else if (remainder * 2 <= -denominator)
      --quotient;

    return checked((long)quotient);
  }

  /// <summary>The codec private data as the manifest's hex field: an H.264 stream's parameter sets
  /// as an Annex B byte stream, FFmpeg's own form; every other codec's as it is.</summary>
  private static string _PrivateDataHex(MediaStreamInfo stream, string fourCC) {
    var data = stream.CodecPrivateData.Span;
    if (data.Length == 0)
      return string.Empty;

    if (fourCC == "H264")
      data = SmoothStreamingCodecData.AvcCToAnnexB(data);

    return Convert.ToHexString(data).ToLowerInvariant();
  }

  private static byte[] Concat(byte[] first, byte[] second) {
    var result = new byte[first.Length + second.Length];
    first.CopyTo(result, 0);
    second.CopyTo(result, first.Length);
    return result;
  }

  private string _BuildManifest(List<_QualityLevel> levels, long duration) {
    var root = new XElement(SmoothStreamingManifest.Root,
      new XAttribute("MajorVersion", 2),
      new XAttribute("MinorVersion", 0),
      new XAttribute("Duration", duration.ToString(CultureInfo.InvariantCulture)));

    foreach (var level in levels) {
      var stream = level.Stream;
      var type = _StreamTypeTag(stream.Kind);
      var index = new XElement(SmoothStreamingStreamIndex.Element,
        new XAttribute("Type", type),
        new XAttribute("QualityLevels", 1),
        new XAttribute("Chunks", level.Fragments.Count),
        new XAttribute("Url", $"QualityLevels({{bitrate}})/Fragments({type}={{start time}})"));

      var qualityLevel = new XElement(SmoothStreamingQualityLevel.Element,
        new XAttribute("Index", 0),
        new XAttribute("Bitrate", level.Bitrate.ToString(CultureInfo.InvariantCulture)),
        new XAttribute("FourCC", level.FourCC));
      if (stream.Kind == MediaStreamKind.Video) {
        qualityLevel.Add(new XAttribute("MaxWidth", Math.Max(stream.Width, 0)));
        qualityLevel.Add(new XAttribute("MaxHeight", Math.Max(stream.Height, 0)));
      } else {
        qualityLevel.Add(new XAttribute("SamplingRate", stream.SampleRate > 0 ? stream.SampleRate.ToString(CultureInfo.InvariantCulture) : "0"));
        qualityLevel.Add(new XAttribute("Channels", Math.Max(stream.Channels, 0)));
        qualityLevel.Add(new XAttribute("BitsPerSample", stream.BitsPerSample > 0 ? stream.BitsPerSample.ToString(CultureInfo.InvariantCulture) : "16"));
        qualityLevel.Add(new XAttribute("PacketSize", 0));
        var audioTag = level.FourCC switch {
          "AACL" => 255,
          "WMAP" => 354,
          "MP3" => 85,
          "PCM" => 1,
          _ => 65534,
        };
        qualityLevel.Add(new XAttribute("AudioTag", audioTag.ToString(CultureInfo.InvariantCulture)));
      }

      if (level.CodecPrivateDataHex.Length != 0)
        qualityLevel.Add(new XAttribute("CodecPrivateData", level.CodecPrivateDataHex));
      index.Add(qualityLevel);

      // Every fragment states its number, its start and its duration: start-time coding with the
      // duration stated too, which MS-SSTR permits and which keeps the manifest's timeline and the
      // fragment files' own times in agreement without a client counting anything.
      var number = 0;
      foreach (var (_, _, start, fragmentDuration) in level.Fragments) {
        index.Add(new XElement(SmoothStreamingChunk.Element,
          new XAttribute("n", number.ToString(CultureInfo.InvariantCulture)),
          new XAttribute("t", start.ToString(CultureInfo.InvariantCulture)),
          new XAttribute("d", fragmentDuration.ToString(CultureInfo.InvariantCulture))));
        ++number;
      }

      root.Add(index);
    }

    return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + root.ToString() + "\n";
  }
}