using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Crm;

namespace Hawkynt.FileFormats.Video;

/// <summary>
/// Public, zero-runtime-reflection registry of every container and codec discovered at compile time
/// by <c>FileFormat.Registry.Generator</c>.
/// </summary>
/// <remarks>
/// Two tables, not one. Containers are looked up by what a file looks like; codecs are looked up by
/// what a stream says it is coded with. Nothing joins them but <see cref="DecodeFrames(byte[], int)"/>,
/// which is the one method in this library that does demux and decode in the same breath — and it
/// does so by calling the two lookups in turn, so a caller that wants only packets never builds a
/// decoder and a caller with packets from elsewhere can still get a decoder.
/// </remarks>
public static class VideoFormatRegistry {

  private const int _HEADER_READ_SIZE = 4096;
  private const int _MAX_EXTENDED_PROBE = 1024 * 1024;

  private static readonly Dictionary<VideoFormat, VideoFormatEntry> _byFormat = new();
  private static readonly Dictionary<string, List<VideoFormat>> _candidatesByExtension = new(StringComparer.OrdinalIgnoreCase);
  private static readonly Dictionary<string, VideoFormat> _byMimeType = new(StringComparer.OrdinalIgnoreCase);
  private static readonly List<VideoCodecEntry> _codecs = [];
  private static readonly List<VideoCodecEncoderEntry> _encoders = [];
  private static readonly List<(VideoCodecEncoderEntry Entry, Func<MediaStreamInfo, bool> Accepts)> _encoderRoutes = [];
  private static VideoFormatEntry[] _detectionOrder = [];
  private static VideoFormatEntry[] _extendedProbes = [];
  private static int _extendedProbeLength;

  static VideoFormatRegistry() => VideoFormatRegistration.Initialize();

  // ============================================================================================
  // Internal registration API — called only by generated code in VideoFormatRegistration.g.cs
  // ============================================================================================

  internal static void Register(VideoFormatEntry entry) {
    if (entry.Format != VideoFormat.Unknown)
      _byFormat.TryAdd(entry.Format, entry);

    foreach (var extension in entry.AllExtensions) {
      if (!_candidatesByExtension.TryGetValue(extension, out var candidates))
        _candidatesByExtension[extension] = candidates = [];

      if (!candidates.Contains(entry.Format))
        candidates.Add(entry.Format);
    }

    foreach (var mime in entry.MimeTypes)
      _byMimeType.TryAdd(mime, entry.Format);
  }

  /// <summary>Attaches a container's muxer to the entry its reader registered.</summary>
  internal static void RegisterWriter(VideoFormat format, VideoMuxer mux, VideoFileMuxer muxFiles) {
    if (_byFormat.TryGetValue(format, out var entry))
      _byFormat[format] = entry with { Mux = mux, MuxFiles = muxFiles };
  }

  internal static void RegisterCodec(VideoCodecEntry entry) => _codecs.Add(entry);

  internal static void RegisterEncoder(VideoCodecEncoderEntry entry, Func<MediaStreamInfo, bool> accepts) {
    _encoders.Add(entry);
    _encoderRoutes.Add((entry, accepts));
  }

  /// <summary>Sorts the containers into the order detection tries them. Called once, after registration.</summary>
  internal static void BuildDetectionOrder() {
    _detectionOrder = _byFormat.Values
      .OrderBy(e => e.DetectionPriority)
      .ThenBy(e => e.Format.ToString(), StringComparer.Ordinal)
      .ToArray();
    _extendedProbes = _detectionOrder
      .Where(static e => e.MatchesExtendedProbe != null && e.ExtendedProbeLength is > _HEADER_READ_SIZE and <= _MAX_EXTENDED_PROBE)
      .ToArray();
    _extendedProbeLength = _extendedProbes.Length == 0 ? 0 : _extendedProbes.Max(static e => e.ExtendedProbeLength);
  }

