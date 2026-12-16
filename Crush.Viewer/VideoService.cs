using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using FileFormat.Core;
using FileFormat.Lfd;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Video;

namespace Crush.Viewer;

/// <summary>One video file opened for viewing: its streams, its packets, and the frame last decoded.</summary>
/// <remarks>
/// Frames are decoded on demand and never all at once. Stepping forward continues the decoder that
/// produced the frame before; stepping back, or jumping, restarts it at the nearest key frame at or
/// before the one asked for, which is the only place a decoder that predicts from earlier pictures
/// can start. Frame numbers are pictures out of the decoder, not packets in, because a reordering
/// codec emits them in a different order and some packets emit none.
///
/// A restart point carries the frame a cold decoder gives first at its packet, which is not always
/// the frame the warm decoder handed over when the packet arrived: a decoder that reorders holds a
/// key frame's own picture until the next anchor releases it, while the warm decoder that reached
/// the key frame released the picture it had been holding — the one displayed just before the key
/// frame. A restart whose first feed releases nothing shifts to the key frame's own slot; one that
/// releases on the spot keeps the recorded slot.
/// </remarks>
internal sealed class VideoDocument {

  private readonly byte[] _data;
  private readonly List<CodedPacket> _packets;
  private readonly List<(int Packet, int Frame, bool GavePicture)> _keyFrames = [(0, 0, false)];
  private IVideoFrameDecoder? _decoder;
  private readonly Func<IEnumerable<RawImage>>? _preview;
  private IEnumerator<RawImage>? _previewFrames;
  private bool _previewRateAssumed;
  private int _nextPacket;
  private int _nextFrame;
  private int _restartAdjustment;
  private readonly Queue<RawImage> _pending = new();
  private RawImage? _last;
  private int _lastIndex = -1;

  private VideoDocument(FileInfo file, byte[] data, VideoFormatEntry container, IReadOnlyList<MediaStreamInfo> streams, MediaStreamInfo video,
    Func<IEnumerable<RawImage>>? preview = null) {
    this.File = file;
    this._data = data;
    this.Container = container;
    this.Streams = streams;
    this.Video = video;
    this._preview = preview;
    this._packets = preview == null ? VideoFormatRegistry.ReadPackets(data, video.Index).Where(static p => p.Data.Length != 0).ToList() : [];
  }

  internal FileInfo File { get; }
  internal VideoFormatEntry Container { get; }
  internal IReadOnlyList<MediaStreamInfo> Streams { get; }

  /// <summary>The first video stream a registered decoder takes.</summary>
  internal MediaStreamInfo Video { get; }

  /// <summary>The name of the codec that decodes <see cref="Video"/>.</summary>
  internal bool IsLfdPreview => this._preview != null;

  internal string CodecName => this.IsLfdPreview ? $"Landru FILM preview ({this.FramesPerSecond:g} fps{(this._previewRateAssumed ? " assumed" : "")}; silent)" : VideoFormatRegistry.AllCodecs.FirstOrDefault(c => c.Accepts(this.Video))?.CodecName ?? this.Video.Codec.ToString();

  /// <summary>How many pictures the stream holds: one per coded packet until decoding says otherwise.</summary>
  internal int FrameCount { get; private set; }

  /// <summary>Frames per second, or 25 where the container does not say.</summary>
  internal double FramesPerSecond
    => this.Video.FrameRate is { Numerator: > 0, Denominator: > 0 } rate ? (double)rate.Numerator / rate.Denominator : 25;

  /// <summary>Opens <paramref name="file"/> if a registered container reads it and a registered codec decodes a video stream in it.</summary>
  internal static VideoDocument? TryOpen(FileInfo file) {
    try {
      // Through the registry rather than straight off the disk: a streaming manifest comes back with
      // its segment references made absolute, so the bytes still lead to its segments from here.
      var data = VideoFormatRegistry.ReadFile(file);
      var format = VideoFormatRegistry.Detect(data);
      if (format == VideoFormat.Unknown || VideoFormatRegistry.GetEntry(format) is not { } container)
        return null;

      var streams = VideoFormatRegistry.ReadStreams(data);
      if (format == VideoFormat.Lfd)
        return _OpenLfdPreview(file, data, container, streams);

      var video = streams.FirstOrDefault(static s => s.Kind == MediaStreamKind.Video && VideoFormatRegistry.CanDecode(s));
      if (video == null)
        return null;

      var document = new VideoDocument(file, data, container, streams, video);
      document.FrameCount = Math.Max(1, document._packets.Count);
      return document;
    } catch (Exception) {
      return null;
    }
  }

