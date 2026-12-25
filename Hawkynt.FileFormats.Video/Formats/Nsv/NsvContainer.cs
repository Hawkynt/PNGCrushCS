using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Nsv;

/// <summary>Demultiplexes Nullsoft Streaming Video (NSV) files and headerless NSV streams.</summary>
/// <remarks>
/// The bitstream walk — resynchronisation on <c>NSVs</c>/<c>0xBEEF</c>, the frame-rate code, the frame
/// counter that only payload-carrying frames advance and the key flag that only synchronisation frames
/// set — is adapted from FFmpeg libavformat/nsvdec.c (LGPL-2.1-or-later); the field meanings follow
/// Nullsoft's NSV 2.1 specification. See SPEC.md and THIRD-PARTY-NOTICE.FFmpeg-NSV.txt beside this file.
/// <para/>
/// Packets keep the frame they came from: a video packet is stamped with its frame number, an audio
/// packet with FFmpeg's audio clock (frame number times 1000/rate plus the a/v sync offset of the last
/// synchronisation frame), an auxiliary chunk with its frame number. The sync offset itself travels as
/// two bytes of container data on the first payload of every synchronisation frame, and a PCM frame's
/// four-byte format header as container data on its audio packet, so a remux rebuilds the same frames.
/// </remarks>
[FormatDetectionPriority(150)]
[FormatMimeType("video/nsv")]
public sealed class NsvContainer : IVideoContainerReader<NsvContainer> {

  internal const int FileHeaderMinimum = 28;
  internal const int SyncHeaderSize = 19;
  internal const int PayloadHeaderSize = 5;
  internal const int MaxResync = 500 * 1024;

  internal static readonly CodecTag NoneTag = CodecTag.FromCharacters("NONE");
  internal static readonly CodecTag PcmTag = CodecTag.FromCharacters("PCM ");
  internal static readonly CodecTag AavTag = CodecTag.FromCharacters("AAV ");
  internal static readonly CodecTag SubtitleTag = CodecTag.FromCharacters("SUBT");

  /// <summary>The program configuration element FFmpeg's demuxer supplies for <c>AAV </c> audio.</summary>
  private static readonly byte[] _AavProgramConfig = [
    0x12, 0x00, 0x05, 0x08, 0x48, 0x00,
    0x20, 0x00, 0xC6, 0x40, 0x04, 0x4C,
    0x61, 0x76, 0x63, 0x56, 0xE5, 0x00,
    0x00, 0x00,
  ];

  /// <summary>One NSV frame as the walk found it.</summary>
  internal readonly record struct Frame(
    int Number, bool Sync, short SyncOffset, int AuxAt, int AuxCount, int VideoAt, int VideoLength, int AudioAt, int AudioLength);

  /// <summary>One entry of the file header's table of contents.</summary>
  /// <param name="Offset">Byte offset in the file.</param>
  /// <param name="FrameNumber">The frame the entry points at (TOC 2.0), or <c>null</c> for a TOC 1.0 entry, which is a time slot.</param>
  public readonly record struct TocEntry(long Offset, long? FrameNumber);

  private readonly List<Frame> _frames;
  private readonly MediaStreamInfo[] _streams;
  private readonly int _video;
  private readonly int _audio;
  private readonly Dictionary<uint, int> _auxStreams;
  private readonly string? _truncation;