  /// <summary>
  /// The containers that declined to decide on the ordinary header but read a longer probe, asked in
  /// detection order once everything else has said the bytes are nothing it knows.
  /// </summary>
  private static VideoFormat _DetectExtended(ReadOnlyMemory<byte> probe, long length) {
    foreach (var entry in _extendedProbes)
      if (probe.Length >= entry.ExtendedProbeLength
          && entry.MatchesExtendedProbe!(probe[..entry.ExtendedProbeLength], length))
        return entry.Format;

    return VideoFormat.Unknown;
  }

  // ============================================================================================
  // Lookup
  // ============================================================================================

  /// <summary>Every registered container that can also be written, in detection order.</summary>
  public static IEnumerable<VideoFormatEntry> WritableFormats => _detectionOrder.Where(static e => e.Mux != null);

  /// <summary>
  /// Writes coded packets into the container <paramref name="format"/> names, chosen at run time.
  /// </summary>
  /// <remarks>
  /// The run-time counterpart of <c>VideoIO.Mux&lt;TWriter&gt;</c> for a caller — a viewer, a
  /// converter — that learns the target container from a person rather than from its own source.
  /// Like that method it remuxes: no decoder or encoder is built.
  /// </remarks>
  /// <exception cref="NotSupportedException">No muxer is registered for <paramref name="format"/>.</exception>
  public static byte[] Mux(
    VideoFormat format,
    IReadOnlyList<MediaStreamInfo> streams,
    IEnumerable<CodedPacket> packets,
    VideoMetadata? metadata = null) {
    var mux = GetEntry(format)?.Mux
      ?? throw new NotSupportedException($"No muxer is registered for the {format} container.");
    return mux(streams, packets, metadata);
  }

  /// <summary>
  /// Writes coded packets into the container <paramref name="format"/> names and stores it at
  /// <paramref name="file"/>, with any companion files the container is stored as beside it.
  /// </summary>
  /// <remarks>
  /// <see cref="Mux"/> answers with one array, which is the whole of nearly every container. A
  /// streaming manifest is a playlist plus the segments it names, and this is the call that writes
  /// all of them where a player looking for them will find them.
  /// </remarks>
  /// <returns>Every file written, <paramref name="file"/> first.</returns>
  /// <exception cref="NotSupportedException">No muxer is registered for <paramref name="format"/>.</exception>
  public static IReadOnlyList<FileInfo> MuxToFile(
    VideoFormat format,
    FileInfo file,
    IReadOnlyList<MediaStreamInfo> streams,
    IEnumerable<CodedPacket> packets,
    VideoMetadata? metadata = null) {
    ArgumentNullException.ThrowIfNull(file);
    var mux = GetEntry(format)?.MuxFiles
      ?? throw new NotSupportedException($"No muxer is registered for the {format} container.");
    return VideoIO.WriteFiles(file, mux(file.Name, streams, packets, metadata));
  }

  /// <summary>
  /// Reads a file into bytes the registry can parse without knowing where it came from.
  /// </summary>
  /// <remarks>
  /// The file itself for nearly every container. A streaming manifest names its segments relative to
  /// its own folder, which is lost once its bytes leave the file, so it comes back with those
  /// references made absolute; everything taking an array here can then still find its segments.
  /// </remarks>
  public static byte[] ReadFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    file = new(file.FullName); // a FileInfo made before the file was written still says it is not there
    if (!file.Exists)
      throw new FileNotFoundException("Video file not found.", file.FullName);

    var format = Detect(file);
    if (format == VideoFormat.Unknown)
      foreach (var candidate in ByExtension(file.Extension)) {
        if (candidate is VideoFormat.LuoDat or VideoFormat.Interspective)
          continue; // .dat is generic; only structure identifies these containers.
        format = candidate;
        break;
      }

