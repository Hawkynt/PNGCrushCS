using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Nuv;

/// <summary>Copies coded packets into a NuppelVideo or MythTV recording.</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class NuvWriter : IVideoContainerWriter<NuvWriter> {

  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly MemoryStream _output = new();
  private readonly byte[] _header;
  private readonly int[] _counts = new int[3];
  private readonly int _keyFrameDistance;
  private readonly int _extensionOffset = -1;
  private readonly List<(long Offset, int Number)> _seekTable = [];
  private bool _finished;

  private NuvWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 3)
      throw new NotSupportedException("NUV holds one to three streams.");

    this._streams = new List<MediaStreamInfo>(streams).AsReadOnly();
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
        if (stream.Width <= 0 || stream.Height <= 0 || !double.IsFinite(stream.FrameRate.ToDouble()) || stream.FrameRate.ToDouble() < 0)
          throw new NotSupportedException("NUV needs valid video geometry and frame rate.");
        if (!NuvContainer.IsNativeCodec(stream.Codec) && !_Mpeg4(stream.Codec))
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

    var source = streams[0].ContainerPrivateData.Span;
    if (!source.IsEmpty && (source.Length is not (NuvContainer.HeaderSize or NuvContainer.HeaderSize + NuvContainer.ExtensionSize)
        || NuvContainer.MatchesSignature(source) != true))
      throw new NotSupportedException("NUV cannot carry foreign container private data.");

    var myth = source.Length == NuvContainer.HeaderSize + NuvContainer.ExtensionSize
      || (!source.IsEmpty && source[..12].SequenceEqual("MythTVVideo\0"u8))
      || (video != null && (!NuvContainer.IsNativeCodec(video.Codec) || video.Codec.EqualsIgnoringCase(NuvContainer.MythCodec)))
      || (audio != null && (audio.Codec != NuvContainer.PcmCodec || audio.SampleRate != 44100
        || audio.Channels != 2 || audio.BitsPerSample != 16));
    if (myth && video != null && NuvContainer.IsNativeCodec(video.Codec)
        && !video.Codec.EqualsIgnoringCase(NuvContainer.MythCodec))
      throw new NotSupportedException("Original NUV frames lack MythTV RJPG secondary headers; they cannot be packet-copied to a new MythTV variant.");
    this._header = source.IsEmpty ? new byte[NuvContainer.HeaderSize] : source[..NuvContainer.HeaderSize].ToArray();
    var header = this._header.AsSpan();
    (myth ? "MythTVVideo\0"u8 : "NuppelVideo\0"u8).CopyTo(header);
    if (source.IsEmpty) {
      (myth ? "0.07\0"u8 : "0.05\0"u8).CopyTo(header[12..]);
      header[36] = (byte)'P';
      _PutDouble(header[40..], video == null ? 1 : (double)video.Width / video.Height);
      _PutInt(header[68..], 1);
    }
    this._keyFrameDistance = Math.Max(1, _Int(header[68..]));
    _PutInt(header[68..], this._keyFrameDistance);
    _PutInt(header[20..], video?.Width ?? 0);
    _PutInt(header[24..], video?.Height ?? 0);
    _PutDouble(header[48..], video?.FrameRate.ToDouble() ?? 0);
    this._output.Write(header);

    if (video != null || myth)
      this._WriteRecord((byte)'D', (byte)(video != null && NuvContainer.IsNativeCodec(video.Codec) ? 'R' : 'F'),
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

  public static string PrimaryExtension => ".nuv";
  public static string[] FileExtensions => [".nuv"];

  public static NuvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The NUV writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Count)
      throw new InvalidDataException($"NUV has no stream {packet.StreamIndex}.");
    var stream = this._streams[packet.StreamIndex];
    var slot = _Slot(stream.Kind);
    var timestamp = _Milliseconds(packet.PresentationTimestamp, stream.TimeBase);
    if (packet.DecodeTimestamp.HasValue && _Milliseconds(packet.DecodeTimestamp, stream.TimeBase) != timestamp)
      throw new NotSupportedException("NUV has only one packet timestamp, not separate DTS and PTS.");

    var payload = packet.Data.Span;
    Span<byte> header = stackalloc byte[NuvContainer.RecordSize];
    header.Clear();
    if (slot == 0 && NuvContainer.IsNativeCodec(stream.Codec)) {
      if (!packet.ContainerPrivateData.IsEmpty || payload.Length < NuvContainer.RecordSize)
        throw new InvalidDataException("A native NUV packet must contain its codec frame header.");
      payload[..NuvContainer.RecordSize].CopyTo(header);
      payload = payload[NuvContainer.RecordSize..];
      if (header[0] is not ((byte)'V' or (byte)'D') || (_Int(header[8..]) & NuvContainer.MaxPayload) != payload.Length)
        throw new InvalidDataException("Invalid native NUV frame header.");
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
    }

    if (payload.Length > NuvContainer.MaxPayload)
      throw new InvalidDataException("NUV packets have a 24-bit payload size.");
    if (slot != 1 && !(slot == 0 && NuvContainer.IsNativeCodec(stream.Codec))) {
      if (packet.IsKeyFrame)
        header[2] = 0;
      else if (header[2] == 0)
        header[2] = 1;
    }
    BinaryPrimitives.WriteUInt32LittleEndian(header[4..], timestamp);
    _PutInt(header[8..], (_Int(header[8..]) & unchecked((int)0xFF000000)) | payload.Length);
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
      throw new InvalidOperationException("The NUV writer has already been finished.");
    this._finished = true;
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

  private static ReadOnlySpan<byte> _CodecData(MediaStreamInfo stream) {
    var data = stream.CodecPrivateData.Span;
    // The local MPEG-4 encoder describes its packets using a VFW BITMAPINFOHEADER.
    // NUV D/F contains only decoder configuration, not that foreign container wrapper.
    if (!NuvContainer.IsNativeCodec(stream.Codec) && stream.CodecId == "V_MS/VFW/FOURCC"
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

  private static uint _Milliseconds(long? value, Rational timeBase) {
    if (value is not { } timestamp || timeBase.Numerator <= 0 || timeBase.Denominator <= 0)
      throw new NotSupportedException("NUV needs a timestamp with a positive time base.");
    Int128 scaled;
    try {
      scaled = checked((Int128)timestamp * timeBase.Numerator * 1000);
    } catch (OverflowException) {
      throw new NotSupportedException("NUV timestamp exceeds its 32-bit millisecond representation.");
    }
    if (scaled % timeBase.Denominator != 0 || scaled / timeBase.Denominator is var milliseconds && (milliseconds > int.MaxValue || milliseconds < int.MinValue))
      throw new NotSupportedException("NUV timestamp is not representable as a signed 32-bit integer millisecond value.");
    return unchecked((uint)(int)(scaled / timeBase.Denominator));
  }

  private static int _Int(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadInt32LittleEndian(bytes);
  private static void _PutInt(Span<byte> bytes, int value) => BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
  private static void _PutDouble(Span<byte> bytes, double value) => BinaryPrimitives.WriteInt64LittleEndian(bytes, BitConverter.DoubleToInt64Bits(value));
}
