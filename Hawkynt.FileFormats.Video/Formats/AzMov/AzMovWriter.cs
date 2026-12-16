using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.AzMov;

/// <summary>Packet-copy fixture writer for Intelligent Games MOV; emits uncompressed frame groups.</summary>
// No independent oracle has yet read this writer's output.
[VerifiedBy(ConformanceOracle.None)]
public sealed class AzMovWriter : IVideoContainerWriter<AzMovWriter> {
  private readonly MediaStreamInfo _video;
  private readonly bool _hasAudio;
  private readonly MemoryStream _output = new();
  private readonly List<CodedPacket> _audio = [];
  private CodedPacket? _pending;
  private int _count;
  private long _audioTimestamp;
  private long _pendingBytes;
  private bool _wroteAudio;
  private bool _finished;

  private AzMovWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || streams[0].Codec != AzMovContainer.VideoCodec)
      throw new NotSupportedException("AZMOV needs an AZMV video stream at index zero.");
    this._video = streams[0];
    if (this._video.Width is <= 0 or > ushort.MaxValue || this._video.Height is <= 0 or > ushort.MaxValue
        || this._video.ContainerPrivateData.Length is not (0 or 18))
      throw new NotSupportedException("AZMOV dimensions or private header bytes cannot be represented.");
    var rate = this._video.FrameRate;
    if (rate.IsKnown && (rate.Denominator != 1 || rate.Numerator is <= 0 or > ushort.MaxValue))
      throw new NotSupportedException("AZMOV requires a whole-number nominal frame rate.");
    var timeBase = this._video.TimeBase;
    if (timeBase.IsKnown && (!rate.IsKnown || timeBase.Numerator <= 0 || timeBase.Denominator <= 0
        || (Int128)timeBase.Numerator * rate.Numerator != timeBase.Denominator))
      throw new NotSupportedException("AZMOV video time base must agree with its nominal frame rate.");
    this._hasAudio = streams.Count == 2;
    if (this._hasAudio) {
      var audio = streams[1];
      if (audio.Index != 1 || audio.Kind != MediaStreamKind.Audio || audio.Codec != AzMovContainer.AudioCodec
          || audio.SampleRate != 22050 || audio.Channels != 1 || audio.BitsPerSample != 8
          || (audio.TimeBase.IsKnown && (audio.TimeBase.Numerator <= 0 || audio.TimeBase.Denominator <= 0
            || (Int128)audio.TimeBase.Numerator * 22050 != audio.TimeBase.Denominator)))
        throw new NotSupportedException("AZMOV only carries mono 22050 Hz 8-bit PCM at stream one.");
    }
    this._output.SetLength(30);
    this._output.Position = 30;
  }

  public static string PrimaryExtension => ".mov";
  public static string[] FileExtensions => [".mov"];

  public static AzMovWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("AZMOV writer has already finished.");
    if (packet.StreamIndex == 0) {
      this._FlushGroup();
      if (this._count == ushort.MaxValue)
        throw new InvalidDataException("AZMOV frame count exceeds 65535.");
      if (packet.PresentationTimestamp != this._count || packet.DecodeTimestamp != this._count
          || packet.ContainerPrivateData.Length != 4 || packet.Duration is not (null or 1))
        throw new InvalidDataException("AZMOV video packets need consecutive timestamps and frame header bytes.");
      foreach (var chunk in AzMovContainer.Chunks(packet.Data))
        if (chunk.Type == 6)
          throw new InvalidDataException("AZMOV audio must be supplied as stream one packets.");
      this._pending = packet;
      this._pendingBytes = packet.Data.Length;
      return;
    }
    if (packet.StreamIndex != 1 || !this._hasAudio || this._pending == null)
      throw new InvalidDataException("AZMOV audio must follow its video frame group.");
    if (packet.PresentationTimestamp != this._audioTimestamp || packet.DecodeTimestamp != this._audioTimestamp
        || packet.ContainerPrivateData.Length != 20 || (packet.Duration is { } duration && duration != packet.Data.Length))
      throw new InvalidDataException("AZMOV audio packet lacks its original position, header or sample timestamp.");
    var header = packet.ContainerPrivateData.Span[4..];
    if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x0123FEDC
        || BinaryPrimitives.ReadUInt16LittleEndian(header[4..]) != 6
        || BinaryPrimitives.ReadUInt32LittleEndian(header[6..]) != packet.Data.Length)
      throw new InvalidDataException("AZMOV PCM chunk header disagrees with its payload.");
    var length = this._pendingBytes + 16 + packet.Data.Length;
    if (length > AzMovContainer.MaximumGroupSize)
      throw new InvalidDataException("AZMOV frame group exceeds the supported size limit.");
    this._audio.Add(packet);
    this._pendingBytes = length;
    this._audioTimestamp += packet.Data.Length;
    this._wroteAudio = true;
  }

  private void _FlushGroup() {
    if (this._pending is not { } video)
      return;
    var boundaries = new HashSet<int> { 0 };
    var end = 0;
    foreach (var chunk in AzMovContainer.Chunks(video.Data)) {
      end += chunk.Bytes.Length;
      boundaries.Add(end);
    }
    long length = video.Data.Length;
    var previous = 0;
    foreach (var audio in this._audio) {
      var position = BinaryPrimitives.ReadInt32LittleEndian(audio.ContainerPrivateData.Span);
      if (position < previous || !boundaries.Contains(position))
        throw new InvalidDataException("AZMOV PCM insertion point is not an ordered video chunk boundary.");
      previous = position;
      length += 16 + (long)audio.Data.Length;
    }
    if (length > AzMovContainer.MaximumGroupSize)
      throw new InvalidDataException("AZMOV frame group exceeds the supported size limit.");
    Span<byte> header = stackalloc byte[16];
    header.Clear();
    BinaryPrimitives.WriteUInt32LittleEndian(header, 0xEE9901CF);
    video.ContainerPrivateData.Span[..2].CopyTo(header[4..]);
    BinaryPrimitives.WriteUInt32LittleEndian(header[6..], (uint)length);
    video.ContainerPrivateData.Span[2..].CopyTo(header[14..]);
    this._output.Write(header);
    previous = 0;
    foreach (var audio in this._audio) {
      var position = BinaryPrimitives.ReadInt32LittleEndian(audio.ContainerPrivateData.Span);
      this._output.Write(video.Data.Span[previous..position]);
      this._output.Write(audio.ContainerPrivateData.Span[4..]);
      this._output.Write(audio.Data.Span);
      previous = position;
    }
    this._output.Write(video.Data.Span[previous..]);
    ++this._count;
    this._audio.Clear();
    this._pending = null;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("AZMOV writer has already finished.");
    if (this._hasAudio && !this._wroteAudio)
      throw new InvalidDataException("AZMOV declared an audio stream but no PCM chunks were supplied.");
    this._FlushGroup();
    this._finished = true;
    var header = this._output.GetBuffer().AsSpan(0, 30);
    BinaryPrimitives.WriteUInt32LittleEndian(header, 0xAB12EF90);
    BinaryPrimitives.WriteUInt16LittleEndian(header[4..], (ushort)this._count);
    BinaryPrimitives.WriteUInt16LittleEndian(header[6..], this._video.FrameRate.IsKnown ? (ushort)this._video.FrameRate.Numerator : (ushort)0);
    BinaryPrimitives.WriteUInt16LittleEndian(header[8..], (ushort)this._video.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(header[10..], (ushort)this._video.Height);
    this._video.ContainerPrivateData.Span.CopyTo(header[12..]);
    return this._output.ToArray();
  }
}