  private NsvContainer(ReadOnlyMemory<byte> data) {
    this.Data = data;
    var span = data.Span;
    var at = 0;
    if (span.Length >= 4 && span[..4].SequenceEqual("NSVf"u8))
      at = this._ReadFileHeader(span);

    var frames = new List<Frame>();
    var auxOrder = new List<uint>();
    var auxSeen = new HashSet<uint>();
    CodecTag videoTag = NoneTag, audioTag = NoneTag;
    int width = 0, height = 0;
    var rate = Rational.Unknown;
    var haveStreams = false;
    short syncOffset = 0;
    var number = 0;
    string? truncation = null;
    ReadOnlyMemory<byte> pcmHeader = default;

    while (true) {
      var (kind, next) = _Resync(span, at);
      if (kind == _Sync.None)
        break;

      at = next;
      bool sync;
      if (kind == _Sync.SyncFrame) {
        if (at + SyncHeaderSize - 4 > span.Length) {
          truncation = $"the synchronisation frame header at byte {at - 4} runs past the end of the {span.Length}-byte file";
          break;
        }

        var header = span.Slice(at, SyncHeaderSize - 4);
        if (!haveStreams) {
          videoTag = new(BinaryPrimitives.ReadUInt32LittleEndian(header));
          audioTag = new(BinaryPrimitives.ReadUInt32LittleEndian(header[4..]));
          width = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
          height = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
          rate = FrameRateOf(header[12]);
          if (videoTag == NoneTag && audioTag == NoneTag)
            throw new InvalidDataException("The first NSV synchronisation frame declares neither video nor audio.");
          haveStreams = true;
        }

        syncOffset = BinaryPrimitives.ReadInt16LittleEndian(header[13..]);
        at += SyncHeaderSize - 4;
        sync = true;
      } else {
        // A non-synchronisation frame before the first synchronisation frame cannot be placed: the
        // stream's formats are not known yet. FFmpeg skips it the same way.
        if (!haveStreams)
          continue;
        sync = false;
      }

      if (at + PayloadHeaderSize > span.Length) {
        truncation = $"the frame payload header at byte {at} runs past the end of the {span.Length}-byte file";
        break;
      }

      var auxCount = span[at] & 0x0F;
      var auxPlusVideo = (BinaryPrimitives.ReadUInt16LittleEndian(span[(at + 1)..]) << 4) | (span[at] >> 4);
      var audioLength = (int)BinaryPrimitives.ReadUInt16LittleEndian(span[(at + 3)..]);
      var payload = at + PayloadHeaderSize;
      if ((long)payload + auxPlusVideo + audioLength > span.Length) {
        truncation = $"the frame at byte {at} declares {auxPlusVideo + audioLength} payload byte(s) but only {span.Length - payload} remain";
        break;
      }

      var auxAt = payload;
      var cursor = payload;
      var videoLength = auxPlusVideo;
      var bad = false;
      for (var i = 0; i < auxCount; ++i) {
        if (cursor + 6 > payload + auxPlusVideo) {
          bad = true;
          break;
        }

        var size = BinaryPrimitives.ReadUInt16LittleEndian(span[cursor..]);
        var type = BinaryPrimitives.ReadUInt32LittleEndian(span[(cursor + 2)..]);
        if (videoLength < size + 6) {
          bad = true;
          break;
        }

        videoLength -= size + 6;
        cursor += size + 6;
        if (auxSeen.Add(type))
          auxOrder.Add(type);
      }

      if (bad) {
        truncation = $"the auxiliary chunks of the frame at byte {at} run past its declared {auxPlusVideo}-byte video and auxiliary data";
        break;
      }

      var audioAt = payload + auxPlusVideo;
      if (audioTag == PcmTag && audioLength >= 4 && pcmHeader.IsEmpty)
        pcmHeader = data.Slice(audioAt, 4);

      at = audioAt + audioLength;
      var counts = videoLength != 0 || audioLength != 0;
      frames.Add(new(number, sync, syncOffset, auxAt, auxCount, cursor, videoLength, audioAt, audioLength));

      // A frame with neither video nor audio — auxiliary data alone or nothing at all — does not
      // advance the frame counter: FFmpeg re-synchronises past it as though it were not there.
      if (counts)
        ++number;
    }

    if (!haveStreams)
      throw new InvalidDataException(truncation != null
        ? $"No complete NSV synchronisation frame was found: {truncation}."
        : "No NSV synchronisation frame (NSVs) was found within the resynchronisation window.");

    this._frames = frames;
    this._truncation = truncation;
    this.Width = width;
    this.Height = height;
    this.FrameRate = rate;
    this.FrameCount = number;

    var streams = new List<MediaStreamInfo>();
    var videoTimeBase = rate.IsKnown ? Reduce(rate.Denominator, rate.Numerator) : Rational.Unknown;
    this._video = -1;
    if (videoTag != NoneTag) {
      this._video = streams.Count;
      streams.Add(new() {
        Index = streams.Count, Kind = MediaStreamKind.Video, Codec = videoTag, Handler = videoTag,
        Width = width, Height = height, BitsPerPixel = 24,
        TimeBase = videoTimeBase, FrameRate = rate,
      });
    }

    this._audio = -1;
    if (audioTag != NoneTag) {
      this._audio = streams.Count;
      var pcm = pcmHeader.Span;
      streams.Add(new() {
        Index = streams.Count, Kind = MediaStreamKind.Audio, Codec = audioTag, Handler = audioTag,
        TimeBase = AudioTimeBase(rate),
        FrameRate = rate,
        SampleRate = audioTag == AavTag ? 44100 : pcm.Length == 4 ? BinaryPrimitives.ReadUInt16LittleEndian(pcm[2..]) : 0,
        Channels = pcm.Length == 4 ? pcm[1] : 0,
        BitsPerSample = pcm.Length == 4 ? pcm[0] : 0,
        CodecPrivateData = audioTag == AavTag ? _AavProgramConfig : ReadOnlyMemory<byte>.Empty,
      });
    }

    this._auxStreams = [];
    foreach (var type in auxOrder) {
      var tag = new CodecTag(type);
      this._auxStreams[type] = streams.Count;
      streams.Add(new() {
        Index = streams.Count, Kind = tag == SubtitleTag ? MediaStreamKind.Subtitle : MediaStreamKind.Data,
        Codec = tag, Handler = tag, TimeBase = videoTimeBase, FrameRate = rate,
      });
    }

    this._streams = [.. streams];
  }

