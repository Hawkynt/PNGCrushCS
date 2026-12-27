using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.NoctropolisVid;

/// <summary>Muxes Noctropolis VID picture and palette chunks with optional unsigned mono PCM.</summary>
/// <remarks>
/// Video packets are complete typed chunks as the demuxer and the encoder produce them. Audio packets
/// are PCM payload; a packet from the demuxer keeps its chunk prefix (sync word and time constant), a
/// packet from elsewhere starts with a 7C chunk whose time constant reproduces the sample rate exactly
/// and continues with 7D chunks. The header frame count is filled in at the end, the 0x14 end marker
/// is appended. A source header (version 1 or 2) is kept, and its version decides how the picture
/// chunks are checked. Without a source header the file is version 2 and the final header word is 12, the value of
/// every original movie with sound; 14 would make the file a Bethesda VID to every prober.
/// </remarks>
public sealed class NoctropolisVidWriter : IVideoContainerWriter<NoctropolisVidWriter> {

  private const ushort _DEFAULT_UNKNOWN = 12;
  private readonly MemoryStream _output = new();
  private readonly MediaStreamInfo _video;
  private readonly MediaStreamInfo? _audio;
  private readonly int _delay;
  private readonly byte _timeConstant;
  private readonly int _version = 2;
  private bool _audioInitialized;
  private int _frames;
  private long _videoTime;
  private long _audioTime;
  private bool _audioStarted;
  private bool _finished;

