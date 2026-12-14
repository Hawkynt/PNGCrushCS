using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Mp4;
using Hawkynt.FileFormats.Video;

namespace FileFormat.SmoothStreaming;

/// <summary>
/// A Microsoft Smooth Streaming presentation (MS-SSTR): a client manifest and the PIFF fragments it
/// addresses — one <c>moof</c> and <c>mdat</c> pair per fragment per quality level, timed by a
/// <c>tfxd</c> fragment extension — demuxed as one film.
/// </summary>
/// <remarks>
/// The manifest states the film; the fragment files hold it. A stream's fragments are found through
/// its <c>Url</c> pattern and the <c>c</c> timeline: the files are enumerated from the folder the
/// manifest lives in and matched by the times they state, because the pattern's implied times and
/// the files on disk can disagree — FFmpeg names a fragment by its first presentation time while
/// coding the timeline from zero, and a strict client would ask for files that were never written.
/// Each fragment's samples are read from its <c>trun</c> against its <c>tfhd</c>, and its clock from
/// the <c>tfxd</c> extension's absolute timestamp when it carries one, continuing from the previous
/// fragment when it does not.
/// <para/>
/// A <c>Protection</c> element makes the presentation encrypted: the packets are passed through as
/// the ciphertext they are and no decoder is offered them. Local only: fragment files are read from
/// the manifest's folder and <c>data:</c> URIs, never fetched from a network; a live manifest is
/// read once, as far as its listed fragments go, and never refreshed.
/// </remarks>
[FormatDetectionPriority(60)]
[FormatMimeType("application/vnd.ms-sstr+xml")]
public sealed class SmoothStreamingContainer : IVideoContainerReader<SmoothStreamingContainer> {

  private readonly Lazy<(MediaStreamInfo[] Streams, List<_Track> Tracks)> _opened;

  /// <summary>One quality level's fragments, gathered and walked as one timeline.</summary>
  private sealed record _Track(SmoothStreamingStreamIndex Index, SmoothStreamingQualityLevel Level, int FirstStream, long FirstStart);

  private SmoothStreamingContainer(string text, string? location) {
    this.Manifest = SmoothStreamingManifest.Parse(text, location);
    this.Location = location;
    this._opened = new(() => this._Open());
  }

  /// <summary>The parsed client manifest.</summary>
  public SmoothStreamingManifest Manifest { get; }

  /// <summary>The manifest's absolute URI, or <c>null</c> when it was handed over as bytes.</summary>
  public string? Location { get; }

  /// <summary>Whether the manifest states any content protection.</summary>
  public bool IsEncrypted => this.Manifest.IsEncrypted;

  public static string PrimaryExtension => ".ismc";

  public static string[] FileExtensions => [".ismc", ".ism", ".isml"];

  /// <summary>An XML document whose root is <c>SmoothStreamingMedia</c>.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    var span = header.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? header[3..] : header;
    var first = 0;
    while (first < span.Length && span[first] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
      ++first;
    if (first >= span.Length || span[first] != '<')
      return false;

    return SmoothStreamingManifest.LooksLikeManifest(span) ? true : null;
  }