  public ReadOnlyMemory<byte> Data { get; }

  /// <summary>Whether the file opens with an <c>NSVf</c> file header (otherwise it is a bare stream).</summary>
  public bool HasFileHeader { get; private set; }

  /// <summary>The file header's own length, the offset its table of contents counts from.</summary>
  public int FileHeaderSize { get; private set; }

  /// <summary>The <c>file_size</c> field of the file header (0xFFFFFFFF: unknown).</summary>
  public uint DeclaredFileSize { get; private set; }

  /// <summary>The <c>file_len_ms</c> field of the file header (0xFFFFFFFF: unknown).</summary>
  public uint DeclaredLengthMilliseconds { get; private set; }

  /// <summary>The meta data string of the file header, verbatim.</summary>
  public ReadOnlyMemory<byte> MetadataBytes { get; private set; }

  /// <summary>The name/value pairs of the meta data, in file order.</summary>
  public IReadOnlyList<(string Name, string Value)> MetadataPairs { get; private set; } = [];

  /// <summary>The used entries of the table of contents, with the file header size already added.</summary>
  public IReadOnlyList<TocEntry> TableOfContents { get; private set; } = [];

  /// <summary>Whether the table of contents is the TOC 2.0 form that names each entry's frame.</summary>
  public bool HasExtendedToc { get; private set; }

  public int Width { get; }
  public int Height { get; }

  /// <summary>The frame rate of the first synchronisation frame, exactly as its code defines it (unreduced).</summary>
  public Rational FrameRate { get; }

  /// <summary>The number of frames that carry video or audio, which is what the frame counter counts.</summary>
  public int FrameCount { get; }

