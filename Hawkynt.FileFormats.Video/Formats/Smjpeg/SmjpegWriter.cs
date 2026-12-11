using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Smjpeg;

/// <summary>Writes Motion JPEG video (and optional PCM/ADPCM audio) packets as a Loki SDL SMJPEG file.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class SmjpegWriter : IVideoContainerWriter<SmjpegWriter> {

  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly MemoryStream _output = new();
  private readonly int _videoIndex = -1;
  private readonly int _audioIndex = -1;
  private readonly long _frameCountOffset = -1;
  private uint _videoFrameCount;
  private uint _maxDurationMs;
  private bool _finished;

  private SmjpegWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2)
      throw new NotSupportedException($"SMJPEG holds at most one video stream and one audio stream; received {streams.Count}.");

    this._streams = streams;
    for (var i = 0; i < streams.Count; ++i) {
      var s = streams[i];
      if (s.Index != i)
        throw new NotSupportedException("SMJPEG stream indices must be consecutive starting at 0.");
      if (s.Kind == MediaStreamKind.Video) {
        if (this._videoIndex >= 0)
          throw new NotSupportedException("SMJPEG supports at most one video stream.");
        if (!s.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("MJPG"))
            && !s.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("jpeg"))
            && !s.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("JFIF")))
          throw new NotSupportedException($"SMJPEG video requires Motion JPEG ('MJPG'), not '{s.Codec}'.");
        if (s.Width is <= 0 or > ushort.MaxValue || s.Height is <= 0 or > ushort.MaxValue)
          throw new NotSupportedException($"SMJPEG dimensions must fit in 1..65535; received {s.Width}x{s.Height}.");
        this._videoIndex = i;
      } else if (s.Kind == MediaStreamKind.Audio) {
        if (this._audioIndex >= 0)
          throw new NotSupportedException("SMJPEG supports at most one audio stream.");
        this._audioIndex = i;
      } else {
        throw new NotSupportedException($"SMJPEG does not support stream kind {s.Kind}.");
      }
    }

    // Main 16-byte header: magic(8), version(4)=0, durationMs(4)=0 (patched in Finish).
    this._output.Write(SmjpegContainer.Magic);
    _WriteU32Be(this._output, 0);
    _WriteU32Be(this._output, 0);

    foreach (var entry in metadata.TextEntries) {
      var text = entry.Keyword == "comment" ? entry.Text : $"{entry.Keyword} = {entry.Text}";
      var ascii = Encoding.ASCII.GetBytes(text);
      if (ascii.Length is > 0 and <= 512) {
        _WriteU32Le(this._output, SmjpegContainer.TagTxt);
        _WriteU32Be(this._output, (uint)ascii.Length);
        this._output.Write(ascii);
      }
    }

    for (var i = 0; i < streams.Count; ++i) {
      var s = streams[i];
      if (s.Kind == MediaStreamKind.Video) {
        _WriteU32Le(this._output, SmjpegContainer.TagVid);
        _WriteU32Be(this._output, 12);
        this._frameCountOffset = this._output.Position;
        _WriteU32Be(this._output, 0); // nb_frames patched in Finish
        _WriteU16Be(this._output, checked((ushort)s.Width));
        _WriteU16Be(this._output, checked((ushort)s.Height));
        _WriteU32Le(this._output, SmjpegContainer.TagJfif);
      } else if (s.Kind == MediaStreamKind.Audio) {
        _WriteU32Le(this._output, SmjpegContainer.TagSnd);
        _WriteU32Be(this._output, 8);
        _WriteU16Be(this._output, checked((ushort)Math.Clamp(s.SampleRate > 0 ? s.SampleRate : 22050, 1, ushort.MaxValue)));
        this._output.WriteByte((byte)(s.BitsPerSample > 0 ? s.BitsPerSample : 16));
        this._output.WriteByte((byte)(s.Channels > 0 ? s.Channels : 1));
        _WriteU32Le(this._output, s.Codec.Value != 0 ? s.Codec.Value : 0x454E4F4Eu); // "NONE"
      }
    }

    _WriteU32Le(this._output, SmjpegContainer.TagHend);
  }

  public static string PrimaryExtension => ".smj";
  public static string[] FileExtensions => [".smj", ".smjpeg", ".mjpg"];

  public static SmjpegWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("SMJPEG writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Count)
      throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex, "Packet names no declared SMJPEG stream.");

    var s = this._streams[packet.StreamIndex];
    var isVideo = packet.StreamIndex == this._videoIndex;
    var ptsMs = _ToMilliseconds(packet.PresentationTimestamp ?? (isVideo ? this._videoFrameCount : 0), s);

    _WriteU32Le(this._output, isVideo ? SmjpegContainer.TagVidD : SmjpegContainer.TagSndD);
    _WriteU32Be(this._output, ptsMs);
    _WriteU32Be(this._output, checked((uint)packet.Data.Length));
    this._output.Write(packet.Data.Span);

    var stepMs = isVideo && s.FrameRate is { IsKnown: true, Numerator: > 0, Denominator: > 0 }
      ? (uint)Math.Max(1, Math.Round(1000.0 * s.FrameRate.Denominator / s.FrameRate.Numerator))
      : 40u;
    this._maxDurationMs = Math.Max(this._maxDurationMs, ptsMs + stepMs);
    if (isVideo)
      ++this._videoFrameCount;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("SMJPEG writer has already been finished.");
    this._finished = true;

    _WriteU32Le(this._output, SmjpegContainer.TagDone);
    var bytes = this._output.ToArray();
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12, 4), this._maxDurationMs);
    if (this._frameCountOffset >= 0)
      BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan((int)this._frameCountOffset, 4), this._videoFrameCount);

    return bytes;
  }

  private static uint _ToMilliseconds(long timestamp, MediaStreamInfo stream) {
    if (timestamp <= 0)
      return 0;
    if (stream.TimeBase is { IsKnown: true, Numerator: > 0, Denominator: > 0 })
      return checked((uint)Math.Round(timestamp * 1000.0 * stream.TimeBase.Numerator / stream.TimeBase.Denominator));
    if (stream.FrameRate is { IsKnown: true, Numerator: > 0, Denominator: > 0 })
      return checked((uint)Math.Round(timestamp * 1000.0 * stream.FrameRate.Denominator / stream.FrameRate.Numerator));
    return checked((uint)(timestamp * 40));
  }

  private static void _WriteU16Be(Stream s, ushort v) {
    Span<byte> b = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16BigEndian(b, v);
    s.Write(b);
  }

  private static void _WriteU32Be(Stream s, uint v) {
    Span<byte> b = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(b, v);
    s.Write(b);
  }

  private static void _WriteU32Le(Stream s, uint v) {
    Span<byte> b = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(b, v);
    s.Write(b);
  }
}