  public static SmoothStreamingContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  /// <summary>Opens a client manifest from its bytes; only absolute references can be followed.</summary>
  public static SmoothStreamingContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(_Text(data), null);
  }

  /// <summary>Opens a client manifest file, resolving its fragment references against the folder it is in.</summary>
  public static SmoothStreamingContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Smooth Streaming manifest not found.", file.FullName);

    return new(_Text(File.ReadAllBytes(file.FullName)), ManifestResources.BaseOf(file));
  }

  /// <summary>The manifest with its fragment references made absolute, so its bytes still lead to the fragments beside the file.</summary>
  public static byte[] ReadSelfContained(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    var text = _Text(File.ReadAllBytes(file.FullName));
    var document = System.Xml.Linq.XDocument.Parse(text);
    var root = document.Root!;
    foreach (var element in root.Elements()) {
      if (element.Name.LocalName != SmoothStreamingStreamIndex.Element)
        continue;

      if (element.Attribute("Url") is { } url)
        url.Value = ManifestResources.Resolve(url.Value, ManifestResources.BaseOf(file));
    }

    return Encoding.UTF8.GetBytes(document.ToString());
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(SmoothStreamingContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._opened.Value.Streams;
  }

  /// <summary>Every packet of every quality level, interleaved by decode time.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(SmoothStreamingContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Walk(startSeconds: null);
  }

  /// <summary>
  /// The packets from the fragment holding <paramref name="seconds"/> on, found through the timeline
  /// the manifest's <c>c</c> elements state — or through the fragments on disk where they disagree —
  /// starting at a key frame.
  /// </summary>
  public static IEnumerable<CodedPacket> ReadPacketsFrom(SmoothStreamingContainer container, double seconds) {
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

  public static VideoMetadata Metadata(SmoothStreamingContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var streams = container._opened.Value.Streams;
    var seconds = container.Manifest.Seconds;
    return new() {
      Duration = seconds is > 0 ? TimeSpan.FromSeconds(seconds.Value) : null,
      Streams = streams.Select(static s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec, s.Language, s.Name)).ToArray(),
    };
  }

  // ------------------------------------------------------------------------------------------

  private static string _Text(byte[] data) {
    var text = Encoding.UTF8.GetString(data);
    return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
  }

  private (MediaStreamInfo[] Streams, List<_Track> Tracks) _Open() {
    var streams = new List<MediaStreamInfo>();
    var tracks = new List<_Track>();
    foreach (var index in this.Manifest.StreamIndices) {
      var level = index.QualityLevels.Count == 0
        ? throw new InvalidDataException($"The {index.Type} StreamIndex states no QualityLevel.")
        : index.QualityLevels[0];

      var described = _Describe(index, level);
      var reindexed = StreamingMedia.Reindex(described, streams.Count, index.Language, index.Name);
      streams.Add(this.Manifest.IsEncrypted ? _Encrypted(reindexed) : reindexed);

      var fragments = _Fragments(index);
      tracks.Add(new(index, level, streams.Count - 1, fragments.Count == 0 ? 0 : fragments[0].Start));
    }

    return ([.. streams], tracks);
  }

  /// <summary>The stream description a quality level states: codec tag, geometry, audio fields and
  /// the codec's out-of-band configuration, converted to what this package's decoders take.</summary>
  private static MediaStreamInfo _Describe(SmoothStreamingStreamIndex index, SmoothStreamingQualityLevel level) {
    var kind = index.Type switch {
      "video" => MediaStreamKind.Video,
      "audio" => MediaStreamKind.Audio,
      "text" => MediaStreamKind.Subtitle,
      _ => MediaStreamKind.Data,
    };

    var codec = _CodecTag(level.FourCC);
    var privateData = _PrivateData(level, codec);
    return new MediaStreamInfo {
      Index = 0,
      Kind = kind,
      Codec = codec,
      CodecId = level.FourCC,
      TimeBase = new Rational(1, index.TimeScale > 0 ? index.TimeScale : SmoothStreamingManifest.DefaultTimeScale),
      Width = kind == MediaStreamKind.Video ? Math.Max(level.MaxWidth, index.MaxWidth) : 0,
      Height = kind == MediaStreamKind.Video ? Math.Max(level.MaxHeight, index.MaxHeight) : 0,
      SampleRate = level.SamplingRate > 0 ? (int)level.SamplingRate : 0,
      Channels = level.Channels,
      BitsPerSample = level.BitsPerSample,
      CodecPrivateData = privateData,
      Language = index.Language,
      Name = index.Name,
    };
  }

  /// <summary>The package's codec tag for a manifest FourCC. The ones this package decodes map to
  /// their own tags; anything else is carried as the code itself, opaque, and refused only at decode
  /// time — never silently dropped.</summary>
  private static CodecTag _CodecTag(string fourCC) => fourCC.ToUpperInvariant() switch {
    "H264" => CodecTag.FromCharacters("H264"),
    "WVC1" => CodecTag.FromCharacters("WVC1"),
    _ => CodecTag.FromCharacters(fourCC.Length == 4 ? fourCC : fourCC.PadRight(4)[..4]),
  };

  /// <summary>The codec's configuration as this package's decoders take it. FFmpeg writes an H.264
  /// stream's parameter sets as an Annex B byte stream; the decoder here wants an
  /// <c>AVCDecoderConfigurationRecord</c>, so the two are converted. Every other codec's private
  /// data is the manifest's bytes as they are.</summary>
  private static byte[] _PrivateData(SmoothStreamingQualityLevel level, CodecTag codec) {
    if (level.CodecPrivateData.Length == 0)
      return [];

    if (codec.EqualsIgnoringCase(CodecTag.FromCharacters("H264")))
      return SmoothStreamingCodecData.AnnexBToAvcC(level.CodecPrivateData);

    return level.CodecPrivateData;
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

  // ------------------------------------------------------------------------------------------
  // Fragment addressing
  // ------------------------------------------------------------------------------------------

  /// <summary>One fragment file pair as found on disk: its times, its bytes and where they came from.</summary>
  private sealed record _Fragment(long Start, long Duration, string Uri);

  /// <summary>The fragments of one stream index, in start-time order.</summary>
  /// <remarks>
  /// Found by enumeration, not by resolving the <c>Url</c> pattern: the pattern names files by the
  /// times the manifest's timeline implies, and a manifest's timeline and its files can disagree —
  /// FFmpeg codes the timeline from zero while naming each fragment by its first presentation time,
  /// so the files the pattern implies were never written. What is on disk, in the
  /// <c>QualityLevels(bitrate)</c> folder beside the manifest, is what the film is; the times are
  /// read back out of the fragment files' own <c>tfxd</c> extensions where they carry one.
  /// </remarks>
  private List<_Fragment> _Fragments(SmoothStreamingStreamIndex index) {
    var fragments = new List<_Fragment>();
    if (this.Location is not { } location) {
      // Handed over as bytes with no location: the manifest's own timeline is all there is, and the
      // fragments it states inline (ManifestOutput) are the only ones readable.
      foreach (var chunk in index.Chunks) {
        if (chunk.Samples is { } samples && samples.Values.FirstOrDefault() is { } data)
          fragments.Add(new(chunk.Start, chunk.Duration, ManifestResources.DataUri("application/octet-stream", data)));
      }

      return fragments;
    }

    var baseUri = new Uri(location);
    var folder = Path.GetDirectoryName(baseUri.LocalPath);
    if (string.IsNullOrEmpty(folder))
      return fragments;

    // The QualityLevels folders beside the manifest; each holds one rendition's FragmentInfo and
    // Fragments files. The manifest's own quality levels name the folder through their bitrate, but
    // the enumeration does not depend on that agreement.
    foreach (var directory in Directory.EnumerateDirectories(folder, "QualityLevels(*)", SearchOption.TopDirectoryOnly)
                   .OrderBy(static d => d, StringComparer.Ordinal)) {
      foreach (var file in Directory.EnumerateFiles(directory, "Fragments(*", SearchOption.TopDirectoryOnly)
                     .OrderBy(static f => f, StringComparer.Ordinal)) {
        var name = Path.GetFileNameWithoutExtension(file);
        var open = name.IndexOf('(');
        var close = name.LastIndexOf(')');
        if (open < 0 || close <= open)
          continue;

        // The parenthesised part is "<type>=<start time>" — Fragments(video=800000) — and the start
        // is what follows the '='.
        var inside = name[(open + 1)..close];
        var equals = inside.IndexOf('=');
        if (!long.TryParse(equals >= 0 ? inside[(equals + 1)..] : inside, out var start))
          continue;

        var duration = _FragmentDuration(index, start);
        fragments.Add(new(start, duration, new Uri(file).AbsoluteUri));
      }
    }

    return [.. fragments.OrderBy(static f => f.Start)];
  }

  /// <summary>A fragment's stated duration from the manifest's timeline: the <c>c</c> element whose
  /// start matches, or the gap to the next one, or the manifest's duration less the start.</summary>
  private long _FragmentDuration(SmoothStreamingStreamIndex index, long start) {
    foreach (var chunk in index.Chunks) {
      if (chunk.Start == start)
        return chunk.Duration;
    }

    var next = index.Chunks.Where(c => c.Start > start).Select(static c => c.Start).DefaultIfEmpty(long.MaxValue).Min();
    return next == long.MaxValue ? Math.Max(0, this.Manifest.Duration - start) : next - start;
  }

  // ------------------------------------------------------------------------------------------
  // Walking
  // ------------------------------------------------------------------------------------------

  private IEnumerable<CodedPacket> _Walk(double? startSeconds) {
    var (streams, tracks) = this._opened.Value;
    var parts = new List<(int, IReadOnlyList<MediaStreamInfo>, Func<IEnumerable<CodedPacket>>)>();

    foreach (var track in tracks) {
      var local = new[] { streams[track.FirstStream] };
      parts.Add((track.FirstStream, local, () => this._TrackPackets(track, startSeconds)));
    }

    return StreamingMedia.Interleave(parts);
  }

  private IEnumerable<CodedPacket> _TrackPackets(_Track track, double? startSeconds) {
    var fragments = _Fragments(track.Index);
    if (fragments.Count == 0) {
      // Nothing on disk and nothing inline: the manifest's timeline is all there is to say about the
      // film, and there are no packets to walk.
      yield break;
    }

    // The fragment holding the seek point, found through the fragments' own times.
    var first = 0;
    if (startSeconds is { } seconds) {
      var timeScale = track.Index.TimeScale > 0 ? track.Index.TimeScale : SmoothStreamingManifest.DefaultTimeScale;
      for (var i = fragments.Count - 1; i >= 0; --i) {
        if ((double)fragments[i].Start / timeScale <= seconds + 1e-9) {
          first = i;
          break;
        }
      }
    }

    // The fragments are gathered end to end and read as one fragmented movie: each fragment's trun
    // states its sample offsets against its own moof, whose offset in the gathered bytes is where
    // those samples live, and the tfxd of each fragment — or, where it carries none, the decode time
    // the previous fragment ended at — sets its samples' clock.
    using var buffer = new MemoryStream();
    for (var i = first; i < fragments.Count; ++i)
      buffer.Write(ManifestResources.Fetch(fragments[i].Uri));

    var file = buffer.ToArray();
    var samples = _ReadFragments(file);
    foreach (var sample in samples) {
      yield return new CodedPacket(
        track.FirstStream,
        file.AsMemory(sample.Offset, sample.Size),
        sample.PresentationTimestamp,
        sample.DecodeTimestamp,
        sample.Duration,
        sample.Sync);
    }
  }

  /// <summary>One sample as read out of a fragment file.</summary>
  private readonly record struct _Sample(int Offset, int Size, long DecodeTimestamp, long PresentationTimestamp, long Duration, bool Sync);

  /// <summary>
  /// Reads every sample of every <c>moof</c> in the gathered fragment bytes, in storage order.
  /// </summary>
  /// <remarks>
  /// The rules are the movie-fragment ones FFmpeg's <c>mov.c</c> applies and this package's MP4
  /// fragment reader already follows — <c>tfhd</c>'s base choice, <c>trun</c>'s per-sample fields and
  /// damage checks — with one Smooth Streaming addition: the clock of a fragment comes from its
  /// <c>tfxd</c> extension's absolute timestamp, the first sample's presentation time, less that
  /// sample's composition offset; a fragment with no <c>tfxd</c> continues where the previous one's
  /// samples ended. The <c>tfxd</c> is scanned for wherever the <c>moof</c> holds it — inside the
  /// <c>traf</c> as FFmpeg writes it, or after it.
  /// </remarks>
  private static List<_Sample> _ReadFragments(byte[] file) {
    var result = new List<_Sample>();
    var memory = file.AsMemory();
    var fragment = 0;
    var next = 0L;
    foreach (var moof in BoxScanner.Walk(memory, 0, file.Length)) {
      if (moof.Type != _Moof)
        continue;

      // Where this fragment's samples' clock starts: its tfxd when it carries one, and otherwise
      // the decode time the previous fragment's samples ended at.
      long? baseDecodeTime = null;
      foreach (var box in _Descend(memory, moof)) {
        if (box.Type == _Uuid && _IsTfxd(box.Body.Span)) {
          baseDecodeTime = _TfxdStart(box.Body.Span);
          break;
        }
      }

      ++fragment;
      foreach (var traf in BoxScanner.Children(memory, moof)) {
        if (traf.Type != _Traf)
          continue;

        foreach (var run in BoxScanner.Children(memory, traf)) {
          if (run.Type != _Trun)
            continue;

          var (samples, decodeTime) = _ReadRun(memory, run, moof, baseDecodeTime, fragment > 1 ? next : 0);
          result.AddRange(samples);
          next = decodeTime;
        }
      }
    }

    return result;
  }

  /// <summary>Walks a box's children and their children's children, to find a <c>tfxd</c> wherever
  /// inside the <c>moof</c> it sits.</summary>
  private static IEnumerable<Mp4Box> _Descend(ReadOnlyMemory<byte> file, Mp4Box box) {
    foreach (var child in BoxScanner.Children(file, box)) {
      yield return child;
      if (child.Type == _Traf) {
        foreach (var grand in BoxScanner.Children(file, child))
          yield return grand;
      }
    }
  }

  private static bool _IsTfxd(ReadOnlySpan<byte> body)
    => body.Length >= 16 && body[..16].SequenceEqual(TfxdUuid);

  /// <summary>The start time a <c>tfxd</c> extension states: the fragment's first sample's
  /// presentation time. Version 1 carries two 64-bit times after a 24-bit flags word; version 0,
  /// two 32-bit ones. FFmpeg and MS-SSTR both write version 1.</summary>
  private static long? _TfxdStart(ReadOnlySpan<byte> body) {
    if (body.Length < 16 + 1 + 3 + 8)
      return null;

    var version = body[16];
    return version == 1
      ? body.Length >= 16 + 1 + 3 + 8 ? (long)BinaryPrimitives.ReadUInt64BigEndian(body[20..]) : null
      : body.Length >= 16 + 1 + 3 + 4 ? BinaryPrimitives.ReadUInt32BigEndian(body[20..]) : null;
  }

  /// <summary>The UUID of the <c>tfxd</c> fragment extension box: PIFF's, as MS-SSTR §2.2.4.4 names it.</summary>
  private static readonly byte[] TfxdUuid = [
    0x6d, 0x1d, 0x9b, 0x05, 0x42, 0xd5, 0x44, 0xe6,
    0x80, 0xe2, 0x14, 0x1d, 0xaf, 0xf7, 0x57, 0xb2,
  ];

  private static readonly FileFormat.Riff.FourCC _Moof = new("moof");
  private static readonly FileFormat.Riff.FourCC _Traf = new("traf");
  private static readonly FileFormat.Riff.FourCC _Trun = new("trun");
  private static readonly FileFormat.Riff.FourCC _Uuid = new("uuid");

  /// <summary>Reads one <c>trun</c>'s samples against its fragment's <c>tfhd</c>.</summary>
  /// <param name="file">The whole fragment file.</param>
  /// <param name="run">The <c>trun</c> box.</param>
  /// <param name="moof">The <c>moof</c> box the run belongs to.</param>
  /// <param name="tfxdStart">The fragment's <c>tfxd</c> start — the first sample's presentation time —
  /// or <c>null</c> where the fragment carries none.</param>
  /// <param name="decodeTimeBase">Where the samples' clock starts when there is no <c>tfxd</c>: the
  /// decode time the previous fragment's samples ended at.</param>
  private static (List<_Sample> Samples, long NextDecodeTime) _ReadRun(
    ReadOnlyMemory<byte> file, Mp4Box run, Mp4Box moof, long? tfxdStart, long decodeTimeBase) {
    var span = run.Body.Span;
    if (span.Length < 4 + 4)
      throw new InvalidDataException($"A '{run.Type}' at offset {run.Offset} is too short to hold its sample count.");

    // The run's body is a full box: a version byte and a 24-bit flags word, then the sample count.
    var version = span[0];
    var flags = BinaryPrimitives.ReadUInt32BigEndian(span) & 0x00FFFFFF;
    var at = 4;
    var count = BinaryPrimitives.ReadUInt32BigEndian(span[at..]);
    at += 4;

    // The run's data offset counts from the tfhd's base, which is the moof by default-base-is-moof —
    // and the moof's own offset in the gathered bytes is where this fragment's samples live.
    long dataOffset = moof.Offset;
    if ((flags & 0x000001) != 0) {
      dataOffset += (int)BinaryPrimitives.ReadUInt32BigEndian(span[at..]);
      at += 4;
    }

    var firstFlags = 0u;
    if ((flags & 0x000004) != 0) {
      firstFlags = BinaryPrimitives.ReadUInt32BigEndian(span[at..]);
      at += 4;
    }

    // A count larger than the box can hold is a damaged run; believing it would allocate for samples
    // nothing describes.
    var perSample = 4 * (((flags & 0x100) != 0 ? 1 : 0) + ((flags & 0x200) != 0 ? 1 : 0)
                        + ((flags & 0x400) != 0 ? 1 : 0) + ((flags & 0x800) != 0 ? 1 : 0));
    if (perSample != 0 && count > (uint)((span.Length - at) / perSample))
      throw new InvalidDataException($"A '{run.Type}' at offset {run.Offset} claims {count} samples, more than its {span.Length} bytes describe.");

    var samples = new List<_Sample>((int)count);
    var decodeTime = tfxdStart ?? decodeTimeBase;
    for (var i = 0u; i < count; ++i) {
      var duration = 0u;
      if ((flags & 0x100) != 0) {
        duration = BinaryPrimitives.ReadUInt32BigEndian(span[at..]);
        at += 4;
      }

      var size = 0u;
      if ((flags & 0x200) != 0) {
        size = BinaryPrimitives.ReadUInt32BigEndian(span[at..]);
        at += 4;
      }

      // A run that states no per-sample flags — FFmpeg's ISM muxer writes none — leaves every sample
      // but the first with no stated sync: an ISM fragment is cut on a key frame and the samples
      // after it depend on that one, so they are read as dependent, not as key frames.
      var sampleFlags = 0u;
      if ((flags & 0x400) != 0) {
        sampleFlags = BinaryPrimitives.ReadUInt32BigEndian(span[at..]);
        at += 4;
      } else if (i == 0) {
        sampleFlags = firstFlags;
      } else {
        sampleFlags = 0x01010000u;
      }

      var composition = 0L;
      if ((flags & 0x800) != 0) {
        var raw = BinaryPrimitives.ReadUInt32BigEndian(span[at..]);
        composition = version == 0 ? raw : (int)raw;
        at += 4;
      }

      // The tfxd states the fragment's first sample's presentation time, and the run's composition
      // offsets are counted from decode time — so the first sample's decode time is that less its
      // offset. A fragment with no tfxd simply decodes from where the previous fragment ended.
      var sampleDecodeTime = i == 0 && tfxdStart is { } start ? start - composition : decodeTime;

      if (dataOffset < 0 || size > int.MaxValue || dataOffset + size > file.Length)
        throw new InvalidDataException(
          $"A fragment sample is stated as {size} bytes at offset {dataOffset}, which is not inside {file.Length} bytes.");

      var sync = (sampleFlags & 0x00010000) == 0 && (sampleFlags & 0x01000000) == 0;
      samples.Add(new((int)dataOffset, (int)size, sampleDecodeTime, sampleDecodeTime + composition, duration, sync));
      dataOffset += size;
      decodeTime = sampleDecodeTime + duration;
    }

    return (samples, decodeTime);
  }
}