  private static VideoDocument? _OpenLfdPreview(FileInfo file, byte[] data, VideoFormatEntry entry, IReadOnlyList<MediaStreamInfo> streams) {
    var film = streams.FirstOrDefault(s => s.Kind == MediaStreamKind.Video);
    if (film == null)
      return null;

    var archive = LfdContainer.FromBytes(data);
    var script = LfdFilmScript.Parse(LfdContainer.ReadPackets(archive, film.Index).Single().Data.Span);
    if (script.DurationTicks == 0)
      return null;

    // A standalone LFD omits the CUTSCENE.LST clock. Ten ticks/s is only
    // the preview default when the extracted list does not supply a rate.
    var declaredRate = _LfdRate(file, film.Name ?? "");
    var rate = declaredRate ?? 10;
    var previewStream = new MediaStreamInfo {
      Index = film.Index, Kind = MediaStreamKind.Video, Codec = film.Codec, Name = film.Name,
      Width = 320, Height = 200, BitsPerPixel = 8, DeclaredFrameCount = script.DurationTicks,
      TimeBase = new Rational(1, rate), FrameRate = new Rational(rate, 1),
    };
    var document = new VideoDocument(file, data, entry, streams, previewStream,
      () => LfdFilmRenderer.RenderPreview(archive, film.Index)) {
      FrameCount = script.DurationTicks, _previewRateAssumed = declaredRate == null,
    };
    return document.Frame(0) == null ? null : document;
  }

  private static int? _LfdRate(FileInfo file, string filmName) {
    var directory = file.Directory;
    for (var level = 0; level < 2 && directory != null; ++level, directory = directory.Parent) {
      var lists = directory.EnumerateFiles().Where(f => f.Name.Equals("CUTSCENE.LST", StringComparison.OrdinalIgnoreCase)).ToArray();
      if (lists.Length > 1)
        throw new InvalidDataException("Multiple extracted CUTSCENE.LST files exist in one directory.");

      if (lists.Length == 1) {
        var scenes = LfdSceneList.Parse(System.IO.File.ReadAllText(lists[0].FullName));
        if (LfdSceneList.FindRate(scenes, file.Name, filmName) is { } rate)
          return rate;
      }
    }

    return null;
  }

  /// <summary>The picture at <paramref name="index"/>, or <c>null</c> past the last one decoded.</summary>
  internal RawImage? Frame(int index) {
    if (index < 0)
      return null;
    if (index == this._lastIndex)
      return this._last;

    if ((this._preview == null ? this._decoder == null : this._previewFrames == null) || index < this._nextFrame) {
      // The bound is the frame a cold decoder gives first at the packet — one past the recorded
      // frame when the warm feed there released a held anchor — so the point chosen is one a cold
      // start can actually reach without stepping over the frame asked for.
      var (packet, frame, gavePicture) = this._keyFrames.Last(k => k.Frame + (k.GavePicture ? 1 : 0) <= index);
      this._Restart(packet, frame, gavePicture);
    }

    while (this._nextFrame <= index) {
      var picture = this._Next();
      if (picture == null) {
        this.FrameCount = this._nextFrame;
        return null;
      }

      if (this._nextFrame++ == index) {
        this._last = picture;
        this._lastIndex = index;
        return picture;
      }
    }

    return null;
  }

  /// <summary>Every picture, in order, decoded once and handed over one at a time.</summary>
  internal IEnumerable<RawImage> AllFrames(CancellationToken token = default) {
    this._Restart(0, 0, false);
    while (true) {
      token.ThrowIfCancellationRequested();
      var picture = this._Next();
      if (picture == null)
        yield break;
      ++this._nextFrame;
      yield return picture;
    }
  }

  /// <summary>The coded packets of every stream, for a remux that changes the container and nothing else.</summary>
  internal IEnumerable<CodedPacket> AllPackets() => VideoFormatRegistry.ReadPackets(this._data);

  private void _Restart(int packet, int frame, bool gavePicture) {
    if (this._preview != null) {
      this._previewFrames?.Dispose();
      this._previewFrames = this._preview().GetEnumerator();
      this._nextFrame = 0;
      this._lastIndex = -1;
      this._last = null;
      return;
    }

    this._decoder = VideoFormatRegistry.CreateDecoder(this.Video);
    this._nextPacket = packet;
    this._nextFrame = frame;
    // A decoder that reorders holds the key frame's own picture until the next anchor releases it,
    // so when the first feed after a restart releases nothing, that picture is due one slot later
    // than the warm recording says. A decoder that releases on the spot keeps the recorded slot;
    // the shift is spent on the first feed either way.
    this._restartAdjustment = gavePicture ? 1 : 0;
    this._pending.Clear();
  }

