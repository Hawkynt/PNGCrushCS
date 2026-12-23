using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Nsv;

/// <summary>Writes an NSV file: an <c>NSVf</c> header with meta data and a TOC 2.0 index, then the frames.</summary>
/// <remarks>
/// One video stream, one audio stream and any number of auxiliary streams (subtitles and other typed
/// data) are carried. Every packet is placed into the NSV frame its timestamp names — the frame number
/// for video and auxiliary data, FFmpeg's audio clock for audio — so a file read by
/// <see cref="NsvContainer"/> is written back frame for frame. A synchronisation frame (<c>NSVs</c>)
/// opens every frame whose video packet is a key frame, and every frame whose sync offset a packet
/// carries; all others are non-synchronisation frames (<c>0xBEEF</c>). Readers count only frames that
/// carry video or audio, so the frames that do must be numbered without gaps; a gap is refused.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class NsvWriter : IVideoContainerWriter<NsvWriter> {

  private const int _MAX_VIDEO = 524288;
  private const int _MAX_AUDIO = 32768;
  private const int _MAX_AUX = 32768;
  private const int _MAX_AUX_CHUNKS = 15;

  private sealed class _Frame {
    public readonly List<(uint Type, ReadOnlyMemory<byte> Data)> Aux = [];
    public ReadOnlyMemory<byte>? Video;
    public readonly List<ReadOnlyMemory<byte>> Audio = [];
    public byte[]? PcmHeader;
    public bool Sync;
    public short SyncOffset;
    public bool HasPayload => this.Video is { Length: > 0 } || this.Audio.Any(static a => a.Length > 0) || this.PcmHeader != null;
  }

  private readonly MediaStreamInfo? _video;
  private readonly MediaStreamInfo? _audio;
  private readonly Dictionary<int, MediaStreamInfo> _aux = [];
  private readonly VideoMetadata _metadata;
  private readonly Rational _rate;
  private readonly byte _rateCode;
  private readonly SortedDictionary<long, _Frame> _frames = [];
  private long _lastVideoFrame = -1;
  private long _lastFrame = -1;
  private short _syncOffset;
  private bool _finished;

  private NsvWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count == 0)
      throw new NotSupportedException("An NSV file needs at least a video or an audio stream.");

    foreach (var stream in streams) {
      if (!stream.ContainerPrivateData.IsEmpty)
        throw new NotSupportedException($"NSV has no place for stream {stream.Index}'s container-private data.");

      switch (stream.Kind) {
        case MediaStreamKind.Video when this._video == null:
          _RequireTypeCode(stream, "video");
          if (stream.Width is < 0 or > ushort.MaxValue || stream.Height is < 0 or > ushort.MaxValue)
            throw new NotSupportedException($"NSV states the picture size in 16 bits; {stream.Width}x{stream.Height} does not fit.");
          this._video = stream;
          break;
        case MediaStreamKind.Audio when this._audio == null:
          _RequireTypeCode(stream, "audio");
          this._audio = stream;
          break;
        case MediaStreamKind.Subtitle or MediaStreamKind.Data:
          _RequireTypeCode(stream, "auxiliary");
          this._aux[stream.Index] = stream;
          break;
        default:
          throw new NotSupportedException(
            $"NSV carries one video stream, one audio stream and typed auxiliary data; stream {stream.Index} ({stream.Kind}) does not fit.");
      }
    }

    if (this._video == null && this._audio == null)
      throw new NotSupportedException("An NSV file needs a video or an audio stream; auxiliary data alone has no frame rate.");

    var timing = this._video ?? this._audio!;
    var rate = timing.FrameRate.IsKnown
      ? timing.FrameRate
      : timing.TimeBase.IsKnown && timing.Kind == MediaStreamKind.Video ? new Rational(timing.TimeBase.Denominator, timing.TimeBase.Numerator) : Rational.Unknown;
    if (!rate.IsKnown || rate.Numerator <= 0 || rate.Denominator <= 0)
      throw new NotSupportedException("NSV needs the frame rate its synchronisation frames state; the stream gives none.");

    this._rateCode = RateCode(rate)
      ?? throw new NotSupportedException($"NSV's frame-rate code cannot state {rate} frames per second; the NSV 2.1 table has no such rate.");
    this._rate = NsvContainer.FrameRateOf(this._rateCode);
    this._metadata = metadata;
  }

  public static string PrimaryExtension => ".nsv";
  public static string[] FileExtensions => [".nsv"];

  public static NsvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  /// <summary>The frame-rate code for <paramref name="rate"/>: an exact match of the code's own (unreduced)
  /// ratio first, then the integer code, then any code of equal value.</summary>
  internal static byte? RateCode(Rational rate) {
    byte? equal = null;
    for (var code = 1; code <= 255; ++code) {
      var candidate = NsvContainer.FrameRateOf((byte)code);
      if (candidate.Numerator == rate.Numerator && candidate.Denominator == rate.Denominator)
        return (byte)code;
      if (equal == null && candidate.Numerator * rate.Denominator == rate.Numerator * candidate.Denominator)
        equal = (byte)code;
    }

    return equal;
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The NSV writer has already been finished.");

    if (this._video?.Index == packet.StreamIndex)
      this._WriteVideo(packet);
    else if (this._audio?.Index == packet.StreamIndex)
      this._WriteAudio(packet);
    else if (this._aux.TryGetValue(packet.StreamIndex, out var aux))
      this._WriteAux(packet, aux);
    else
      throw new InvalidDataException($"Packet stream {packet.StreamIndex} was not declared to the NSV writer.");
  }

  private void _WriteVideo(CodedPacket packet) {
    var number = packet.PresentationTimestamp is { } pts ? this._FrameOf(pts, this._video!.TimeBase) : this._lastVideoFrame + 1;
    var frame = this._At(number);
    if (frame.Video != null)
      throw new InvalidDataException($"NSV frame {number} already holds a video packet.");
    if (packet.Data.Length > _MAX_VIDEO)
      throw new InvalidDataException($"An NSV frame holds at most {_MAX_VIDEO} bytes of video; the packet has {packet.Data.Length}.");

    frame.Video = packet.Data;
    if (packet.IsKeyFrame)
      frame.Sync = true;
    if (packet.ContainerPrivateData.Length == 2) {
      frame.Sync = true;
      frame.SyncOffset = this._syncOffset = BinaryPrimitives.ReadInt16LittleEndian(packet.ContainerPrivateData.Span);
    }

    this._lastVideoFrame = number;
  }

  private void _WriteAudio(CodedPacket packet) {
    var extra = packet.ContainerPrivateData.Span;
    byte[]? pcm = null;
    if (this._audio!.Codec == NsvContainer.PcmTag) {
      if (extra.Length >= 4) {
        pcm = extra[..4].ToArray();
        extra = extra[4..];
      } else {
        if (this._audio.BitsPerSample is <= 0 or > 255 || this._audio.Channels is <= 0 or > 255 || this._audio.SampleRate is <= 0 or > ushort.MaxValue)
          throw new NotSupportedException("NSV PCM audio states bits, channels and a 16-bit sample rate in every frame; the stream gives no usable values.");
        pcm = [(byte)this._audio.BitsPerSample, (byte)this._audio.Channels, (byte)this._audio.SampleRate, (byte)(this._audio.SampleRate >> 8)];
      }
    }

    short? sync = extra.Length == 2 ? BinaryPrimitives.ReadInt16LittleEndian(extra) : null;
    if (extra.Length is not (0 or 2))
      throw new InvalidDataException($"An NSV audio packet's container data is a sync offset of 2 bytes; this one has {extra.Length}.");

    long number;
    if (packet.PresentationTimestamp is { } pts) {
      var native = NsvContainer.AudioTimeBase(this._rate);
      var clock = pts - (long)(sync ?? this._syncOffset) * this._rate.Numerator;
      var unit = 1000L * this._rate.Denominator;
      number = this._audio.TimeBase == native && clock % unit == 0 && clock >= 0
        ? clock / unit
        : this._FrameOf(pts, this._audio.TimeBase);
    } else
      number = this._lastVideoFrame >= 0 && this._frames[this._lastVideoFrame].Audio.Count == 0 ? this._lastVideoFrame : this._lastFrame + 1;

    var frame = this._At(number);
    if (frame.PcmHeader != null && pcm != null && !frame.PcmHeader.AsSpan().SequenceEqual(pcm))
      throw new InvalidDataException($"Two PCM packets with different formats fall into NSV frame {number}.");

    frame.PcmHeader ??= pcm;
    frame.Audio.Add(packet.Data);
    if (sync is { } offset) {
      frame.Sync = true;
      frame.SyncOffset = this._syncOffset = offset;
    }
  }

  private void _WriteAux(CodedPacket packet, MediaStreamInfo stream) {
    var number = packet.PresentationTimestamp is { } pts ? this._FrameOf(pts, stream.TimeBase) : Math.Max(this._lastVideoFrame, 0);
    if (packet.Data.Length > _MAX_AUX)
      throw new InvalidDataException($"An NSV auxiliary chunk holds at most {_MAX_AUX} bytes; the packet has {packet.Data.Length}.");

    var frame = this._At(number);
    if (frame.Aux.Count == _MAX_AUX_CHUNKS)
      throw new InvalidDataException($"An NSV frame holds at most {_MAX_AUX_CHUNKS} auxiliary chunks; frame {number} would get another.");

    frame.Aux.Add((stream.Codec.Value, packet.Data));
  }

  private _Frame _At(long number) {
    if (number < 0 || number > int.MaxValue)
      throw new InvalidDataException($"NSV frame number {number} is outside the frame counter's range.");
    if (!this._frames.TryGetValue(number, out var frame))
      this._frames[number] = frame = new();
    this._lastFrame = Math.Max(this._lastFrame, number);
    return frame;
  }

  /// <summary>The frame a timestamp in <paramref name="timeBase"/> falls into.</summary>
  private long _FrameOf(long timestamp, Rational timeBase) {
    if (!timeBase.IsKnown)
      throw new InvalidDataException("A timestamped NSV packet needs its stream's time base.");

    var numerator = (Int128)timestamp * timeBase.Numerator * this._rate.Numerator;
    var denominator = (Int128)timeBase.Denominator * this._rate.Denominator;
    var quotient = numerator / denominator;
    if (numerator % denominator != 0 && numerator < 0)
      --quotient;
    return (long)quotient;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The NSV writer has already been finished.");
    this._finished = true;

    // Frames carrying video or audio are what the reader counts; they must run 0, 1, 2 … without a gap.
    var ordered = new List<_Frame>();
    _Frame? trailing = null;
    foreach (var (number, frame) in this._frames) {
      if (frame.HasPayload) {
        if (number != ordered.Count)
          throw new InvalidDataException(
            $"NSV frame {number} follows frame {ordered.Count - 1}; NSV counts only frames that carry video or audio and cannot leave a gap.");
        ordered.Add(frame);
      } else if (number == ordered.Count && trailing == null)
        trailing = frame;
      else
        throw new InvalidDataException($"NSV frame {number} holds auxiliary data only, between frames; NSV cannot place it there.");
    }

    // Auxiliary data at the next frame number travels in a frame of its own, which readers skip without counting.
    if (trailing != null)
      ordered.Add(trailing);

    if (ordered.Count > 0)
      ordered[0].Sync = true;

    var body = new MemoryStream();
    var toc = new List<(long Offset, long Frame)>();
    var videoTag = this._video?.Codec.Value ?? NsvContainer.NoneTag.Value;
    var audioTag = this._audio?.Codec.Value ?? NsvContainer.NoneTag.Value;
    Span<byte> header = stackalloc byte[NsvContainer.SyncHeaderSize];
    for (var i = 0; i < ordered.Count; ++i) {
      var frame = ordered[i];
      if (frame.Sync) {
        if (frame.HasPayload)
          toc.Add((body.Length, i));
        "NSVs"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], videoTag);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], audioTag);
        BinaryPrimitives.WriteUInt16LittleEndian(header[12..], (ushort)(this._video?.Width ?? 0));
        BinaryPrimitives.WriteUInt16LittleEndian(header[14..], (ushort)(this._video?.Height ?? 0));
        header[16] = this._rateCode;
        BinaryPrimitives.WriteInt16LittleEndian(header[17..], frame.SyncOffset);
        body.Write(header);
      } else {
        body.WriteByte(0xEF);
        body.WriteByte(0xBE);
      }

      _WritePayload(body, frame);
    }

    var metadata = this._MetadataBytes();
    var tocAllocated = toc.Count == 0 ? 0 : toc.Count * 2 + 1;
    var headerSize = NsvContainer.FileHeaderMinimum + metadata.Length + tocAllocated * 4;
    var output = new byte[headerSize + body.Length];
    var span = output.AsSpan();
    "NSVf"u8.CopyTo(span);
    BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)headerSize);
    BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)output.Length);
    var countedFrames = ordered.Count(static f => f.HasPayload);
    BinaryPrimitives.WriteUInt32LittleEndian(span[12..],
      (uint)Math.Min(uint.MaxValue - 1, (long)Math.Round(countedFrames * 1000.0 * this._rate.Denominator / this._rate.Numerator)));
    BinaryPrimitives.WriteUInt32LittleEndian(span[16..], (uint)metadata.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(span[20..], (uint)tocAllocated);
    BinaryPrimitives.WriteUInt32LittleEndian(span[24..], (uint)toc.Count);
    metadata.CopyTo(span[NsvContainer.FileHeaderMinimum..]);
    var at = NsvContainer.FileHeaderMinimum + metadata.Length;
    if (toc.Count > 0) {
      foreach (var (offset, _) in toc) {
        BinaryPrimitives.WriteUInt32LittleEndian(span[at..], (uint)offset);
        at += 4;
      }

      "TOC2"u8.CopyTo(span[at..]);
      at += 4;
      foreach (var (_, frame) in toc) {
        BinaryPrimitives.WriteUInt32LittleEndian(span[at..], (uint)frame);
        at += 4;
      }
    }

    body.GetBuffer().AsSpan(0, (int)body.Length).CopyTo(span[headerSize..]);
    return output;
  }

  private static void _WritePayload(MemoryStream body, _Frame frame) {
    var auxLength = frame.Aux.Sum(static a => a.Data.Length + 6);
    var videoLength = frame.Video?.Length ?? 0;
    var audioLength = (frame.PcmHeader?.Length ?? 0) + frame.Audio.Sum(static a => a.Length);
    if (audioLength > _MAX_AUDIO)
      throw new InvalidDataException($"An NSV frame holds at most {_MAX_AUDIO} bytes of audio; this one would hold {audioLength}.");

    var auxPlusVideo = auxLength + videoLength;
    if (auxPlusVideo > 0xFFFFF)
      throw new InvalidDataException($"An NSV frame states video and auxiliary data in 20 bits; {auxPlusVideo} bytes do not fit.");

    Span<byte> payload = stackalloc byte[NsvContainer.PayloadHeaderSize];
    payload[0] = (byte)((frame.Aux.Count & 0x0F) | ((auxPlusVideo & 0x0F) << 4));
    BinaryPrimitives.WriteUInt16LittleEndian(payload[1..], (ushort)(auxPlusVideo >> 4));
    BinaryPrimitives.WriteUInt16LittleEndian(payload[3..], (ushort)audioLength);
    body.Write(payload);

    Span<byte> auxHeader = stackalloc byte[6];
    foreach (var (type, data) in frame.Aux) {
      BinaryPrimitives.WriteUInt16LittleEndian(auxHeader, (ushort)data.Length);
      BinaryPrimitives.WriteUInt32LittleEndian(auxHeader[2..], type);
      body.Write(auxHeader);
      body.Write(data.Span);
    }

    if (frame.Video is { } video)
      body.Write(video.Span);
    if (frame.PcmHeader != null)
      body.Write(frame.PcmHeader);
    foreach (var audio in frame.Audio)
      body.Write(audio.Span);
  }

  private byte[] _MetadataBytes() {
    foreach (var entry in this._metadata.ContainerEntries)
      if (entry.Container == "NSV" && entry.Name == "metadata")
        return entry.Value.ToArray();

    var pairs = new List<(string, string)>();
    if (this._metadata.Title is { } title && !this._metadata.TextEntries.Any(static t => t.Keyword.Equals("Title", StringComparison.OrdinalIgnoreCase)))
      pairs.Add(("Title", title));
    foreach (var entry in this._metadata.TextEntries)
      pairs.Add((entry.Keyword, entry.Text));

    var text = new StringBuilder();
    foreach (var (name, value) in pairs) {
      if (name.Length == 0 || name.Contains('=') || char.IsWhiteSpace(name[0]))
        throw new NotSupportedException($"NSV meta data names may not be empty, start with white space or contain '='; '{name}' does.");

      var quote = "`\"'|~^#".FirstOrDefault(c => !value.Contains(c));
      if (quote == '\0')
        throw new NotSupportedException($"The value of NSV meta data '{name}' uses every delimiter character this writer can choose.");

      if (text.Length > 0)
        text.Append(' ');
      text.Append(name).Append('=').Append(quote).Append(value).Append(quote);
    }

    return Encoding.UTF8.GetBytes(text.ToString());
  }

  private static void _RequireTypeCode(MediaStreamInfo stream, string role) {
    Span<byte> code = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(code, stream.Codec.Value);
    if (!NsvContainer.IsTypeCode(code) || stream.Codec == NsvContainer.NoneTag)
      throw new NotSupportedException(
        $"NSV names its {role} format with a four-character type code (letters, digits, '-', '.', '_' or space); stream {stream.Index}'s code {stream.Codec} is not one.");
  }
}
