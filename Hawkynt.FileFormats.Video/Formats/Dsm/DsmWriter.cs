using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Dsm;

/// <summary>Multiplexes DirectShow Media (DSM) files after Gabest's specification.</summary>
/// <remarks>
/// The layout is the one the specification gives: FileInfo, then a MediaType packet and an optional
/// StreamInfo packet per stream, Resource and Chapters packets, the samples, and a SyncPoints packet
/// at the end. Every size field takes the fewest bytes that hold it (at least one, as the
/// specification's size length counts from one); timestamps and durations are in 100 ns and take the
/// fewest bytes too, zero for a zero value.
/// <para/>
/// <b>Media types.</b> A stream that comes with a whole DirectShow media type as container-private
/// data (as <see cref="DsmContainer"/> hands them out) is restated byte for byte. Otherwise one is
/// built: video as a VIDEOINFOHEADER over the stream's BITMAPINFOHEADER (its codec private data when
/// that starts with one, else a header made from the stream with the codec private data after it),
/// audio as a WAVEFORMATEX (likewise), subtitles as text with no format block. The subtype is the
/// FourCC or format tag GUID DirectShow builds from the codec tag.
/// <para/>
/// <b>Sync points.</b> Each key sample adds an entry when its time is later than the last entry's:
/// the earliest file position of the latest key sample of every audio and video stream seen so far,
/// so decoding from there reaches a key sample of every stream before the time sought.
/// </remarks>
public sealed class DsmWriter : IVideoContainerWriter<DsmWriter> {

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;
  private readonly MemoryStream _samples = new();
  private readonly long?[] _lastSyncPosition;
  private readonly List<(long Time, long Position)> _syncPoints = [];
  private readonly byte[] _header;
  private bool _finished;

  private DsmWriter(MediaStreamInfo[] streams, VideoMetadata metadata) {
    this._streams = streams;
    this._metadata = metadata;
    this._lastSyncPosition = new long?[streams.Length];
    this._header = this._BuildHeader();
  }

  public static string PrimaryExtension => ".dsm";
  public static string[] FileExtensions => [".dsm"];