  private RawImage? _Next() {
    if (this._preview != null) {
      if (this._previewFrames?.MoveNext() == true)
        return this._previewFrames.Current;

      this._previewFrames?.Dispose();
      this._previewFrames = null;
      return null;
    }

    while (this._pending.Count == 0) {
      if (this._nextPacket >= this._packets.Count) {
        if (this._decoder == null)
          return null;
        foreach (var flushed in this._decoder.Flush())
          this._pending.Enqueue(flushed);
        this._decoder = null;
        if (this._pending.Count == 0)
          return null;
        break;
      }

      var packet = this._packets[this._nextPacket];
      var recordable = packet.IsKeyFrame && this._pending.Count == 0
        && !this._keyFrames.Any(k => k.Packet == this._nextPacket);
      var packetIndex = this._nextPacket;

      ++this._nextPacket;
      var gavePicture = this._decoder!.TryDecode(packet, out var picture);
      if (gavePicture)
        this._pending.Enqueue(picture);

      if (this._restartAdjustment != 0) {
        if (!gavePicture)
          this._nextFrame += this._restartAdjustment;
        this._restartAdjustment = 0;
      }

      if (recordable)
        this._keyFrames.Add((packetIndex, this._nextFrame, gavePicture));
    }

    return this._pending.Dequeue();
  }
}

/// <summary>Opens video files for the viewer, and writes them back as video or as pictures.</summary>
/// <remarks>
/// The viewer pages through the frames of a video the way it pages through a multi-page picture, so
/// most of it needs nothing video-specific: a frame is a <see cref="RawImage"/> like any page.
/// Writing is where video differs, and it has two forms. Changing only the container copies the coded
/// packets of every stream across untouched — a remux, lossless by construction. Changing the codec
/// decodes the video stream and encodes it again with the codec asked for; the other streams are
/// copied across where the new container will carry them.
/// </remarks>
internal static class VideoService {

  private static readonly Lazy<HashSet<string>> _extensions = new(() =>
    VideoFormatRegistry.AllFormats.SelectMany(static e => e.AllExtensions).ToHashSet(StringComparer.OrdinalIgnoreCase));

  private static VideoDocument? _cached;

  /// <summary>Every extension a registered container claims.</summary>
  internal static IReadOnlySet<string> Extensions => _extensions.Value;

  /// <summary>Whether a registered container recognises the file's first bytes.</summary>
  internal static bool HasVideoHeader(ReadOnlySpan<byte> header)
    => header.Length >= 4 && VideoFormatRegistry.Detect(header.ToArray()) != VideoFormat.Unknown;

  /// <summary>The file as a video, or <c>null</c> when it is not one this package decodes.</summary>
  internal static VideoDocument? Open(FileInfo file) {
    var cached = _cached;
    if (cached != null && string.Equals(cached.File.FullName, file.FullName, StringComparison.OrdinalIgnoreCase)
        && cached.File.LastWriteTimeUtc == file.LastWriteTimeUtc)
      return cached;

    return _cached = VideoDocument.TryOpen(file);
  }

  /// <summary>The first picture of a video, for a thumbnail or a single-picture conversion.</summary>
  internal static RawImage? FirstFrame(FileInfo file) => Open(file)?.Frame(0);

  /// <summary>
  /// Writes <paramref name="source"/> as <paramref name="container"/>, re-encoding the video stream
  /// as <paramref name="codec"/> when one is given and it differs from the stream's own.
  /// </summary>
  internal static ConversionResult Convert(
    FileInfo source,
    VideoFormat container,
    CodecTag? codec,
    FileInfo destination,
    bool overwrite,
    Action<int, int>? progress = null,
    CancellationToken token = default) {
    destination.Refresh();
    if (!overwrite && destination.Exists)
      return new(source, destination.FullName, false, "A file of that name is already there.");

    var document = Open(source);
    if (document == null)
      return new(source, destination.FullName, false, "No registered container and codec decode a video stream in it.");

    try {
      IReadOnlyList<ContainerFile> files;
      string summary;
      if (codec is not { } wanted || wanted.EqualsIgnoringCase(document.Video.Codec)) {
        if (document.IsLfdPreview)
          throw new NotSupportedException("LFD resources are not a packet-copy movie; choose a different video codec to convert the visual preview.");

        files = _Mux(container, destination.Name, document.Streams, document.AllPackets());
        summary = $"remuxed, {document.CodecName} kept";
      } else {
        (files, summary) = _Transcode(document, container, destination.Name, wanted, progress, token);
      }

      destination.Directory?.Create();
      var temporary = destination.FullName + ".partial";

      // The first file goes through a temporary name so a failure leaves no half-written film under
      // the real one; companions — the segments of a streaming manifest — are written beside it.
      VideoIO.WriteFiles(new(temporary), files);
      System.IO.File.Move(temporary, destination.FullName, overwrite: true);
      if (files.Count > 1)
        summary += $", {files.Count - 1} segment file(s) beside it";
      return new(source, destination.FullName, true, summary);
    } catch (OperationCanceledException) {
      return new(source, destination.FullName, false, "Cancelled; nothing was written.");
    } catch (Exception ex) {
      return new(source, destination.FullName, false, ex.Message);
    } finally {
      try { System.IO.File.Delete(destination.FullName + ".partial"); } catch { /* best effort */ }
    }
  }

