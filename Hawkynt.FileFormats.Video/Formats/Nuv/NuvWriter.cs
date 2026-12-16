using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace FileFormat.Nuv;

/// <summary>Copies coded packets into a NuppelVideo or MythTV recording: native RTJPEG or MPEG-4
/// video, PCM or MP3 audio and opaque text.</summary>
public sealed class NuvWriter : IVideoContainerWriter<NuvWriter> {
  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly MemoryStream _output = new();
  private readonly int[] _counts = new int[3];
  private readonly bool _hasVideo;
  private readonly int _keyFrameDistance;
  private readonly int _extensionOffset = -1;
  private readonly List<(long Offset, int Number)> _seekTable = [];
  private bool _finished;

  public static string PrimaryExtension => ".nuv";
  public static string[] FileExtensions => [".nuv"];

  public static NuvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  private NuvWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 3)
      throw new NotSupportedException("NUV holds one to three streams.");

    this._streams = [.. streams];
    MediaStreamInfo? video = null, audio = null;
    var previousKind = -1;
    for (var i = 0; i < streams.Count; ++i) {
      var stream = streams[i];
      var kind = _Slot(stream.Kind);
      if (stream.Index != i || kind <= previousKind)
        throw new NotSupportedException("NUV requires at most one stream of each kind, ordered video, audio, text.");
      previousKind = kind;
      this._counts[kind] = -1;
      if (kind == 0) {
        video = stream;
        if (!_IsNative(stream) && !_Mpeg4(stream.Codec))
          throw new NotSupportedException($"NUV video codec {stream.Codec} is not supported for muxing.");
      } else if (kind == 1) {
        audio = stream;
        if (stream.Codec != NuvContainer.PcmCodec && stream.Codec != NuvContainer.Mp3Codec)
          throw new NotSupportedException($"NUV audio codec {stream.Codec} is not supported for muxing.");
        if (stream.SampleRate <= 0 || stream.Channels <= 0 || stream.BitsPerSample < 0)
          throw new NotSupportedException("NUV needs valid audio geometry.");
      } else if (stream.Codec != NuvContainer.TextCodec)
        throw new NotSupportedException($"NUV text codec {stream.Codec} is not supported.");
      if (kind != 0 && !stream.CodecPrivateData.IsEmpty)
        throw new NotSupportedException("NUV cannot store independent audio or text codec configuration.");
      if (i != 0 && !stream.ContainerPrivateData.IsEmpty)
        throw new NotSupportedException("NUV only supports its own file-level private data on the first stream.");
    }
    this._hasVideo = video != null;

    var width = 0;
    var height = 0;
    var fps = 0d;
    if (video != null) {
      if (_IsNative(video))
        (width, height) = NuvVideoDecoder.Geometry(video.Width, video.Height);
      else if ((width = video.Width) <= 0 || (height = video.Height) <= 0)
        throw new NotSupportedException("NUV needs valid video geometry.");
      fps = video.FrameRate.ToDouble();
      if (!(fps > 0) && video.TimeBase.ToDouble() > 0)
        fps = 1 / video.TimeBase.ToDouble();
      if (!double.IsFinite(fps) || fps <= 0 || fps > 10000)
        throw new NotSupportedException("NUV writer requires a positive frame rate.");
    }

    var source = streams[0].ContainerPrivateData.Span;
    if (!source.IsEmpty && (source.Length is not (NuvContainer.HeaderSize or NuvContainer.HeaderSize + NuvContainer.ExtensionSize)
        || NuvContainer.MatchesSignature(source) != true))
      throw new NotSupportedException("NUV cannot carry foreign container private data.");

    var mythTag = video != null && video.Codec.EqualsIgnoringCase(NuvVideoDecoder.MythTag);
    var myth = source.Length == NuvContainer.HeaderSize + NuvContainer.ExtensionSize
      || (!source.IsEmpty && source.StartsWith("MythTVVideo\0"u8))
      || (video != null && (!_IsNative(video) || mythTag))
      || (audio != null && (audio.Codec != NuvContainer.PcmCodec || audio.SampleRate != 44100
        || audio.Channels != 2 || audio.BitsPerSample != 16));
    if (myth && video != null && _IsNative(video) && !mythTag)
      throw new NotSupportedException("Original NUV frames lack MythTV RJPG secondary headers; they cannot be packet-copied to a new MythTV variant.");

    var header = source.IsEmpty ? new byte[NuvContainer.HeaderSize] : source[..NuvContainer.HeaderSize].ToArray();
    var span = header.AsSpan();
    (myth ? "MythTVVideo\0"u8 : "NuppelVideo\0"u8).CopyTo(span);
    if (source.IsEmpty) {
      (myth ? "0.07\0"u8 : "0.05\0"u8).CopyTo(span[12..]);
      _PutInt(span[28..], width);
      _PutInt(span[32..], height);
      span[36] = (byte)'P';
      _PutDouble(span[40..], video == null ? 1 : (double)width / height);
      _PutInt(span[68..], 1);
    }
    this._keyFrameDistance = Math.Max(1, BinaryPrimitives.ReadInt32LittleEndian(span[68..]));
    _PutInt(span[68..], this._keyFrameDistance);
    _PutInt(span[20..], width);
    _PutInt(span[24..], height);
    _PutDouble(span[48..], fps);
    this._output.Write(header);

    if (video != null || myth)
      this._WriteRecord((byte)'D', (byte)(video != null && _IsNative(video) ? 'R' : 'F'),
        video == null ? ReadOnlySpan<byte>.Empty : _CodecData(video));
    if (myth) {
      var extension = source.Length > NuvContainer.HeaderSize
        ? source[NuvContainer.HeaderSize..].ToArray() : new byte[NuvContainer.ExtensionSize];
      var ext = extension.AsSpan();
      if (source.Length <= NuvContainer.HeaderSize)
        _PutInt(ext, 1);
      BinaryPrimitives.WriteUInt32LittleEndian(ext[4..], video == null ? 0 : video.Codec.Value);
      BinaryPrimitives.WriteUInt32LittleEndian(ext[8..], audio?.Codec.Value ?? 0);
      _PutInt(ext[12..], audio?.SampleRate ?? 0);
      _PutInt(ext[16..], audio?.BitsPerSample ?? 0);
      _PutInt(ext[20..], audio?.Channels ?? 0);
      ext.Slice(60, 16).Clear(); // Original offsets do not describe the new packet layout.
      this._extensionOffset = checked((int)this._output.Position + NuvContainer.RecordSize);
      this._WriteRecord((byte)'X', 0, ext);
    }
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("NUV writer is finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Count)
      throw new InvalidDataException($"NUV has no stream {packet.StreamIndex}.");
    var stream = this._streams[packet.StreamIndex];
    var slot = _Slot(stream.Kind);
    var native = slot == 0 && _IsNative(stream);

    var payload = packet.Data.Span;
    Span<byte> header = stackalloc byte[NuvContainer.RecordSize];
    header.Clear();
    if (native) {
      // A native packet is the whole codec record, its 12-byte frame header included.
      if (!packet.ContainerPrivateData.IsEmpty || payload.Length < NuvContainer.RecordSize
          || NuvVideoDecoder.PayloadLength(payload) != payload.Length - NuvContainer.RecordSize
          || !(payload[0] == (byte)'V' || payload[0] == (byte)'D' && payload[1] == (byte)'R'))
        throw new InvalidDataException("Invalid NUV video or quantizer record.");
      payload[..NuvContainer.RecordSize].CopyTo(header);
      payload = payload[NuvContainer.RecordSize..];
    } else {
      var type = (byte)(slot == 0 ? 'V' : slot == 1 ? 'A' : 'T');
      if (!packet.ContainerPrivateData.IsEmpty) {
        if (packet.ContainerPrivateData.Length != NuvContainer.RecordSize || packet.ContainerPrivateData.Span[0] != type)
          throw new NotSupportedException("NUV cannot carry foreign packet private data.");
        packet.ContainerPrivateData.Span.CopyTo(header);
      } else {
        header[0] = type;
        header[1] = (byte)(slot == 0 ? '4' : slot == 1 && stream.Codec == NuvContainer.Mp3Codec ? '3' : '0');
      }
      if (payload.Length > NuvContainer.MaxPayload)
        throw new InvalidDataException("NUV packets have a 24-bit payload size.");
      // Native records carry their own key byte; audio is always a restart point.
      if (slot != 1) {
        if (packet.IsKeyFrame)
          header[2] = 0;
        else if (header[2] == 0)
          header[2] = 1;
      }
      _PutInt(header[8..], (BinaryPrimitives.ReadInt32LittleEndian(header[8..]) & unchecked((int)0xFF000000)) | payload.Length);
    }

    // A native record without a timestamp keeps the one in its own frame header.
    if (packet.PresentationTimestamp.HasValue || !native) {
      var timestamp = _Milliseconds(packet.PresentationTimestamp, stream.TimeBase);
      if (packet.DecodeTimestamp.HasValue && _Milliseconds(packet.DecodeTimestamp, stream.TimeBase) != timestamp)
        throw new NotSupportedException("NUV has only one packet timestamp, not separate DTS and PTS.");
      BinaryPrimitives.WriteInt32LittleEndian(header[4..], timestamp);
    }

    if (header[0] == 'V' && header[2] == 0 && packet.IsKeyFrame) {
      var ordinal = Math.Max(0, this._counts[0]);
      this._output.Write("RTjjjjjjjjjj"u8);
      var offset = this._output.Position;
      this._WriteRecord((byte)'S', (byte)'V', ReadOnlySpan<byte>.Empty, (uint)ordinal);
      if (this._extensionOffset >= 0 && ordinal % this._keyFrameDistance == 0
          && this._seekTable.Count < NuvContainer.MaxPayload / 12)
        this._seekTable.Add((offset, ordinal / this._keyFrameDistance));
    }
    if (header[0] != 'D')
      this._counts[slot] = this._counts[slot] < 0 ? 1 : checked(this._counts[slot] + 1);
    this._output.Write(header);
    this._output.Write(payload);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("NUV writer is finished.");
    this._finished = true;
    if (this._hasVideo && this._counts[0] <= 0)
      throw new InvalidDataException("NUV requires at least one video frame.");
    if (this._seekTable.Count != 0) {
      var position = this._output.Position;
      var table = new byte[this._seekTable.Count * 12];
      for (var i = 0; i < this._seekTable.Count; ++i) {
        var entry = table.AsSpan(i * 12, 12);
        BinaryPrimitives.WriteInt64LittleEndian(entry, this._seekTable[i].Offset);
        _PutInt(entry[8..], this._seekTable[i].Number);
      }
      this._WriteRecord((byte)'Q', 0, table);
      BinaryPrimitives.WriteInt64LittleEndian(this._output.GetBuffer().AsSpan(this._extensionOffset + 60), position);
    }
    var header = this._output.GetBuffer().AsSpan(0, NuvContainer.HeaderSize);
    for (var i = 0; i < this._counts.Length; ++i)
      _PutInt(header[(56 + 4 * i)..], this._counts[i]);
    return this._output.ToArray();
  }

  private void _WriteRecord(byte type, byte subtype, ReadOnlySpan<byte> payload, uint timestamp = 0) {
    if (payload.Length > NuvContainer.MaxPayload)
      throw new InvalidDataException("NUV configuration exceeds the 24-bit record size.");
    Span<byte> header = stackalloc byte[NuvContainer.RecordSize];
    header.Clear();
    header[0] = type;
    header[1] = subtype;
    BinaryPrimitives.WriteUInt32LittleEndian(header[4..], timestamp);
    _PutInt(header[8..], payload.Length);
    this._output.Write(header);
    this._output.Write(payload);
  }

  private static bool _IsNative(MediaStreamInfo stream)
    => NuvContainer.IsNativeCodec(stream.Codec) || NuvVideoDecoder.Accepts(stream);

  private static ReadOnlySpan<byte> _CodecData(MediaStreamInfo stream) {
    var data = stream.CodecPrivateData.Span;
    // The local MPEG-4 encoder describes its packets using a VFW BITMAPINFOHEADER.
    // NUV D/F contains only decoder configuration, not that foreign container wrapper.
    if (!_IsNative(stream) && stream.CodecId == "V_MS/VFW/FOURCC"
        && data.Length >= 40 && _Int(data) >= 40 && _Int(data) <= data.Length)
      return data[_Int(data)..];
    return data;
  }

  private static int _Slot(MediaStreamKind kind) => kind switch {
    MediaStreamKind.Video => 0,
    MediaStreamKind.Audio => 1,
    MediaStreamKind.Subtitle => 2,
    _ => throw new NotSupportedException($"NUV cannot carry a {kind} stream."),
  };

  private static bool _Mpeg4(CodecTag codec)
    => codec.ToString().ToUpperInvariant() is "FMP4" or "XVID" or "DIVX" or "DX50" or "MP4V" or "M4S2" or "MP4S"
      or "3IV2" or "FVFW" or "RMP4" or "XVIX" or "BLZ0" or "DM4V" or "DXGM" or "HDX4" or "SEDG" or "SMP4" or "WV1F";

  /// <summary>Rounds a timestamp to the signed 32-bit millisecond clock NUV records carry.</summary>
  private static int _Milliseconds(long? value, Rational timeBase) {
    if (value is not { } timestamp || timeBase.Numerator <= 0 || timeBase.Denominator <= 0)
      throw new NotSupportedException("NUV needs a timestamp with a positive time base.");
    Int128 scaled;
    try {
      scaled = checked((Int128)timestamp * timeBase.Numerator * 2000);
    } catch (OverflowException) {
      throw new NotSupportedException("NUV timestamp exceeds its 32-bit millisecond representation.");
    }
    // Round half away from zero: (2 * value + sign * denominator) / (2 * denominator).
    var milliseconds = (scaled + (scaled < 0 ? -timeBase.Denominator : timeBase.Denominator)) / (2 * (Int128)timeBase.Denominator);
    if (milliseconds > int.MaxValue || milliseconds < int.MinValue)
      throw new NotSupportedException("NUV timestamp exceeds its signed 32-bit millisecond representation.");
    return (int)milliseconds;
  }

  private static int _Int(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadInt32LittleEndian(bytes);
  private static void _PutInt(Span<byte> bytes, int value) => BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
  private static void _PutDouble(Span<byte> bytes, double value) => BinaryPrimitives.WriteInt64LittleEndian(bytes, BitConverter.DoubleToInt64Bits(value));
}
