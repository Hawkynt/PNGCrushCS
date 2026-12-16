using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Jv;

/// <summary>Writes Bitmap Brothers JV by copying coded video and PCM8 audio into indexed chunks.</summary>
public sealed class JvWriter : IVideoContainerWriter<JvWriter> {

  private sealed class _Slot {
    internal CodedPacket? Audio;
    internal CodedPacket? Video;
  }

  private readonly Dictionary<int, _Slot> _slots = [];
  private readonly MediaStreamInfo _video;
  private readonly int _sampleRate, _delay;
  private readonly int? _audioIndex;
  private int _count, _nextVideoSlot;
  private bool _finished;

  private JvWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    MediaStreamInfo? audio = null, video = null;
    foreach (var stream in streams)
      switch (stream.Kind) {
        case MediaStreamKind.Audio when audio == null:
          audio = stream;
          break;
        case MediaStreamKind.Video when video == null:
          video = stream;
          break;
        default:
          throw new NotSupportedException($"JV cannot carry an additional {stream.Kind} stream.");
      }

    if (video == null || video.Index < 0 || audio != null && (audio.Index < 0 || audio.Index == video.Index))
      throw new NotSupportedException("JV requires a coded video stream and optionally one PCM8 stream with a distinct index.");
    this._video = video;
    this._audioIndex = audio?.Index;
    // The format always declares an audio stream. Silent films use an empty PCM8 track.
    this._sampleRate = 8000;
    if (audio != null) {
      if (audio.Codec != JvContainer.AudioCodec || audio.Channels != 1 || audio.BitsPerSample != 8
          || audio.SampleRate is <= 0 or > ushort.MaxValue)
        throw new NotSupportedException("JV supports only unsigned mono PCM8 at a 16-bit sample rate.");
      if (audio.TimeBase.Denominator <= 0 || (Int128)audio.TimeBase.Numerator * audio.SampleRate != audio.TimeBase.Denominator)
        throw new NotSupportedException("JV audio timestamps must count samples.");
      this._sampleRate = audio.SampleRate;
    }

