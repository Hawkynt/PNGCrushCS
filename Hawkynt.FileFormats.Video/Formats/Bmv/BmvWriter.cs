using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Bmv;

/// <summary>Packet-copy muxer for Discworld II BMV; does not encode pictures or sound.</summary>
public sealed class BmvWriter : IVideoContainerWriter<BmvWriter> {

  private readonly MemoryStream _output = new();
  private readonly bool _hasAudio;
  private byte[]? _pendingAudio;
  private long _frame, _sample;
  private bool _finished;

  private BmvWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2)
      throw new NotSupportedException("BMV carries one video stream and at most one audio stream.");
    var video = streams[0];
    if (video.Index != 0 || video.Kind != MediaStreamKind.Video || video.Codec != BmvContainer.VideoCodec
        || video.Width != 640 || video.Height != 429
        || (video.TimeBase.IsKnown && video.TimeBase != new Rational(1, 12))
        || (video.FrameRate.IsKnown && video.FrameRate != new Rational(12, 1)))
      throw new NotSupportedException("BMV requires 640x429 BMV video at 12 frames per second.");
    if (streams.Count == 2) {
      var audio = streams[1];
      if (audio.Index != 1 || audio.Kind != MediaStreamKind.Audio || audio.Codec != BmvContainer.AudioCodec
          || audio.SampleRate != 22050 || audio.Channels != 2
          || (audio.TimeBase.IsKnown && audio.TimeBase != new Rational(1, 22050)))
        throw new NotSupportedException("BMV requires stereo BMV audio at 22050 Hz.");
      this._hasAudio = true;
    }
  }

  public static string PrimaryExtension => ".bmv";
  public static string[] FileExtensions => [".bmv"];

  public static BmvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The BMV writer has already been finished.");
    var bytes = packet.Data.Span;
    if (packet.StreamIndex == 1 && this._hasAudio) {
      if (this._pendingAudio != null || bytes.IsEmpty || bytes.Length != 1 + bytes[0] * 65)
        throw new InvalidDataException("BMV requires one counted audio prefix immediately before its enclosing frame.");
      _CheckTiming(packet, this._sample, bytes[0] * 32);
      this._pendingAudio = bytes.ToArray();
      return;
    }
    if (packet.StreamIndex != 0)
      throw new NotSupportedException($"BMV cannot carry stream {packet.StreamIndex}.");
    if (bytes.Length < 2 || bytes.Length - 1 > BmvContainer.MaxPayload || (bytes[0] & 3) is not (2 or 3))
      throw new InvalidDataException("BMV requires a frame type and a nonempty 24-bit-sized payload.");
    _CheckTiming(packet, this._frame, 1);
    var audioLength = BmvContainer.AudioLength(bytes[0], bytes[1..]);
    if (audioLength != 0
        && (this._pendingAudio == null || !bytes.Slice(1, audioLength).SequenceEqual(this._pendingAudio)))
      throw new InvalidDataException("BMV embedded audio must match the preceding audio packet.");

    var insertAudio = audioLength == 0 && this._pendingAudio != null;
    var size = bytes.Length - 1 + (insertAudio ? this._pendingAudio!.Length : 0);
    if (size > BmvContainer.MaxPayload)
      throw new InvalidDataException("BMV combined audio and video payload exceeds its 24-bit length.");
    Span<byte> header = stackalloc byte[4];
    header[0] = insertAudio ? (byte)(bytes[0] | BmvContainer.AudioFlag) : bytes[0];
    header[1] = (byte)size;
    header[2] = (byte)(size >> 8);
    header[3] = (byte)(size >> 16);
    this._output.Write(header);
    if (insertAudio)
      this._output.Write(this._pendingAudio!);
    this._output.Write(bytes[1..]);
    if (this._pendingAudio != null)
      this._sample += this._pendingAudio[0] * 32;
    this._pendingAudio = null;
    ++this._frame;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The BMV writer has already been finished.");
    if (this._pendingAudio != null)
      throw new InvalidDataException("BMV audio must be followed by its enclosing video packet.");
    this._finished = true;
    this._output.WriteByte(1);
    return this._output.ToArray();
  }

  private static void _CheckTiming(CodedPacket packet, long timestamp, long duration) {
    if ((packet.PresentationTimestamp is { } pts && pts != timestamp)
        || (packet.DecodeTimestamp is { } dts && dts != timestamp)
        || (packet.Duration is { } declared && declared != duration))
      throw new NotSupportedException("BMV cannot store arbitrary timestamps or packet durations.");
  }
}