  private static IReadOnlyList<ContainerFile> _Mux(
    VideoFormat container, string fileName, IReadOnlyList<MediaStreamInfo> streams, IEnumerable<CodedPacket> packets) {
    var mux = VideoFormatRegistry.GetEntry(container)?.MuxFiles
      ?? throw new NotSupportedException($"No muxer is registered for the {container} container.");
    return mux(fileName, streams, packets, null);
  }

  private static (IReadOnlyList<ContainerFile> Files, string Summary) _Transcode(
    VideoDocument document, VideoFormat container, string fileName, CodecTag codec, Action<int, int>? progress, CancellationToken token) {
    var source = document.Video;
    var requested = new MediaStreamInfo {
      Index = source.Index,
      Kind = MediaStreamKind.Video,
      Codec = codec,
      Handler = codec,
      Width = source.Width,
      Height = source.Height,
      TimeBase = source.TimeBase,
      FrameRate = source.FrameRate,
      DeclaredFrameCount = source.DeclaredFrameCount,
      Language = source.Language,
      Name = source.Name,
    };

    var encoder = VideoFormatRegistry.CreateEncoder(requested);
    var packets = new List<CodedPacket>();
    var count = 0;
    foreach (var frame in document.AllFrames(token)) {
      progress?.Invoke(count, document.FrameCount);
      if (encoder.TryEncode(frame, count, out var packet))
        packets.Add(packet);
      ++count;
    }
    packets.AddRange(encoder.Flush());

    var described = encoder.DescribeStream();
    if (document.IsLfdPreview)
      return (_Mux(container, fileName, [described], packets),
        $"{count} visual preview frames re-encoded at {document.FramesPerSecond:g} fps ({document.CodecName}); LFD resource streams and sound not copied");

    var others = document.Streams.Where(s => s.Index != source.Index).ToList();
    var otherPackets = others.Count == 0
      ? []
      : document.AllPackets().Where(p => others.Any(s => s.Index == p.StreamIndex)).ToList();

    // Carry the other streams where the container will take them; where it will not, the video is
    // what was asked for and is written alone, and the summary says what was left out.
    if (others.Count != 0)
      try {
        var streams = document.Streams.Select(s => s.Index == source.Index ? described : s).ToList();
        var merged = packets.Concat(otherPackets).OrderBy(static p => p.DecodeTimestamp ?? p.PresentationTimestamp ?? 0).ToList();
        return (_Mux(container, fileName, streams, merged), $"{count} frames re-encoded, {others.Count} other stream(s) copied");
      } catch (Exception) {
        // fall through to video alone
      }

    var summary = others.Count == 0
      ? $"{count} frames re-encoded"
      : $"{count} frames re-encoded; the {container} container would not carry the other {others.Count} stream(s)";
    return (_Mux(container, fileName, [described], packets), summary);
  }

  /// <summary>Writes every frame of a video as its own picture.</summary>
  internal static IReadOnlyList<ConversionResult> ExtractFrames(
    VideoDocument document,
    FormatEntry target,
    DirectoryInfo destination,
    bool overwrite,
    Action<int, int>? progress = null,
    CancellationToken token = default) {
    destination.Create();
    var stem = Path.GetFileNameWithoutExtension(document.File.Name);
    var results = new List<ConversionResult>();
    var index = 0;
    foreach (var frame in document.AllFrames(token)) {
      progress?.Invoke(index, document.FrameCount);
      var file = ConversionService.PageFile(destination, stem, index, document.FrameCount, target.PrimaryExtension);
      file.Refresh();
      results.Add(!overwrite && file.Exists
        ? new(document.File, file.FullName, false, "A file of that name is already there.")
        : ConversionService.Write(frame, target, file, document.File));
      ++index;
    }
    progress?.Invoke(index, index);
    return results;
  }

  /// <summary>The containers the package writes, and the codecs it encodes, for a conversion dialog.</summary>
  internal static IReadOnlyList<VideoFormatEntry> WritableContainers
    => VideoFormatRegistry.WritableFormats.OrderBy(static e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();

  internal static IReadOnlyList<VideoCodecEncoderEntry> Encoders
    => VideoFormatRegistry.AllEncoders.OrderBy(static e => e.CodecName, StringComparer.OrdinalIgnoreCase).ToList();
}