    if (!(this._video.Codec.EqualsIgnoringCase(JvContainer.VideoCodec)
          || this._video.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("jv  "))
          || string.Equals(this._video.CodecId, "jv", StringComparison.OrdinalIgnoreCase))
        || this._video.Width is <= 0 or > ushort.MaxValue
        || this._video.Height is <= 0 or > ushort.MaxValue)
      throw new NotSupportedException("JV requires coded JV video with 16-bit dimensions.");
    var timeBase = this._video.TimeBase;
    var milliseconds = (Int128)timeBase.Numerator * 1000;
    if (timeBase.Denominator <= 0 || milliseconds <= 0 || milliseconds % timeBase.Denominator != 0
        || milliseconds / timeBase.Denominator > ushort.MaxValue)
      throw new NotSupportedException("JV frame timing must be a positive whole number of milliseconds.");
    this._delay = (int)(milliseconds / timeBase.Denominator);

    if (this._video.DeclaredFrameCount is < 0 or > ushort.MaxValue)
      throw new NotSupportedException("JV frame index is limited to 65535 slots.");
    this._count = (int)(this._video.DeclaredFrameCount ?? 0);
    var privateHeader = this._video.ContainerPrivateData;
    if (!privateHeader.IsEmpty && (privateHeader.Length != JvContainer.HeaderSize
        || JvContainer.MatchesSignature(privateHeader.Span) != true))
      throw new NotSupportedException("Unrecognized JV container-private header.");
  }

  public static string PrimaryExtension => ".jv";
  public static string[] FileExtensions => [".jv"];

  public static JvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The JV writer has already been finished.");
    if (packet.DecodeTimestamp != null && packet.DecodeTimestamp != packet.PresentationTimestamp)
      throw new InvalidDataException("JV does not support reordered timestamps.");

    switch (packet.StreamIndex) {
      case var streamIndex when streamIndex == this._audioIndex: {
        if (packet.Data.Length is <= 0 or > 0xFFFFFF || packet.PresentationTimestamp is null or < 0)
          throw new InvalidDataException("Invalid JV PCM8 packet length or timestamp.");
        if (packet.Duration != null && packet.Duration != packet.Data.Length)
          throw new InvalidDataException("JV PCM8 duration must equal its sample count.");

        var privateData = packet.ContainerPrivateData;
        if (!privateData.IsEmpty && privateData.Length != 4)
          throw new InvalidDataException("Invalid JV audio slot identifier.");
        var index = privateData.IsEmpty ? this._nextVideoSlot : BinaryPrimitives.ReadInt32LittleEndian(privateData.Span);
        var slot = this._GetSlot(index);
        if (slot.Audio != null)
          throw new InvalidDataException($"JV slot {index} already has an audio packet.");
        slot.Audio = packet with { Data = packet.Data.ToArray() };
        break;
      }
      case var streamIndex when streamIndex == this._video.Index: {
        if (packet.PresentationTimestamp is not (>= 0 and < ushort.MaxValue))
          throw new InvalidDataException("JV video requires a valid frame slot timestamp.");
        if (packet.Duration != null && packet.Duration != 1)
          throw new InvalidDataException("JV video duration must be one index slot.");
        var data = packet.Data.Span;
        if (data.Length < 6)
          throw new InvalidDataException("Truncated JV video packet.");
        var videoSize = BinaryPrimitives.ReadUInt32LittleEndian(data);
        var paletteBytes = (long)data.Length - 5 - videoSize;
        if (videoSize > 0xFFFFFF || paletteBytes is not (0 or JvContainer.PaletteSize))
          throw new InvalidDataException("Invalid JV video packet size or palette.");
        var index = (int)packet.PresentationTimestamp.Value;
        var slot = this._GetSlot(index);
        if (slot.Video != null)
          throw new InvalidDataException($"JV slot {index} already has a video packet.");
        slot.Video = packet with { Data = packet.Data.ToArray() };
        this._nextVideoSlot = Math.Max(this._nextVideoSlot, index + 1);
        break;
      }
      default:
        throw new NotSupportedException($"JV cannot carry stream {packet.StreamIndex}.");
    }
  }

  private _Slot _GetSlot(int index) {
    if (index is < 0 or >= ushort.MaxValue)
      throw new InvalidDataException("JV packet slot is outside the 16-bit index.");
    this._count = Math.Max(this._count, index + 1);
    if (!this._slots.TryGetValue(index, out var slot))
      this._slots.Add(index, slot = new());
    return slot;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The JV writer has already been finished.");
    this._finished = true;

    var header = new byte[JvContainer.HeaderSize + this._count * JvContainer.EntrySize];
    this._video.ContainerPrivateData.Span.CopyTo(header);
    "JV"u8.CopyTo(header);
    JvContainer.Copyright.CopyTo(header.AsSpan(4));
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(80), (ushort)this._video.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(82), (ushort)this._video.Height);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(84), (ushort)this._count);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(86), (ushort)this._delay);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(92), (uint)this._sampleRate);

    using var output = new MemoryStream();
    output.Write(header);
    var maximum = 0;
    long samples = 0;
    for (var i = 0; i < this._count; ++i) {
      if (!this._slots.TryGetValue(i, out var slot))
        continue;

      var entry = header.AsSpan(JvContainer.HeaderSize + i * JvContainer.EntrySize, JvContainer.EntrySize);
      var audio = slot.Audio?.Data ?? ReadOnlyMemory<byte>.Empty;
      var video = slot.Video?.Data ?? ReadOnlyMemory<byte>.Empty;
      if (slot.Audio is { } audioPacket && audioPacket.PresentationTimestamp != samples)
        throw new InvalidDataException($"JV audio sample timestamps are not contiguous in slot {i}.");
      samples += audio.Length;

      var codedSize = video.IsEmpty ? 0 : BinaryPrimitives.ReadInt32LittleEndian(video.Span);
      var videoBytes = video.IsEmpty ? 0 : video.Length - 5;
      var chunkSize = audio.Length + videoBytes;
      maximum = Math.Max(maximum, chunkSize);
      BinaryPrimitives.WriteInt32LittleEndian(entry, chunkSize);
      BinaryPrimitives.WriteInt32LittleEndian(entry[4..], audio.Length);
      BinaryPrimitives.WriteInt32LittleEndian(entry[8..], codedSize);
      entry[12] = (byte)(videoBytes > codedSize ? 1 : 0);
      entry[14] = video.IsEmpty ? (byte)0 : video.Span[4];

      output.Write(audio.Span);
      if (!video.IsEmpty)
        output.Write(video.Span[5..]);
    }

    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(88), maximum);
    output.Position = 0;
    output.Write(header);
    return output.ToArray();
  }
}