  public static DsmWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count == 0)
      throw new NotSupportedException("A DSM file needs at least one stream.");
    if (streams.Count > 256)
      throw new NotSupportedException($"DSM stream ids are one byte; {streams.Count} streams do not fit.");

    var copy = new MediaStreamInfo[streams.Count];
    for (var i = 0; i < streams.Count; ++i) {
      var s = streams[i] ?? throw new ArgumentException($"Stream {i} is null.", nameof(streams));
      if (s.Index != i)
        throw new NotSupportedException($"Stream {i} carries index {s.Index}; DSM stream ids follow the stream order.");
      copy[i] = s;
    }

    return new(copy, metadata ?? VideoMetadata.Empty);
  }

  public void WritePacket(CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(packet);
    if (this._finished)
      throw new InvalidOperationException("The DSM writer has already finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Length)
      throw new ArgumentOutOfRangeException(nameof(packet), $"Stream {packet.StreamIndex} was not declared.");

    var stream = this._streams[packet.StreamIndex];
    long? time = packet.PresentationTimestamp is { } pts ? _To100ns(pts, stream.TimeBase) : null;
    var duration = packet.Duration is { } d && time != null ? Math.Max(0, _To100ns(d, stream.TimeBase)) : 0;
    if (packet.IsKeyFrame && time == null)
      throw new NotSupportedException("A DSM sync point must have a timestamp (dsm.txt, Sample notes).");

    var timeLength = time is { } t ? _ByteLength((ulong)Math.Abs(t), 0) : 0;
    var durationLength = time == null ? 0 : _ByteLength((ulong)duration, 0);
    if (timeLength > 7 || durationLength > 7)
      throw new NotSupportedException("A DSM timestamp or duration takes at most seven bytes.");

    var position = this._header.Length + this._samples.Length;
    var body = new byte[2 + timeLength + durationLength + packet.Data.Length];
    body[0] = (byte)packet.StreamIndex;
    body[1] = (byte)((packet.IsKeyFrame ? 0x80 : 0) | (time is null or < 0 ? 0x40 : 0) | (timeLength << 3) | durationLength);
    if (time is { } value) {
      _WriteBigEndian(body.AsSpan(2, timeLength), (ulong)Math.Abs(value));
      _WriteBigEndian(body.AsSpan(2 + timeLength, durationLength), (ulong)duration);
    }

    packet.Data.Span.CopyTo(body.AsSpan(2 + timeLength + durationLength));
    _WritePacket(this._samples, DsmContainer.SampleType, body);

    if (packet.IsKeyFrame && time is { } syncTime && stream.Kind is MediaStreamKind.Video or MediaStreamKind.Audio) {
      this._lastSyncPosition[packet.StreamIndex] = position;
      long earliest = long.MaxValue;
      foreach (var last in this._lastSyncPosition)
        if (last is { } p && p < earliest)
          earliest = p;
      if (this._syncPoints.Count == 0 || syncTime > this._syncPoints[^1].Time)
        this._syncPoints.Add((syncTime, earliest));
    }
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The DSM writer has already finished.");
    this._finished = true;

    var footer = new MemoryStream();
    if (this._syncPoints.Count != 0) {
      var body = new MemoryStream();
      long previousTime = 0, previousPosition = 0;
      Span<byte> buffer = stackalloc byte[8];
      foreach (var (time, position) in this._syncPoints) {
        var timeDelta = time - previousTime;
        var positionDelta = position - previousPosition;
        if (positionDelta < 0)
          positionDelta = 0;
        previousTime = time;
        previousPosition += positionDelta;
        var tl = _ByteLength((ulong)Math.Abs(timeDelta), 0);
        var pl = _ByteLength((ulong)positionDelta, 0);
        body.WriteByte((byte)((timeDelta < 0 ? 0x80 : 0) | (tl << 4) | (pl << 1)));
        _WriteBigEndian(buffer[..tl], (ulong)Math.Abs(timeDelta));
        body.Write(buffer[..tl]);
        _WriteBigEndian(buffer[..pl], (ulong)positionDelta);
        body.Write(buffer[..pl]);
      }

      _WritePacket(footer, DsmContainer.SyncPointsType, body.ToArray());
    }

    var result = new byte[this._header.Length + this._samples.Length + footer.Length];
    this._header.CopyTo(result, 0);
    this._samples.GetBuffer().AsSpan(0, (int)this._samples.Length).CopyTo(result.AsSpan(this._header.Length));
    footer.GetBuffer().AsSpan(0, (int)footer.Length).CopyTo(result.AsSpan(this._header.Length + (int)this._samples.Length));
    return result;
  }

  private byte[] _BuildHeader() {
    var output = new MemoryStream();

    var info = new MemoryStream();
    info.WriteByte(DsmContainer.Version);
    var hasTitle = false;
    foreach (var entry in this._metadata.TextEntries)
      if (entry.Keyword.Length == 4 && Encoding.UTF8.GetByteCount(entry.Keyword) == 4) {
        hasTitle |= entry.Keyword == "TITL";
        _WritePair(info, entry.Keyword, entry.Text);
      }
    if (!hasTitle && this._metadata.Title is { } title)
      _WritePair(info, "TITL", title);
    _WritePacket(output, DsmContainer.FileInfoType, info.ToArray());

    foreach (var stream in this._streams) {
      var mediaType = stream.ContainerPrivateData.Length >= 52 ? stream.ContainerPrivateData.ToArray() : _BuildMediaType(stream);
      var body = new byte[1 + mediaType.Length];
      body[0] = (byte)stream.Index;
      mediaType.CopyTo(body, 1);
      _WritePacket(output, DsmContainer.MediaTypeType, body);

      var pairs = new MemoryStream();
      pairs.WriteByte((byte)stream.Index);
      if (stream.Name is { Length: > 0 } name)
        _WritePair(pairs, "NAME", name);
      if (stream.Language is { Length: > 0 } language)
        _WritePair(pairs, "LANG", language);
      if (pairs.Length > 1)
        _WritePacket(output, DsmContainer.StreamInfoType, pairs.ToArray());
    }

    var rawResources = false;
    foreach (var entry in this._metadata.ContainerEntries) {
      if (entry.Container != "DSM")
        continue;
      if (entry.Name == "resource") {
        _WritePacket(output, DsmContainer.ResourceType, entry.Value.Span);
        rawResources = true;
      } else if (entry.Name == "chapters")
        _WritePacket(output, DsmContainer.ChaptersType, entry.Value.Span);
    }

    if (!rawResources)
      foreach (var cover in this._metadata.CoverArt) {
        var body = new MemoryStream();
        body.WriteByte(0);
        _WriteString(body, cover.Kind ?? "cover");
        _WriteString(body, cover.Description ?? string.Empty);
        _WriteString(body, cover.MimeType ?? "application/octet-stream");
        body.Write(cover.Data);
        _WritePacket(output, DsmContainer.ResourceType, body.ToArray());
      }

    return output.ToArray();
  }

  /// <summary>Builds a DirectShow media type (without the stream id) for a stream that brought none.</summary>
  private static byte[] _BuildMediaType(MediaStreamInfo stream) {
    Guid major, formatType;
    byte[] format;
    var subtype = Guid.Empty;
    var temporal = false;
    switch (stream.Kind) {
      case MediaStreamKind.Video: {
        if (stream.Codec == CodecTag.None)
          throw new NotSupportedException($"DSM video stream {stream.Index} needs a FourCC to name its subtype.");
        major = DsmContainer.MediaTypeVideo;
        formatType = DsmContainer.FormatVideoInfo;
        subtype = DsmContainer.SubtypeOf(stream.Codec.Value);
        var bitmap = _BitmapHeaderOf(stream);
        format = new byte[48 + bitmap.Length];
        var frameTime = stream.FrameRate.Numerator > 0 && stream.FrameRate.Denominator > 0
          ? (long)Math.Round(10_000_000.0 * stream.FrameRate.Denominator / stream.FrameRate.Numerator) : 0;
        BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(8), stream.Width);
        BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(12), stream.Height);
        BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(24), stream.Width);
        BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(28), stream.Height);
        BinaryPrimitives.WriteInt64LittleEndian(format.AsSpan(40), frameTime);
        bitmap.CopyTo(format, 48);
        temporal = true;
        break;
      }
      case MediaStreamKind.Audio: {
        major = DsmContainer.MediaTypeAudio;
        formatType = DsmContainer.FormatWaveFormatEx;
        format = _WaveFormatOf(stream);
        subtype = DsmContainer.SubtypeOf(BinaryPrimitives.ReadUInt16LittleEndian(format));
        break;
      }
      case MediaStreamKind.Subtitle:
        major = DsmContainer.MediaTypeText;
        formatType = DsmContainer.FormatNone;
        format = stream.CodecPrivateData.ToArray();
        break;
      default:
        throw new NotSupportedException(
          $"DSM stream {stream.Index} is {stream.Kind}; without a DirectShow media type in its container data there is no way to describe it.");
    }

    var mediaType = new byte[52 + format.Length];
    major.TryWriteBytes(mediaType);
    subtype.TryWriteBytes(mediaType.AsSpan(16));
    BinaryPrimitives.WriteUInt32BigEndian(mediaType.AsSpan(32), (temporal ? 0x40000000u : 0) | (stream.Kind == MediaStreamKind.Audio ? 0x80000000u | 1 : 0));
    formatType.TryWriteBytes(mediaType.AsSpan(36));
    format.CopyTo(mediaType, 52);
    return mediaType;
  }

  private static byte[] _BitmapHeaderOf(MediaStreamInfo stream) {
    var cpd = stream.CodecPrivateData.Span;
    if (cpd.Length >= 40 && BinaryPrimitives.ReadUInt32LittleEndian(cpd) is >= 40 and var size && size <= (uint)cpd.Length)
      return cpd.ToArray();

    var bitmap = new byte[40 + cpd.Length];
    BinaryPrimitives.WriteInt32LittleEndian(bitmap, 40);
    BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(4), stream.Width);
    BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(8), stream.Height);
    BinaryPrimitives.WriteUInt16LittleEndian(bitmap.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(bitmap.AsSpan(14), (ushort)(stream.BitsPerPixel > 0 ? stream.BitsPerPixel : 24));
    BinaryPrimitives.WriteUInt32LittleEndian(bitmap.AsSpan(16), stream.Codec.Value);
    var bits = stream.BitsPerPixel > 0 ? stream.BitsPerPixel : 24;
    BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(20), (int)Math.Min(int.MaxValue, (long)stream.Width * stream.Height * bits / 8));
    cpd.CopyTo(bitmap.AsSpan(40));
    return bitmap;
  }

  private static byte[] _WaveFormatOf(MediaStreamInfo stream) {
    var cpd = stream.CodecPrivateData.Span;
    if (cpd.Length >= 18 && BinaryPrimitives.ReadUInt16LittleEndian(cpd) == stream.Codec.Value)
      return cpd.ToArray();
    if (stream.Codec.Value is 0 or > 0xFFFF)
      throw new NotSupportedException($"DSM audio stream {stream.Index} needs a WAVE format tag as its codec, or a WAVEFORMATEX in its codec private data.");
    if (cpd.Length > 0xFFFF)
      throw new NotSupportedException("A WAVEFORMATEX carries at most 65535 bytes after it.");

    var wave = new byte[18 + cpd.Length];
    var blockAlign = stream.Channels * stream.BitsPerSample / 8;
    BinaryPrimitives.WriteUInt16LittleEndian(wave, (ushort)stream.Codec.Value);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(2), (ushort)stream.Channels);
    BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(4), stream.SampleRate);
    BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(8), stream.SampleRate * blockAlign);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(12), (ushort)blockAlign);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(14), (ushort)stream.BitsPerSample);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(16), (ushort)cpd.Length);
    cpd.CopyTo(wave.AsSpan(18));
    return wave;
  }

  private static long _To100ns(long value, Rational timeBase) {
    if (timeBase.Numerator <= 0 || timeBase.Denominator <= 0)
      throw new NotSupportedException("A DSM stream needs a time base to turn its timestamps into 100 ns units.");
    var scaled = (Int128)value * timeBase.Numerator * 10_000_000;
    var result = scaled >= 0 ? scaled / timeBase.Denominator : -((-scaled + timeBase.Denominator - 1) / timeBase.Denominator);
    if (result > long.MaxValue / 2 || result < long.MinValue / 2)
      throw new NotSupportedException("The timestamp does not fit a DSM sample.");
    return (long)result;
  }

  internal static int _ByteLength(ulong value, int minimum) {
    var length = 8;
    while (length > minimum && (value >> ((length - 1) * 8)) == 0)
      --length;
    return length;
  }

  private static void _WriteBigEndian(Span<byte> target, ulong value) {
    for (var i = target.Length - 1; i >= 0; --i) {
      target[i] = (byte)value;
      value >>= 8;
    }
  }

  private static void _WritePacket(Stream output, int type, ReadOnlySpan<byte> body) {
    var sizeLength = _ByteLength((ulong)body.Length, 1);
    output.Write(DsmContainer.SyncWord);
    output.WriteByte((byte)((type << 3) | (sizeLength - 1)));
    Span<byte> size = stackalloc byte[8];
    _WriteBigEndian(size[..sizeLength], (ulong)body.Length);
    output.Write(size[..sizeLength]);
    output.Write(body);
  }

  private static void _WritePair(Stream output, string id, string value) {
    output.Write(Encoding.ASCII.GetBytes(id));
    _WriteString(output, value);
  }

  private static void _WriteString(Stream output, string value) {
    output.Write(Encoding.UTF8.GetBytes(value.Replace("\0", string.Empty, StringComparison.Ordinal)));
    output.WriteByte(0);
  }
}