  public static string PrimaryExtension => ".nsv";
  public static string[] FileExtensions => [".nsv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length >= 4 && (header[..4].SequenceEqual("NSVf"u8) || header[..4].SequenceEqual("NSVs"u8)))
      return true;

    // A stream picked up mid-air: a synchronisation frame whose types are NSV type codes and whose
    // payload ends exactly where the next frame begins.
    for (var i = 1; i + SyncHeaderSize + PayloadHeaderSize <= header.Length; ++i) {
      if (!header.Slice(i, 4).SequenceEqual("NSVs"u8)
          || !IsTypeCode(header.Slice(i + 4, 4)) || !IsTypeCode(header.Slice(i + 8, 4)))
        continue;

      var p = i + SyncHeaderSize;
      var length = ((BinaryPrimitives.ReadUInt16LittleEndian(header[(p + 1)..]) << 4) | (header[p] >> 4))
                   + BinaryPrimitives.ReadUInt16LittleEndian(header[(p + 3)..]);
      var end = p + PayloadHeaderSize + length;
      if (end + 4 <= header.Length
          && ((header[end] == 0xEF && header[end + 1] == 0xBE) || header.Slice(end, 4).SequenceEqual("NSVs"u8)))
        return true;
    }

    return null;
  }

  /// <summary>How far a stream recorded mid-air is searched for its first synchronisation frame (real captures put it 5 to 36 KiB in).</summary>
  public static int ExtendedProbeLength => 64 * 1024;

  public static bool MatchesExtendedProbe(ReadOnlySpan<byte> probe, long length) => MatchesSignature(probe) == true;

  public static NsvContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static NsvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static NsvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("NSV file not found.", file.FullName);