  private NoctropolisVidWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    var video = streams.Where(static s => s.Kind == MediaStreamKind.Video).ToArray();
    var audio = streams.Where(static s => s.Kind == MediaStreamKind.Audio).ToArray();
    if (video.Length != 1 || audio.Length > 1 || video.Length + audio.Length != streams.Count)
      throw new NotSupportedException("Noctropolis VID carries one video stream and at most one audio stream.");
    this._video = video[0];
    if (!this._video.Codec.EqualsIgnoringCase(NoctropolisVidContainer.VideoCodec))
      throw new NotSupportedException($"Noctropolis VID cannot mux video codec '{this._video.Codec}'.");
    if (this._video.Width is <= 0 or > ushort.MaxValue || this._video.Height is <= 0 or > ushort.MaxValue
        || this._video.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("Noctropolis VID needs 16-bit dimensions and eight-bit palette indices.");

    var header = new byte[NoctropolisVidContainer.HeaderSize];
    var source = this._video.ContainerPrivateData.Span;
    if (!source.IsEmpty) {
      if (source.Length != header.Length || !source.StartsWith("VID\0"u8) || source[4] is not (1 or 2)
          || BinaryPrimitives.ReadUInt16LittleEndian(source[7..]) != this._video.Width
          || BinaryPrimitives.ReadUInt16LittleEndian(source[9..]) != this._video.Height
          || BinaryPrimitives.ReadUInt16LittleEndian(source[11..]) == 0)
        throw new InvalidDataException("Noctropolis VID source header does not match the stream declaration.");
      source.CopyTo(header);
      this._version = source[4];
      this._delay = BinaryPrimitives.ReadUInt16LittleEndian(source[11..]);
    } else {
      var rate = this._video.FrameRate;
      if (this._video.TimeBase != new Rational(1, 60) || !rate.IsKnown || rate.Numerator <= 0
          || (60L * rate.Denominator) % rate.Numerator != 0 || 60L * rate.Denominator / rate.Numerator is < 1 or > ushort.MaxValue)
        throw new NotSupportedException("Noctropolis VID needs a 1/60 s time base and a whole number of ticks per frame.");
      this._delay = (int)(60L * rate.Denominator / rate.Numerator);
      "VID\0\x02"u8.CopyTo(header);
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(7), (ushort)this._video.Width);
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(9), (ushort)this._video.Height);
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(11), (ushort)this._delay);
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(13), _DEFAULT_UNKNOWN);
    }

    if (audio.Length == 1) {
      this._audio = audio[0];
      if (!this._audio.Codec.EqualsIgnoringCase(NoctropolisVidContainer.AudioCodec) || this._audio.Channels != 1
          || this._audio.BitsPerSample != 8 || this._audio.SampleRate <= 0
          || this._audio.TimeBase.IsKnown && this._audio.TimeBase != new Rational(1, this._audio.SampleRate))
        throw new NotSupportedException("Noctropolis VID audio is unsigned eight-bit mono PCM counted in samples.");
      var constant = -1;
      for (var candidate = 0; candidate < 256 && constant < 0; ++candidate)
        if (1000000 / (256 - candidate) == this._audio.SampleRate)
          constant = candidate;
      if (constant < 0)
        throw new NotSupportedException($"Noctropolis VID cannot express {this._audio.SampleRate} Hz as a Sound Blaster time constant.");
      this._timeConstant = (byte)constant;
    }

    this._output.Write(header);
  }

  public static string PrimaryExtension => ".vid";
  public static string[] FileExtensions => [".vid"];

  public static NoctropolisVidWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The Noctropolis VID writer has already been finished.");
    if (packet.StreamIndex == this._video.Index)
      this._WriteVideo(packet);
    else if (this._audio != null && packet.StreamIndex == this._audio.Index)
      this._WriteAudio(packet);
    else
      throw new NotSupportedException($"Noctropolis VID has no stream {packet.StreamIndex}.");
  }

  private void _WriteVideo(CodedPacket packet) {
    var data = packet.Data.Span;
    if (data.IsEmpty || data[0] is not (0 or 1 or 2 or 3 or 4))
      throw new InvalidDataException("Noctropolis VID video packets must be one picture or palette chunk.");
    if (NoctropolisVidContainer.ReadChunk(data, 0, this._video.Width, this._video.Height, this._version).End != data.Length)
      throw new InvalidDataException("Noctropolis VID video packet has bytes after its chunk.");
    if (data[0] == 2) {
      this._output.Write(data);
      return;
    }

    if (packet.PresentationTimestamp is { } pts && pts != this._videoTime
        || packet.DecodeTimestamp is { } dts && dts != this._videoTime
        || packet.Duration is { } duration && duration != this._delay)
      throw new InvalidDataException("Noctropolis VID pictures follow each other at the header's fixed frame delay.");
    if (this._frames == ushort.MaxValue)
      throw new InvalidDataException("Noctropolis VID frame count is exhausted.");
    this._output.Write(data);
    ++this._frames;
    this._videoTime += this._delay;
  }

  private void _WriteAudio(CodedPacket packet) {
    var data = packet.Data.Span;
    if (packet.PresentationTimestamp is { } pts && pts != this._audioTime
        || packet.Duration is { } duration && duration != data.Length)
      throw new InvalidDataException("Noctropolis VID audio is continuous and counted in samples.");

    var prefix = packet.ContainerPrivateData.Span;
    if (!prefix.IsEmpty) {
      // Original movies may open with continuations (BOOTH3.VID); Finish checks that a 7C follows.
      var valid = prefix[0] == 0x7C ? prefix.Length == 6 && prefix[3] == this._timeConstant
        : prefix[0] == 0x7D && prefix.Length == 3;
      if (!valid || data.Length > ushort.MaxValue)
        throw new InvalidDataException("Noctropolis VID audio chunk prefix does not match the stream.");
      this._audioInitialized |= prefix[0] == 0x7C;
      this._output.Write(prefix[..^2]);
      this._WriteUInt16(data.Length);
      this._output.Write(data);
    } else
      for (var at = 0; at < data.Length || !this._audioStarted && at == 0; at += ushort.MaxValue) {
        var length = Math.Min(ushort.MaxValue, data.Length - at);
        if (this._audioStarted)
          this._output.WriteByte(0x7D);
        else {
          this._output.WriteByte(0x7C);
          this._WriteUInt16(0);
          this._output.WriteByte(this._timeConstant);
        }
        this._WriteUInt16(length);
        this._output.Write(data.Slice(at, length));
        this._audioStarted = true;
        this._audioInitialized = true;
      }

    this._audioStarted = true;
    this._audioTime += data.Length;
  }

  private void _WriteUInt16(int value) {
    this._output.WriteByte((byte)value);
    this._output.WriteByte((byte)(value >> 8));
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The Noctropolis VID writer has already been finished.");
    this._finished = true;
    if (this._audioStarted && !this._audioInitialized)
      throw new InvalidDataException("Noctropolis VID audio needs at least one 7C chunk stating its rate.");
    this._output.WriteByte(0x14);
    var result = this._output.ToArray();
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(5), (ushort)this._frames);
    return result;
  }
}