    return _byFormat.TryGetValue(format, out var entry) ? entry.ReadSelfContained(file) : File.ReadAllBytes(file.FullName);
  }

  /// <summary>Every registered container, in detection order.</summary>
  public static IEnumerable<VideoFormatEntry> AllFormats => _detectionOrder;

  /// <summary>Every registered codec, in registration order.</summary>
  public static IEnumerable<VideoCodecEntry> AllCodecs => _codecs;

  /// <summary>Every registered encoder, in registration order.</summary>
  /// <remarks>
  /// A table of its own, and shorter than <see cref="AllCodecs"/>: a decoder exists for every codec
  /// a file may already be coded with, while an encoder exists only where writing the codec is both
  /// tractable and worth doing. A codec that both reads and writes appears in both tables under one
  /// <see cref="VideoCodecEntry.CodecName"/>.
  /// </remarks>
  public static IEnumerable<VideoCodecEncoderEntry> AllEncoders => _encoders;

  /// <summary>The entry for a container, or <c>null</c> when nothing registered it.</summary>
  public static VideoFormatEntry? GetEntry(VideoFormat format) => _byFormat.GetValueOrDefault(format);

  /// <summary>The containers that claim an extension, in detection order.</summary>
  public static IReadOnlyList<VideoFormat> ByExtension(string extension) {
    ArgumentNullException.ThrowIfNull(extension);

    if (!extension.StartsWith('.'))
      extension = "." + extension;

    return _candidatesByExtension.TryGetValue(extension, out var candidates) ? candidates : [];
  }

  /// <summary>The container that claims a media type, or <see cref="VideoFormat.Unknown"/>.</summary>
  public static VideoFormat ByMimeType(string mimeType) {
    ArgumentNullException.ThrowIfNull(mimeType);

    return _byMimeType.GetValueOrDefault(mimeType, VideoFormat.Unknown);
  }

  /// <summary>Identifies the container a header belongs to, or <see cref="VideoFormat.Unknown"/>.</summary>
  /// <remarks>
  /// By the bytes only. An extension is a hint a person typed and a container that went by it would
  /// be wrong about every file that was renamed; the signature is what the writer actually wrote.
  /// <para/>
  /// Callers hand whole files to this. Most signatures are in the first few bytes; Filmstrip has a
  /// trailer and SMV follows WAVE audio. None of the input is copied.
  /// </remarks>
  public static VideoFormat Detect(ReadOnlyMemory<byte> data) {
    // CR3 stills share the Canon brand with CRM; the generic MP4 probe
    // must not claim either before the movie-specific identifier is checked.
    if (CrmContainer.HasCanonBrand(data.Span))
      return CrmContainer.IsCanonMovie(data) ? VideoFormat.Crm : VideoFormat.Unknown;

    // Luo DAT has a secondary signature beyond the ordinary probe window.
    if (FileFormat.LuoDat.LuoDatContainer.MatchesSignature(data.Span) == true)
      return VideoFormat.LuoDat;

    // SMV's video header follows the WAVE audio, potentially megabytes beyond the sniff window.
    if (FileFormat.Smv.SmvContainer.MatchesSignature(data.Span) == true)
      return VideoFormat.Smv;

    // Jack Orlando AVX's FLX marker follows a fixed audio preamble.
    if (FileFormat.Avx.AvxContainer.MatchesSignature(data.Span) == true)
      return VideoFormat.Avx;

    var header = data.Length > _HEADER_READ_SIZE ? data[.._HEADER_READ_SIZE] : data;

    foreach (var entry in _detectionOrder) {
      // CD+G has only a weak packet pattern; check it after strong headers and trailers.
      if (entry.Format == VideoFormat.Cdg)
        continue;
      if (entry.MatchesSignature != null) {
        // The container's own opinion outranks the attribute: RIFF alone does not tell an AVI from a
        // WAVE or a WebP, and only the container knows which further bytes decide it.
        // Creative CMV decides on bytes behind its WAVE and JPEG XS on those behind its first picture, which may lie beyond the probe window.
        var verdict = entry.MatchesSignature(entry.Format is VideoFormat.Braw or VideoFormat.Xanth or VideoFormat.Interspective or VideoFormat.CreativeCmv or VideoFormat.JpegXsVideo ? data : header);
        if (verdict == true)
          return entry.Format;
        if (verdict == false)
          continue;
      }

      foreach (var magic in entry.MagicSignatures) {
        if (header.Length < magic.MinHeaderLength)
          continue;

        if (header.Span.Slice(magic.Offset, magic.Signature.Length).SequenceEqual(magic.Signature))
          return entry.Format;
      }
    }

    if (data.Length > _HEADER_READ_SIZE
        && FileFormat.Filmstrip.FilmstripContainer.MatchesTrailer(
          data.Span[^FileFormat.Filmstrip.FilmstripContainer.TrailerLength..],
          data.Length))
      return VideoFormat.Filmstrip;

    // Tiertex SEQ has no magic, but its first chunk is laid out more strictly than the Data East records below.
    if (FileFormat.TiertexSeq.TiertexSeqContainer.MatchesExtendedProbe(data.Span, data.Length))
      return VideoFormat.TiertexSeq;

    // Data East's record signature is beyond the usual 4 KiB probe and some variants are heuristic.
    if (FileFormat.DataEastSegaCd.DataEastSegaCdContainer.MatchesFile(data.Span, data.Length))
      return VideoFormat.DataEastSegaCd;

    if (FileFormat.Cdg.CdgContainer.MatchesSignature(data.Span) == true)
      return VideoFormat.Cdg;

    var extended = _DetectExtended(data, data.Length);
    if (extended != VideoFormat.Unknown)
      return extended;

    return FileFormat.Haf.HafContainer.MatchesFile(data.Span) ? VideoFormat.Haf : VideoFormat.Unknown;
  }

  /// <summary>Identifies the container a file belongs to, reading its head (and trailer, SMV chunk headers or HAF structure when needed).</summary>
  public static VideoFormat Detect(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      return VideoFormat.Unknown;

    using var stream = file.OpenRead();
    var header = new byte[(int)Math.Min(_HEADER_READ_SIZE, stream.Length)];
    stream.ReadExactly(header);
    if (CrmContainer.HasCanonBrand(header))
      return CrmContainer.IsCanonMovie(header) || CrmContainer.IsCanonMovie(file) ? VideoFormat.Crm : VideoFormat.Unknown;

    if (header.AsSpan().StartsWith("luo "u8) && stream.Length >= FileFormat.LuoDat.LuoDatContainer.ProbeSize) {
      var prefixLength = header.Length;
      Array.Resize(ref header, FileFormat.LuoDat.LuoDatContainer.ProbeSize);
      stream.ReadExactly(header.AsSpan(prefixLength));
    }
    if (FileFormat.Avx.AvxContainer.MatchesFile(stream, header))
      return VideoFormat.Avx;

    var detected = Detect(header);
    if (detected == VideoFormat.Cdg)
      detected = VideoFormat.Unknown; // The prefix alone cannot establish the full packet pattern.
    // BRAW is a specialised QuickTime container whose distinguishing sample description
    // may follow an arbitrarily large media atom. Seek over the payload, not through it.
    if (detected is VideoFormat.Mp4 or VideoFormat.Unknown
        && FileFormat.Braw.BrawContainer.MatchesFile(stream))
      return VideoFormat.Braw;

    if (detected != VideoFormat.Unknown)
      return detected;

    if (FileFormat.Smv.SmvContainer.MatchesFile(stream))
      return VideoFormat.Smv;

    if (FileFormat.JpegXsVideo.JpegXsVideoContainer.MatchesFile(stream))
      return VideoFormat.JpegXsVideo;

    // PIC has no magic; its first DCL header can follow a long index and palette.
    if (stream.Length > _HEADER_READ_SIZE && FileFormat.Xanth.XanthContainer.MatchesFile(stream))
      return VideoFormat.Xanth;

    // A signatureless Interspective animation needs its first complete intra picture.
    // Its 16-bit size bounds this extra probe; unrelated DAT files never use extension fallback.
    if (FileFormat.Interspective.InterspectiveContainer.HasHeader(header)
        && stream.Length > header.Length) {
      var prefixLength = header.Length;
      Array.Resize(ref header, (int)Math.Min(stream.Length, FileFormat.Interspective.InterspectiveContainer.MaximumProbeSize));
      stream.Position = prefixLength;
      stream.ReadExactly(header.AsSpan(prefixLength));
      if (FileFormat.Interspective.InterspectiveContainer.MatchesSignature(header) == true)
        return VideoFormat.Interspective;
    }

    // Creative CMV's signature follows its complete WAVE; seek to it rather than reading the audio.
    if (FileFormat.CreativeCmv.CreativeCmvContainer.TryGetVideoOffset(header, out var videoAt)
        && videoAt <= stream.Length - 9) {
      Span<byte> signature = stackalloc byte[9];
      stream.Seek(videoAt, SeekOrigin.Begin);
      stream.ReadExactly(signature);
      if (FileFormat.CreativeCmv.CreativeCmvContainer.HasVideoSignature(signature))
        return VideoFormat.CreativeCmv;
    }

    if (stream.Length > _HEADER_READ_SIZE && stream.CanSeek) {
      Span<byte> trailer = stackalloc byte[FileFormat.Filmstrip.FilmstripContainer.TrailerLength];
      stream.Seek(-FileFormat.Filmstrip.FilmstripContainer.TrailerLength, SeekOrigin.End);
      stream.ReadExactly(trailer);
      if (FileFormat.Filmstrip.FilmstripContainer.MatchesTrailer(trailer, stream.Length))
        return VideoFormat.Filmstrip;
    }

    if (stream.Length >= FileFormat.TiertexSeq.TiertexSeqContainer.ExtendedProbeLength) {
      var chunks = new byte[FileFormat.TiertexSeq.TiertexSeqContainer.ExtendedProbeLength];
      stream.Position = 0;
      stream.ReadExactly(chunks);
      if (FileFormat.TiertexSeq.TiertexSeqContainer.MatchesExtendedProbe(chunks, stream.Length))
        return VideoFormat.TiertexSeq;
    }

    if (stream.Length >= 0x5000) {
      var record = new byte[(int)Math.Min(FileFormat.DataEastSegaCd.DataEastSegaCdContainer.MaximumRecordSize, stream.Length)];
      stream.Seek(0, SeekOrigin.Begin);
      stream.ReadExactly(record);
      if (FileFormat.DataEastSegaCd.DataEastSegaCdContainer.MatchesFile(record, stream.Length))
        return VideoFormat.DataEastSegaCd;
    }

    if (FileFormat.Cdg.CdgContainer.MatchesSignature(header) != false
        && (FileFormat.Cdg.CdgContainer.MatchesSignature(header) == true || file.Extension.Equals(".cdg", StringComparison.OrdinalIgnoreCase))
        && FileFormat.Cdg.CdgContainer.MatchesFile(stream))
      return VideoFormat.Cdg;

    if (_extendedProbeLength > 0 && stream.Length > _HEADER_READ_SIZE && stream.CanSeek) {
      var probe = new byte[(int)Math.Min(_extendedProbeLength, stream.Length)];
      stream.Position = 0;
      stream.ReadExactly(probe);
      var extended = _DetectExtended(probe, stream.Length);
      if (extended != VideoFormat.Unknown)
        return extended;
    }

    return string.Equals(file.Extension, ".haf", StringComparison.OrdinalIgnoreCase)
        && FileFormat.Haf.HafContainer.MatchesFile(File.ReadAllBytes(file.FullName))
      ? VideoFormat.Haf : VideoFormat.Unknown;
  }

  // ============================================================================================
  // Demux
  // ============================================================================================

  /// <summary>The streams a file declares.</summary>
  public static IReadOnlyList<MediaStreamInfo> ReadStreams(byte[] data) => _Entry(data, null).ReadStreams(data);

  /// <summary>Every packet of a file, lazily.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(byte[] data) => _Entry(data, null).ReadPackets(data);

  /// <summary>The packets of one stream of a file, lazily.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(byte[] data, int streamIndex) => _Entry(data, null).ReadStreamPackets(data, streamIndex);

  /// <summary>What a file says about itself.</summary>
  public static VideoMetadata ReadMetadata(byte[] data) => _Entry(data, null).ReadMetadata(data);

  /// <summary>The streams a file declares.</summary>
  public static IReadOnlyList<MediaStreamInfo> ReadStreams(FileInfo file) {
    if (Detect(file) == VideoFormat.Crm)
      return CrmContainer.Streams(CrmContainer.FromFile(file));

    var data = ReadFile(file);
    return _Entry(data, file.Extension).ReadStreams(data);
  }

  /// <summary>What a file says about itself.</summary>
  public static VideoMetadata ReadMetadata(FileInfo file) {
    if (Detect(file) == VideoFormat.Crm)
      return CrmContainer.Metadata(CrmContainer.FromFile(file));

    var data = ReadFile(file);
    return _Entry(data, file.Extension).ReadMetadata(data);
  }

  // ============================================================================================
  // Decode
  // ============================================================================================

  /// <summary>Whether any registered codec takes this stream.</summary>
  public static bool CanDecode(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    foreach (var codec in _codecs)
      if (codec.Accepts(stream))
        return true;

    return false;
  }

  /// <summary>
  /// Builds a decoder for one stream, or refuses the stream by name.
  /// </summary>
  /// <exception cref="NotSupportedException">
  /// No registered codec takes this stream's tag, or the codec that does cannot decode this
  /// particular stream. Either way the message names the four-character code, so a refusal says
  /// which codec is missing rather than only that something is.
  /// </exception>
  public static IVideoFrameDecoder CreateDecoder(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    foreach (var codec in _codecs)
      if (codec.Accepts(stream))
        return codec.CreateDecoder(stream);

    if (_IsDpsPerception(stream))
      throw new NotSupportedException(
        "DPS Perception (CFCC) picture decoding is unsupported: AVI packets may reference external media, "
        + "and the proprietary picture coding is undocumented.");

    if (_IsSirfReference(stream))
      throw new NotSupportedException(
        $"Stream {stream.Index} is coded as Softimage AVI Reference Codec (SIRF); "
        + "the proprietary reference records and external reference media are not supported.");

    // Keep the container's textual identifier, but also name the actual codec when a wrapper
    // such as V_MS/VFW/FOURCC carries a separate FourCC.
    var named = (stream.CodecId, stream.Codec) switch {
      (null, _) => $"'{stream.Codec}' (0x{stream.Codec.Value:X8}, stream handler '{stream.Handler}')",
      (_, var code) when code != CodecTag.None => $"'{stream.CodecId}' / '{code}' (0x{code.Value:X8})",
      _ => $"'{stream.CodecId}'",
    };

    throw new NotSupportedException(
      $"Stream {stream.Index} is coded as {named}, "
      + $"which no registered codec decodes. Decoders present: {string.Join(", ", _codecs.Select(c => c.CodecName))}.");
  }

  // ============================================================================================
  // Encode
  // ============================================================================================

  /// <summary>Whether any registered encoder writes the code a stream description names.</summary>
  public static bool CanEncode(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    return _EncoderFor(stream) != null;
  }

  /// <summary>
  /// Builds an encoder producing the stream described, or refuses the code by name.
  /// </summary>
  /// <remarks>
  /// Chosen by the stream's own <see cref="MediaStreamInfo.Codec"/> — what the caller is asking to
  /// have written — and not by the whole description the way a decoder is chosen. Anything else the
  /// description says that the codec cannot write is the codec's own refusal, thrown from here as
  /// the encoder is built, so a size or a depth it will not write is named rather than discovered on
  /// the first frame.
  /// <para/>
  /// A description naming no codec at all asks for the uncompressed one, whose code is zero — which
  /// is what <see cref="CanDecode"/> does with the same description, since a Windows bitmap's
  /// compression field is zero for the same reason.
  /// </remarks>
  /// <exception cref="NotSupportedException">
  /// No registered encoder writes this code. The message names the four-character code and every
  /// code that is written, so a refusal says which encoder is missing rather than only that one is.
  /// </exception>
  public static IVideoPacketEncoder CreateEncoder(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    var encoder = _EncoderFor(stream);
    if (encoder != null)
      return encoder.CreateEncoder(stream);

    if (_IsDpsPerception(stream))
      throw new NotSupportedException(
        "DPS Perception (CFCC) picture encoding is unsupported: the proprietary picture and reference coding is undocumented.");

    if (_IsSirfReference(stream))
      throw new NotSupportedException(
        $"Stream {stream.Index} asks to be written as Softimage AVI Reference Codec (SIRF); "
        + "writing its proprietary composition records and reference media is not supported.");

    throw new NotSupportedException(
      $"Stream {stream.Index} asks to be written as '{stream.Codec}' (0x{stream.Codec.Value:X8}), "
      + $"which no registered encoder writes. Encoders present: {string.Join(", ", _encoders.Select(e => $"{e.CodecName} ('{e.Codec}')"))}.");
  }

  private static bool _IsDpsPerception(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("CFCC"));

  // SIRF is a reference format, not a raster codec: each packet of the one public sample is the
  // UNC path of a media file on the Avid DS workstation that wrote it. Saying so beats the generic
  // "no decoder" message, which would suggest a codec that could be added.
  private static bool _IsSirfReference(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("SIRF"));

  private static VideoCodecEncoderEntry? _EncoderFor(MediaStreamInfo stream) {
    foreach (var (entry, accepts) in _encoderRoutes)
      if (accepts(stream))
        return entry;

    return null;
  }

  // ============================================================================================
  // Demux + decode
  // ============================================================================================

  /// <summary>Walks the pictures of one stream of a file, decoding each packet as it is reached.</summary>
  public static IEnumerable<DecodedFrame> DecodeFrames(byte[] data, int streamIndex) => _DecodeFrames(data, null, streamIndex);

  /// <summary>Walks the pictures of the first stream of a file that carries any.</summary>
  public static IEnumerable<DecodedFrame> DecodeFrames(byte[] data) => _DecodeFrames(data, null, null);

  /// <summary>Walks the pictures of the first stream of a file that carries any.</summary>
  public static IEnumerable<DecodedFrame> DecodeFrames(FileInfo file) {
    var data = ReadFile(file);
    return _DecodeFrames(data, file.Extension, null);
  }

  /// <summary>Walks the pictures of one stream of a file.</summary>
  public static IEnumerable<DecodedFrame> DecodeFrames(FileInfo file, int streamIndex) {
    var data = ReadFile(file);
    return _DecodeFrames(data, file.Extension, streamIndex);
  }

  private static IEnumerable<DecodedFrame> _DecodeFrames(byte[] data, string? extension, int? streamIndex) {
    var entry = _Entry(data, extension);
    var streams = entry.ReadStreams(data);
    var stream = streamIndex is { } index
      ? streams.FirstOrDefault(s => s.Index == index)
        ?? throw new ArgumentOutOfRangeException(nameof(streamIndex), $"The file has no stream {index}.")
      : streams.FirstOrDefault(s => s.Kind == MediaStreamKind.Video)
        ?? throw new InvalidDataException("The file contains no video stream.");

    return VideoIO.Decode(entry.ReadStreamPackets(data, stream.Index), stream, CreateDecoder);
  }


  /// <summary>The container an opened file belongs to, by its bytes and — failing that — its name.</summary>
  /// <remarks>
  /// The choice every by-file read of this registry makes. Where several containers claim
  /// <paramref name="extension"/>, those whose magic is provably absent are skipped and the first
  /// whose reader accepts the bytes wins, so a signatureless format is not lost to a neighbour that
  /// merely sorts ahead of it.
  /// </remarks>
  /// <returns>The container, or <see cref="VideoFormat.Unknown"/> when neither the bytes nor the name identify one.</returns>
  public static VideoFormat Detect(byte[] data, string extension) {
    ArgumentNullException.ThrowIfNull(extension);
    try {
      return _Entry(data, extension).Format;
    } catch (InvalidDataException) {
      return VideoFormat.Unknown;
    }
  }

  /// <summary>Picks the container an opened file belongs to, by its bytes and — failing that — its name.</summary>
  /// <remarks>
  /// The bytes come first because they are what the writer wrote. The name is consulted only for
  /// containers that have no signature to be recognised by, and one of the two here is exactly that:
  /// a single-frame <c>.mjpg</c> is a valid JPEG byte for byte, so claiming a signature for it would
  /// put it in competition with every photograph in existence and win nothing.
  /// </remarks>
  private static VideoFormatEntry _Entry(byte[] data, string? extension) {
    ArgumentNullException.ThrowIfNull(data);

    var format = Detect(data);
    if (_byFormat.TryGetValue(format, out var entry))
      return entry;

    if (extension != null) {
      // Several containers can share an extension (.mov is QuickTime and three game formats). Skip
      // those whose declared magic is provably absent, then take the first whose reader accepts the
      // bytes; if none does, the first plausible one is returned so its own error explains why.
      var plausible = new List<VideoFormatEntry>();
      VideoFormatEntry? first = null;
      foreach (var candidate in ByExtension(extension)) {
        if (candidate is VideoFormat.LuoDat or VideoFormat.Interspective || !_byFormat.TryGetValue(candidate, out var byName))
          continue;
        first ??= byName;
        if (!_LacksItsMagic(byName, data))
          plausible.Add(byName);
      }

      if (plausible.Count > 1)
        foreach (var candidate in plausible)
          try {
            candidate.ReadStreams(data);
            return candidate;
          } catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentException
            or IndexOutOfRangeException or OverflowException or EndOfStreamException) {
            // Not this one; try the next container that claims the extension.
          }

      if (plausible.Count > 0)
        return plausible[0];
      if (first != null)
        return first;
    }

    throw new InvalidDataException(
      "The data does not begin with any container signature this library recognises"
      + (extension == null ? "." : $", and nothing registered claims '{extension}'."));
  }

  /// <summary>Whether a container declares fixed magic bytes and the data, long enough to show them, carries none.</summary>
  /// <remarks>
  /// Two containers may share an extension. Intelligent Games MOV and QuickTime both claim
  /// <c>.mov</c>, and a QuickTime file opening with a <c>free</c> box is reached by its name alone.
  /// The candidates come in registration order, so the game format would otherwise take every such
  /// file and refuse it, although the bytes already prove it is not one.
  /// </remarks>
  private static bool _LacksItsMagic(VideoFormatEntry entry, ReadOnlySpan<byte> data) {
    if (entry.MagicSignatures.Length == 0)
      return false;

    foreach (var magic in entry.MagicSignatures)
      if (data.Length < magic.MinHeaderLength
          || data.Slice(magic.Offset, magic.Signature.Length).SequenceEqual(magic.Signature))
        return false;

    return true;
  }
}