    return new(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(NsvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static VideoMetadata Metadata(NsvContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    string? title = null;
    var texts = new List<TextMetadataEntry>();
    foreach (var (name, value) in container.MetadataPairs) {
      if (title == null && name.Equals("Title", StringComparison.OrdinalIgnoreCase))
        title = value;
      texts.Add(new(name, value));
    }

    var streams = new List<MediaStreamMetadata>();
    foreach (var stream in container._streams)
      streams.Add(new(stream.Index, stream.Kind, stream.Codec));

    return new() {
      Title = title,
      Duration = container.HasFileHeader && container.DeclaredLengthMilliseconds != uint.MaxValue
        ? TimeSpan.FromMilliseconds(container.DeclaredLengthMilliseconds)
        : null,
      TextEntries = texts,
      Streams = streams,
      ContainerEntries = container.HasFileHeader
        ? [new("NSV", "metadata", 0, container.MetadataBytes)]
        : [],
    };
  }

  public static IEnumerable<CodedPacket> ReadPackets(NsvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Walk();
  }

  /// <summary>The frame a seek to <paramref name="frameNumber"/> starts decoding at: the last synchronisation
  /// frame at or before it, found through the TOC 2.0 entries where the file has them.</summary>
  public static int KeyFrameAtOrBefore(NsvContainer container, int frameNumber) {
    ArgumentNullException.ThrowIfNull(container);

    if (container.HasExtendedToc) {
      long best = 0;
      foreach (var entry in container.TableOfContents)
        if (entry.FrameNumber is { } f && f <= frameNumber && f > best)
          best = f;
      return (int)best;
    }

    var result = 0;
    foreach (var frame in container._frames)
      if (frame.Number <= frameNumber && frame.Sync && (frame.VideoLength != 0 || frame.AudioLength != 0))
        result = frame.Number;
      else if (frame.Number > frameNumber)
        break;

    return result;
  }

  /// <summary>Decodes a frame-rate code (NSV 2.1 appendix B), unreduced as FFmpeg keeps it.</summary>
  internal static Rational FrameRateOf(byte code) {
    if ((code & 0x80) == 0)
      return code == 0 ? Rational.Unknown : new(code, 1);

    var t = (code & 0x7F) >> 2;
    long numerator = t < 16 ? 1 : t - 15;
    long denominator = t < 16 ? t + 1 : 1;
    if ((code & 1) != 0) {
      numerator *= 1000;
      denominator *= 1001;
    }

    numerator *= (code & 3) switch { 3 => 24, 2 => 25, _ => 30 };
    return new(numerator, denominator);
  }

  /// <summary>A ratio in lowest terms.</summary>
  internal static Rational Reduce(long numerator, long denominator) {
    long a = Math.Abs(numerator), b = Math.Abs(denominator);
    while (b != 0)
      (a, b) = (b, a % b);
    return a == 0 ? new(numerator, denominator) : new(numerator / a, denominator / a);
  }

  /// <summary>The audio time base FFmpeg gives an NSV audio stream: one over 1000 times the frame-rate numerator.</summary>
  internal static Rational AudioTimeBase(Rational rate) => rate.IsKnown ? new(1, rate.Numerator * 1000) : Rational.Unknown;

  /// <summary>Whether four bytes are a valid NSV type code (NSV 2.1 appendix C).</summary>
  internal static bool IsTypeCode(ReadOnlySpan<byte> code) {
    if (code.Length != 4 || code[0] == (byte)' ')
      return false;

    foreach (var c in code)
      if (!(c is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9'
            or (byte)'-' or (byte)'.' or (byte)'_' or (byte)' '))
        return false;

    return true;
  }

  private IEnumerable<CodedPacket> _Walk() {
    var data = this.Data;
    var rate = this.FrameRate;
    foreach (var frame in this._frames) {
      var span = data.Span;
      var cursor = frame.AuxAt;
      for (var i = 0; i < frame.AuxCount; ++i) {
        var size = BinaryPrimitives.ReadUInt16LittleEndian(span[cursor..]);
        var type = BinaryPrimitives.ReadUInt32LittleEndian(span[(cursor + 2)..]);
        if (this._auxStreams.TryGetValue(type, out var auxStream))
          yield return new(auxStream, data.Slice(cursor + 6, size), frame.Number, frame.Number, IsKeyFrame: true);
        cursor += size + 6;
        span = data.Span;
      }

      ReadOnlyMemory<byte> syncBytes = default;
      if (frame.Sync) {
        var bytes = new byte[2];
        BinaryPrimitives.WriteInt16LittleEndian(bytes, frame.SyncOffset);
        syncBytes = bytes;
      }

      var syncPending = frame.Sync;
      if (frame.VideoLength != 0 && this._video >= 0) {
        yield return new(this._video, data.Slice(frame.VideoAt, frame.VideoLength), frame.Number, frame.Number,
          IsKeyFrame: frame.Sync, ContainerPrivateData: syncPending ? syncBytes : default);
        syncPending = false;
      }

      if (frame.AudioLength != 0 && this._audio >= 0) {
        var audio = data.Slice(frame.AudioAt, frame.AudioLength);
        ReadOnlyMemory<byte> pcm = default;
        if (this._streams[this._audio].Codec == PcmTag && audio.Length >= 4) {
          pcm = audio[..4];
          audio = audio[4..];
        }

        var clock = rate.IsKnown ? frame.Number * 1000L * rate.Denominator + (long)frame.SyncOffset * rate.Numerator : (long?)null;
        ReadOnlyMemory<byte> extra = pcm;
        if (syncPending) {
          var combined = new byte[pcm.Length + 2];
          pcm.Span.CopyTo(combined);
          syncBytes.Span.CopyTo(combined.AsSpan(pcm.Length));
          extra = combined;
        }

        yield return new(this._audio, audio, clock, clock, IsKeyFrame: true, ContainerPrivateData: extra);
      }
    }

    if (this._truncation != null)
      throw new InvalidDataException($"The NSV stream is truncated: {this._truncation}.");
  }

  private enum _Sync { None, SyncFrame, NonSyncFrame }

  /// <summary>Scans for the next frame start the way FFmpeg's <c>nsv_resync</c> does.</summary>
  private static (_Sync Kind, int Next) _Resync(ReadOnlySpan<byte> span, int at) {
    uint window = 0;
    var limit = Math.Min(span.Length, at + MaxResync);
    for (var i = at; i < limit; ++i) {
      window = (window << 8) | span[i];
      if ((window & 0xFFFF) == 0xEFBE && i > at)
        return (_Sync.NonSyncFrame, i + 1);
      if (window == 0x4E535673 && i >= at + 3)
        return (_Sync.SyncFrame, i + 1);
    }

    return (_Sync.None, span.Length);
  }

  private int _ReadFileHeader(ReadOnlySpan<byte> span) {
    if (span.Length < FileHeaderMinimum)
      throw new InvalidDataException($"An NSVf file header is at least {FileHeaderMinimum} bytes; the file has {span.Length}.");

    var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(span[4..]);
    var fileSize = BinaryPrimitives.ReadUInt32LittleEndian(span[8..]);
    var lengthMs = BinaryPrimitives.ReadUInt32LittleEndian(span[12..]);
    var metadataLength = BinaryPrimitives.ReadUInt32LittleEndian(span[16..]);
    var tocAllocated = BinaryPrimitives.ReadUInt32LittleEndian(span[20..]);
    var tocUsed = BinaryPrimitives.ReadUInt32LittleEndian(span[24..]);
    if (headerSize < FileHeaderMinimum || headerSize > span.Length)
      throw new InvalidDataException(
        $"The NSVf header declares itself {headerSize} bytes long; it must be at least {FileHeaderMinimum} and fit in the {span.Length}-byte file.");
    if (metadataLength > headerSize - FileHeaderMinimum)
      throw new InvalidDataException($"The NSVf header's {metadataLength} byte(s) of meta data do not fit in its {headerSize} bytes.");

    var at = FileHeaderMinimum;
    this.MetadataBytes = this.Data.Slice(at, (int)metadataLength);
    this.MetadataPairs = ParseMetadata(span.Slice(at, (int)metadataLength));
    at += (int)metadataLength;

    // FFmpeg reads the used entries whatever the allocated count says; a table that would run past
    // the header is damage rather than an index.
    var toc = new List<TocEntry>();
    if (tocUsed > 0) {
      if (tocUsed > (headerSize - at) / 4)
        throw new InvalidDataException($"The NSVf table of contents declares {tocUsed} entries, more than its header holds.");

      var offsets = new uint[tocUsed];
      for (var i = 0; i < offsets.Length; ++i)
        offsets[i] = BinaryPrimitives.ReadUInt32LittleEndian(span[(at + i * 4)..]);
      at += offsets.Length * 4;

      var extended = tocAllocated > tocUsed && at + 4 <= headerSize
                     && span.Slice(at, 4).SequenceEqual("TOC2"u8)
                     && (headerSize - at - 4) / 4 >= tocUsed;
      for (var i = 0; i < offsets.Length; ++i)
        toc.Add(new((long)offsets[i] + headerSize,
          extended ? BinaryPrimitives.ReadUInt32LittleEndian(span[(at + 4 + i * 4)..]) : null));
      this.HasExtendedToc = extended;
    }

    this.HasFileHeader = true;
    this.FileHeaderSize = (int)headerSize;
    this.DeclaredFileSize = fileSize;
    this.DeclaredLengthMilliseconds = lengthMs;
    this.TableOfContents = toc;
    return (int)headerSize;
  }

  /// <summary>Splits NSV meta data (<c>NAME=&lt;C&gt;VALUE&lt;C&gt;</c>, NSV 2.1 section 2.1.1) into pairs.</summary>
  internal static List<(string Name, string Value)> ParseMetadata(ReadOnlySpan<byte> text) {
    var result = new List<(string, string)>();
    var p = 0;
    while (p < text.Length) {
      while (p < text.Length && text[p] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or 0)
        ++p;

      var equals = text[p..].IndexOf((byte)'=');
      if (equals <= 0 || p + equals + 1 >= text.Length)
        break;

      var name = Encoding.UTF8.GetString(text.Slice(p, equals));
      p += equals + 1;
      var quote = text[p++];
      var close = text[p..].IndexOf(quote);
      if (close < 0)
        break;

      result.Add((name, Encoding.UTF8.GetString(text.Slice(p, close))));
      p += close + 1;
    }

    return result;
  }
}
