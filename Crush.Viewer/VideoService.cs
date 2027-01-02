using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using FileFormat.Core;
using FileFormat.Codecs;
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
  private readonly bool _bethesdaVid;
  private readonly List<(int Packet, int Frame, bool GavePicture)> _keyFrames = [(0, 0, false)];
  private IVideoFrameDecoder? _decoder;
  private int _nextPacket;
  private int _nextFrame;
  private int _restartAdjustment;
  private readonly Queue<RawImage> _pending = new();
  private RawImage? _last;
  private RawImage? _cdgDisplay;
  private int _lastIndex = -1;

  private VideoDocument(FileInfo file, byte[] data, VideoFormatEntry container, IReadOnlyList<MediaStreamInfo> streams, MediaStreamInfo video) {
    this.File = file;
    this._data = data;
    this.Container = container;
    this.Streams = streams;
    this.Video = video;
    this._bethesdaVid = BethesdaVidVideoDecoder.Accepts(video);
    // A packet with framing state can represent a picture without coded bytes (FLA hold frames), and
    // CUP's empty display blocks repeat the canvas for a positive interval; they are pictures,
    // not the empty packet placeholders other containers sometimes carry.
    this._packets = container.ReadStreamPackets(data, video.Index)
      .Where(p => !p.Data.IsEmpty || !p.ContainerPrivateData.IsEmpty || (container.Format == VideoFormat.Cup && p.Duration is > 0)).ToList();
  }

  internal FileInfo File { get; }
  internal VideoFormatEntry Container { get; }
  internal IReadOnlyList<MediaStreamInfo> Streams { get; }
  /// <summary>Metadata a remux carries across: DVR-MS recordings only, every other source keeps passing none.</summary>
  internal VideoMetadata? Metadata => this.Container.Format == VideoFormat.DvrMs ? VideoFormatRegistry.ReadMetadata(this._data) : null;

  /// <summary>The first video stream a registered decoder takes.</summary>
  internal MediaStreamInfo Video { get; }

  /// <summary>The name of the codec that decodes <see cref="Video"/>.</summary>
  internal string CodecName => VideoFormatRegistry.AllCodecs.FirstOrDefault(c => c.Accepts(this.Video))?.CodecName ?? this.Video.Codec.ToString();

  /// <summary>How many pictures the stream holds: one per coded packet until decoding says otherwise.</summary>
  internal int FrameCount { get; private set; }

  /// <summary>The rate a stream that states no clock is played and exported at.</summary>
  internal const int DefaultFramesPerSecond = 25;

  /// <summary>Nominal frame rate, using the native VID delay average when no fixed rate is declared.</summary>
  internal Rational EffectiveFrameRate {
    get {
      if (this.Video.FrameRate is { Numerator: > 0, Denominator: > 0 } rate)
        return rate;
      if (this._bethesdaVid && this.Video.TimeBase is { Numerator: > 0, Denominator: > 0 } clock
          && this._packets.Count > 0 && this._packets.All(static p => p.Duration is >= 0)) {
        var ticks = this._packets.Sum(static p => p.Duration!.Value);
        if (ticks > 0)
          return new(checked(this._packets.Count * clock.Denominator), checked(ticks * clock.Numerator));
      }
      return Rational.Unknown;
    }
  }

  /// <summary>Nominal frames per second, or <see cref="DefaultFramesPerSecond"/> where neither rate nor delay is stated.</summary>
  internal double FramesPerSecond
    => this.EffectiveFrameRate is { Numerator: > 0, Denominator: > 0 } rate ? rate.ToDouble() : DefaultFramesPerSecond;

  /// <summary>Native VID packets carry individual display delays, rather than a fixed picture clock.</summary>
  internal bool UsesVariableFrameDelays => this._bethesdaVid;

  /// <summary>Display time of a picture, rounded to the resolution of the playback timer.</summary>
  internal int FrameDelayMilliseconds(int index) {
    var milliseconds = this._bethesdaVid && (uint)index < (uint)this._packets.Count
        && this._packets[index].Duration is { } duration && duration >= 0
        && this.Video.TimeBase is { Numerator: > 0, Denominator: > 0 } clock
      ? 1000 * clock.ToDouble() * duration
      : 1000 / this.FramesPerSecond;
    return (int)Math.Clamp(Math.Round(milliseconds), 1, int.MaxValue);
  }

  /// <summary>Opens <paramref name="file"/> if a registered container reads it and a registered codec decodes a video stream in it.</summary>
  internal static VideoDocument? TryOpen(FileInfo file) {
    try {
      // Through the registry rather than straight off the disk: a streaming manifest comes back with
      // its segment references made absolute, so the bytes still lead to its segments from here.
      var data = VideoFormatRegistry.ReadFile(file);
      // Headerless streams (BMV, raw Motion JPEG, Defcon 5) are named by their extension, not by a
      // magic; the registry picks among the containers sharing that extension.
      var format = VideoFormatRegistry.Detect(data, file.Extension);
      if (VideoFormatRegistry.GetEntry(format) is not { } container)
        return null;

      var streams = container.ReadStreams(data);
      var video = streams.FirstOrDefault(s => s.Kind == MediaStreamKind.Video && VideoFormatRegistry.CanDecode(s)
        && (format != VideoFormat.Ilda || VideoFormatRegistry.ReadPackets(data, s.Index).Any(static p => p.Duration == 1)));
      if (video == null)
        return null;

      var document = new VideoDocument(file, data, container, streams, video);
      // Some containers carry packets that update decoder state without producing a picture:
      // AMF palette records, ILDA palette sections, Infogrames MUX non-picture commands, HNM4
      // palette-only packets (its reader validates the declared picture count during the complete
      // packet walk above), and Noctropolis VID palette packets (its declared picture count is
      // validated during demux). JAM palette and control packets and LZANIM palette records carry
      // no timestamps.
      document.FrameCount = Math.Max(1, format switch {
        VideoFormat.Amf or VideoFormat.Ilda or VideoFormat.Mux => document._packets.Count(static p => p.Duration == 1),
        VideoFormat.Jam or VideoFormat.Lza => document._packets.Count(static p => p.PresentationTimestamp.HasValue),
        VideoFormat.Hnm4 => (int)video.DeclaredFrameCount.GetValueOrDefault(),
        VideoFormat.NoctropolisVid when video.DeclaredFrameCount is >= 0 and <= int.MaxValue => (int)video.DeclaredFrameCount.Value,
        _ => document._packets.Count,
      });
      return document;
    } catch (Exception) {
      return null;
    }
  }

  /// <summary>The picture at <paramref name="index"/>, or <c>null</c> past the last one decoded.</summary>
  internal RawImage? Frame(int index) {
    if (index < 0)
      return null;
    if (index == this._lastIndex)
      return this._last;

    if (this._decoder == null || index < this._nextFrame) {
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
  internal IEnumerable<CodedPacket> AllPackets() => this.Container.ReadPackets(this._data);

  private void _Restart(int packet, int frame, bool gavePicture) {
    this._decoder = VideoFormatRegistry.CreateDecoder(this.Video);
    this._nextPacket = packet;
    this._nextFrame = frame;
    // A decoder that reorders holds the key frame's own picture until the next anchor releases it,
    // so when the first feed after a restart releases nothing, that picture is due one slot later
    // than the warm recording says. A decoder that releases on the spot keeps the recorded slot;
    // the shift is spent on the first feed either way.
    this._restartAdjustment = gavePicture ? 1 : 0;
    this._pending.Clear();
    this._cdgDisplay = null;
  }

  private RawImage? _Next() {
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
      var recordable = packet.IsKeyFrame
        && (!this._bethesdaVid || BethesdaVidVideoDecoder.IsIndependentFrame(packet))
        && this._pending.Count == 0
        && !FileFormat.Codecs.CdgVideoDecoder.Accepts(this.Video)
        && !this._keyFrames.Any(k => k.Packet == this._nextPacket);
      var packetIndex = this._nextPacket;

      ++this._nextPacket;
      var gavePicture = this._decoder!.TryDecode(packet, out var picture);
      if (FileFormat.Codecs.CdgVideoDecoder.Accepts(this.Video)) {
        // The codec follows FFmpeg and emits no picture for idle subcode; playback still occupies that slot.
        if (gavePicture)
          this._cdgDisplay = picture;
        this._cdgDisplay ??= new RawImage {
          Width = 300, Height = 216, Format = PixelFormat.Rgb24, PixelData = new byte[300 * 216 * 3],
        };
        this._pending.Enqueue(this._cdgDisplay);
      } else if (gavePicture)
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
  /// as <paramref name="codec"/> when one is given and it differs from the stream's own. An encoder
  /// without a FourCC is asked for as <see cref="CodecTag.None"/> plus its textual
  /// <paramref name="codecId"/> (<see cref="VideoCodecEncoderEntry.CodecId"/>).
  /// </summary>
  internal static ConversionResult Convert(
    FileInfo source,
    VideoFormat container,
    CodecTag? codec,
    FileInfo destination,
    bool overwrite,
    Action<int, int>? progress = null,
    CancellationToken token = default,
    bool reencodeCaimans22 = false,
    string? codecId = null) {
    destination.Refresh();
    if (!overwrite && destination.Exists)
      return new(source, destination.FullName, false, "A file of that name is already there.");

    var document = Open(source);
    if (document == null)
      return new(source, destination.FullName, false, "No registered container and codec decode a video stream in it.");

    try {
      IReadOnlyList<ContainerFile> files;
      string summary;
      // A zero FourCC in a Caimans stream means a textual codec identity, not raw RGB.
      if (reencodeCaimans22) {
        if (codec != null || container != VideoFormat.Caimans22 || document.Container.Format != VideoFormat.Caimans22
            || document.Video.CodecId != "caimans22")
          throw new NotSupportedException("Caimans 2.2 re-encoding requires the source cartridge as its output template.");
        (files, summary) = _Transcode(document, container, destination.Name, CodecTag.None, progress, token, true);
      } else if (codec is not { } wanted || (wanted.EqualsIgnoringCase(document.Video.Codec)
          && document.Video.CodecId is not ("caimans22" or "caimanspro")
          && (codecId == null || string.Equals(codecId, document.Video.CodecId, StringComparison.OrdinalIgnoreCase)))) {
        files = _Mux(container, destination.Name, document.Streams, document.AllPackets(), document.Metadata);
        summary = $"remuxed, {document.CodecName} kept";
      } else {
        (files, summary) = _Transcode(document, container, destination.Name, wanted, progress, token, codecId: codecId);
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
    VideoFormat container, string fileName, IReadOnlyList<MediaStreamInfo> streams, IEnumerable<CodedPacket> packets, VideoMetadata? metadata) {
    var mux = VideoFormatRegistry.GetEntry(container)?.MuxFiles
      ?? throw new NotSupportedException($"No muxer is registered for the {container} container.");
    return mux(fileName, streams, packets, metadata);
  }

  private static (IReadOnlyList<ContainerFile> Files, string Summary) _Transcode(
    VideoDocument document, VideoFormat container, string fileName, CodecTag codec, Action<int, int>? progress, CancellationToken token,
    bool reencodeCaimans22 = false, string? codecId = null) {
    var source = document.Video;
    // The registry's MLVR encoder takes CFA directly; the viewer's other registered
    // encoders use display pixels (CineForm's explicit Bayer mode is a separate API).
    var retainMosaic = codec.EqualsIgnoringCase(CodecTag.FromCharacters("MLVR"));
    // MotionCam's nanoseconds, and the 1/25 s of Tiertex SEQ, whose pictures mostly stay for several of them.
    var isFinerClocked = document.Container.Format is VideoFormat.Mcraw or VideoFormat.TiertexSeq;
    var rate = source.FrameRate is { Numerator: > 0, Denominator: > 0 } actualRate ? actualRate : new Rational(VideoDocument.DefaultFramesPerSecond, 1);
    // A stream that states no clock at all is exported at the rate the viewer plays it at, rather
    // than at whatever a writer falls back to; a stream with either clock keeps its own.
    var unclocked = !source.TimeBase.IsKnown && !source.FrameRate.IsKnown;
    var effective = document.EffectiveFrameRate;
    var nativeSource = BethesdaVidVideoDecoder.Accepts(source);
    var cdgTarget = container == VideoFormat.Cdg && codec.EqualsIgnoringCase(FileFormat.Codecs.CdgVideoEncoder.Codec);
    var siffRgbTarget = container == VideoFormat.Siff && codec.EqualsIgnoringCase(BeamVbVideoEncoder.Codec);
    var requested = reencodeCaimans22 ? source : new MediaStreamInfo {
      Index = cdgTarget ? 0 : source.Index,
      Kind = MediaStreamKind.Video,
      Codec = codec,
      Handler = codec,
      CodecId = codecId,
      Width = source.Width,
      Height = source.Height,
      BitsPerPixel = siffRgbTarget ? 16 : retainMosaic && source.Codec == CodecTag.FromCharacters("LJ92")
        ? source.BitsPerPixel : 0,
      // Encoders count pictures, so the export clock is one tick per picture wherever the source
      // clock is not already that: a finer clock and native VID delay ticks.
      TimeBase = isFinerClocked ? new Rational(rate.Denominator, rate.Numerator)
        : nativeSource && effective.IsKnown ? new Rational(effective.Denominator, effective.Numerator)
        : codec.EqualsIgnoringCase(FileFormat.Codecs.CdgVideoEncoder.Codec) && source.FrameRate.IsKnown
          ? new Rational(source.FrameRate.Denominator, source.FrameRate.Numerator)
        : unclocked ? new Rational(1, VideoDocument.DefaultFramesPerSecond) : source.TimeBase,
      FrameRate = siffRgbTarget && effective.IsKnown ? effective : isFinerClocked ? rate : nativeSource ? effective
        : unclocked ? new Rational(VideoDocument.DefaultFramesPerSecond, 1) : source.FrameRate,
      DeclaredFrameCount = source.DeclaredFrameCount,
      Language = source.Language,
      Name = source.Name,
    };

    var encoder = VideoFormatRegistry.CreateEncoder(requested);
    var packets = new List<CodedPacket>();
    var count = 0;
    var developed = false;
    var nativeTarget = encoder is BethesdaVidVideoEncoder;
    long nextTimestamp = 0;
    foreach (var frame in document.AllFrames(token)) {
      progress?.Invoke(count, document.FrameCount);
      var codingFrame = frame;
      if (!retainMosaic && frame.Format == PixelFormat.Cfa16) {
        codingFrame = ImageBridge.DevelopForDisplay(frame);
        developed = true;
      }
      foreach (var packet in encoder.EncodePackets(codingFrame, nativeTarget ? nextTimestamp : count)) {
        packets.Add(packet);
        if (nativeTarget)
          nextTimestamp = checked(nextTimestamp + (packet.Duration ?? throw new InvalidDataException("Bethesda VID encoder did not state a frame delay.")));
      }
      ++count;
    }
    packets.AddRange(encoder.Flush());

    var development = developed ? "; CFA developed to RGB24" : "";
    var described = encoder.DescribeStream();
    var others = document.Streams.Where(s => s.Index != source.Index).ToList();
    var otherPackets = others.Count == 0
      ? []
      : document.AllPackets().Where(p => others.Any(s => s.Index == p.StreamIndex)).ToList();

    // Carry the other streams where the container will take them; where it will not, the video is
    // what was asked for and is written alone, and the summary says what was left out.
    if (others.Count != 0 && !cdgTarget)
      try {
        var streams = document.Streams.Select(s => s.Index == source.Index ? described : s).ToList();
        var merged = packets.Concat(otherPackets).OrderBy(static p => p.DecodeTimestamp ?? p.PresentationTimestamp ?? 0).ToList();
        return (_Mux(container, fileName, streams, merged, document.Metadata), $"{count} frames re-encoded, {others.Count} other stream(s) copied{development}");
      } catch (Exception) when (!reencodeCaimans22) {
        // fall through to video alone
      }

    var summary = others.Count == 0
      ? $"{count} frames re-encoded{development}"
      : $"{count} frames re-encoded{development}; the {container} container would not carry the other {others.Count} stream(s)";
    // Written alone, the video is the file's only stream and is numbered as such: a source that
    // declares audio first (JV always does) would otherwise hand index 1 to a writer that, like
    // AVI, numbers its streams densely from zero.
    if (described.Index != 0) {
      described = _AsOnlyStream(described);
      packets = packets.Select(static p => p with { StreamIndex = 0 }).ToList();
    }
    return (_Mux(container, fileName, [described], packets, document.Metadata), summary);
  }

  private static MediaStreamInfo _AsOnlyStream(MediaStreamInfo stream) => new() {
    Index = 0,
    Kind = stream.Kind,
    Codec = stream.Codec,
    Handler = stream.Handler,
    CodecId = stream.CodecId,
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
