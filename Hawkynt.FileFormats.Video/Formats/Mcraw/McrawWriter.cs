using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using FileFormat.Core;

namespace FileFormat.Mcraw;

/// <summary>Packet-copy muxer for indexed MotionCam version-three recordings.</summary>
public sealed class McrawWriter : IVideoContainerWriter<McrawWriter> {

  private readonly MemoryStream _output = new();
  private readonly BinaryWriter _writer;
  private readonly List<(long Offset, long Timestamp)> _frames = [];
  private readonly List<(long Offset, long Timestamp)> _audio = [];
  private readonly HashSet<long> _timestamps = [];
  private readonly MediaStreamInfo? _audioStream;
  private bool _finished;

  public static string PrimaryExtension => ".mcraw";
  public static string[] FileExtensions => [".mcraw"];

  public static McrawWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  private McrawWriter(IReadOnlyList<MediaStreamInfo> streams) {
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0
        || streams[0].Kind != MediaStreamKind.Video || streams[0].Codec != McrawContainer.VideoCodec)
      throw new NotSupportedException("MotionCam requires a compressed MCRW Bayer stream at index zero and optionally PCM audio.");
    var video = streams[0];
    if (video.TimeBase != McrawContainer.Nanoseconds || video.Width <= 0 || video.Height <= 0)
      throw new NotSupportedException("MotionCam requires positive frame dimensions and a nanosecond time base.");
    if (video.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("MotionCam muxing requires original camera calibration JSON.");

    using var json = McrawContainer._Json(video.ContainerPrivateData);
    var root = json.RootElement;
    var extra = root.TryGetProperty("extraData", out var extraData) && extraData.ValueKind == JsonValueKind.Object
      ? extraData : root;
    var rate = McrawContainer._Number(extra, "audioSampleRate");
    var channels = McrawContainer._Number(extra, "audioChannels");
    if (streams.Count == 2) {
      this._audioStream = streams[1];
      if (this._audioStream.Index != 1 || this._audioStream.Kind != MediaStreamKind.Audio
          || this._audioStream.Codec != McrawContainer.AudioCodec || this._audioStream.BitsPerSample != 16
          || this._audioStream.TimeBase != McrawContainer.Nanoseconds
          || rate <= 0 || channels <= 0 || rate != this._audioStream.SampleRate || channels != this._audioStream.Channels
          || this._audioStream.ContainerPrivateData.Length is not (0 or 8))
        throw new NotSupportedException("MotionCam PCM stream must match the camera JSON and use 16-bit samples and nanosecond timestamps.");
    } else if (rate > 0 && channels > 0)
      throw new NotSupportedException("MotionCam camera JSON declares PCM audio; supply its stream rather than silently dropping it.");

    this._writer = new(this._output);
    this._writer.Write("MOTION "u8);
    this._writer.Write((byte)3);
    this._Item(3, video.ContainerPrivateData.Span);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The MotionCam writer has already been finished.");
    if (packet.Data.IsEmpty)
      throw new InvalidDataException("MotionCam packets cannot be empty.");

    if (packet.StreamIndex == 0) {
      if (packet.PresentationTimestamp is not { } timestamp || packet.DecodeTimestamp is { } dts && dts != timestamp)
        throw new InvalidDataException("MotionCam independent frames require a presentation timestamp and no distinct decode timestamp.");
      using var json = McrawContainer._Json(packet.ContainerPrivateData);
      var root = json.RootElement;
      if (McrawContainer._Number(root, "width") <= 0 || McrawContainer._Number(root, "height") <= 0)
        throw new InvalidDataException("MotionCam frame JSON must state its dimensions.");
      if (root.TryGetProperty("timestamp", out var value)
          && (!McrawContainer._Integer(value, out var stated) || stated != timestamp))
        throw new InvalidDataException("MotionCam packet timestamp disagrees with its frame JSON.");
      if (!this._timestamps.Add(timestamp))
        throw new InvalidDataException("MotionCam cannot index duplicate frame timestamps.");
      this._frames.Add((this._output.Position, timestamp));
      this._Item(2, packet.Data.Span);
      this._Item(3, packet.ContainerPrivateData.Span);
      return;
    }

    if (packet.StreamIndex != 1 || this._audioStream == null)
      throw new NotSupportedException($"MotionCam cannot mux stream {packet.StreamIndex}.");
    if (packet.Data.Length % (2L * this._audioStream.Channels) != 0)
      throw new InvalidDataException("MotionCam PCM data must contain whole interleaved samples.");
    if (packet.DecodeTimestamp is { } audioDts && audioDts != packet.PresentationTimestamp)
      throw new InvalidDataException("MotionCam PCM cannot carry a separate decode timestamp.");
    if (!packet.ContainerPrivateData.IsEmpty
        && (packet.ContainerPrivateData.Length != 8 || packet.PresentationTimestamp is not { } audioTimestamp
          || BinaryPrimitives.ReadInt64LittleEndian(packet.ContainerPrivateData.Span) != audioTimestamp))
      throw new InvalidDataException("MotionCam PCM timestamp metadata disagrees with the packet.");

    this._audio.Add((this._output.Position, packet.PresentationTimestamp ?? -1));
    this._Item(5, packet.Data.Span);
    if (packet.PresentationTimestamp is { } pts) {
      this._writer.Write(6u);
      this._writer.Write(8u);
      this._writer.Write(pts);
    }
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The MotionCam writer has already been finished.");
    if (this._frames.Count == 0)
      throw new InvalidDataException("MotionCam needs at least one video frame.");
    this._finished = true;

    if (this._audioStream != null) {
      this._writer.Write(4u);
      this._writer.Write(checked((uint)(16L + 16L * this._audio.Count)));
      this._writer.Write((long)this._audio.Count);
      this._writer.Write(this._audioStream.ContainerPrivateData.Length == 8
        ? BinaryPrimitives.ReadInt64LittleEndian(this._audioStream.ContainerPrivateData.Span)
        : this._audio.Count == 0 ? 0L : this._audio[0].Timestamp / 1_000_000);
      foreach (var (offset, timestamp) in this._audio) {
        this._writer.Write(offset);
        this._writer.Write(timestamp);
      }
    }

    var indexOffset = this._output.Position;
    foreach (var (offset, timestamp) in this._frames) {
      this._writer.Write(offset);
      this._writer.Write(timestamp);
    }
    this._writer.Write(0u);
    this._writer.Write(16u);
    this._writer.Write(McrawContainer.IndexMagic);
    this._writer.Write((uint)this._frames.Count);
    this._writer.Write(indexOffset);
    return this._output.ToArray();
  }

  private void _Item(uint kind, ReadOnlySpan<byte> payload) {
    this._writer.Write(kind);
    this._writer.Write((uint)payload.Length);
    this._writer.Write(payload);
  }
}
