using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using FileFormat.Core;

namespace FileFormat.Mcraw;

/// <summary>Packet-copy muxer for indexed MotionCam version-three recordings.</summary>
[VerifiedBy(ConformanceOracle.MotionCam)]
public sealed class McrawWriter : IVideoContainerWriter<McrawWriter> {

  private readonly MemoryStream _output = new();
  private readonly BinaryWriter _writer;
  private readonly List<(long Offset, long Timestamp)> _frames = [];
  private readonly List<(long Offset, long Timestamp)> _audio = [];
  private readonly HashSet<long> _timestamps = [];
  private readonly Dictionary<int, uint> _kinds = new();
  private readonly SortedDictionary<uint, List<(long Offset, long Timestamp)>> _motion = new();
  private readonly MediaStreamInfo? _audioStream;
  private readonly bool _hasVideo;
  private bool _finished;

  public static string PrimaryExtension => ".mcraw";
  public static string[] FileExtensions => [".mcraw"];

  public static McrawWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams, metadata);
  }

  private McrawWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    if (streams.Count == 0)
      throw new NotSupportedException("MotionCam requires a video, audio or motion stream.");

    ReadOnlyMemory<byte> camera = default;
    foreach (var stream in streams) {
      if (stream.TimeBase != McrawContainer.Nanoseconds || stream.Index != this._kinds.Count)
        throw new NotSupportedException("MotionCam requires dense stream indices and a nanosecond time base.");
      uint kind;
      if (stream.Kind == MediaStreamKind.Video && stream.Codec == McrawContainer.VideoCodec && !this._hasVideo) {
        this._hasVideo = true;
        kind = 2;
        camera = stream.ContainerPrivateData;
      } else if (stream.Kind == MediaStreamKind.Audio && this._audioStream == null
                 && (stream.Codec == McrawContainer.AudioCodec || stream.Codec == McrawContainer.FloatAudioCodec)) {
        this._audioStream = stream;
        kind = stream.Codec == McrawContainer.AudioCodec ? 5u : 7u;
        if (stream.BitsPerSample != (kind == 5 ? 16 : 32) || stream.ContainerPrivateData.Length is not (0 or 8))
          throw new NotSupportedException("MotionCam PCM requires 16-bit integer or 32-bit float samples and at most eight bytes of audio index metadata.");
      } else if (stream.Kind == MediaStreamKind.Data) {
        kind = stream.Codec == McrawContainer.MotionCodec(9) ? 9u
          : stream.Codec == McrawContainer.MotionCodec(11) ? 11u
          : stream.Codec == McrawContainer.MotionCodec(13) ? 13u : 0u;
        if (kind == 0 || !this._motion.TryAdd(kind, []) || !stream.ContainerPrivateData.IsEmpty)
          throw new NotSupportedException($"Unsupported or repeated MotionCam data stream {stream.Codec}.");
      } else
        throw new NotSupportedException($"MotionCam cannot mux stream {stream.Index} ({stream.Codec}).");
      this._kinds.Add(stream.Index, kind);
    }

    if (camera.IsEmpty)
      foreach (var entry in metadata.TextEntries)
        if (entry.Keyword == "MotionCam camera JSON") {
          camera = Encoding.UTF8.GetBytes(entry.Text);
          break;
        }
    if (camera.IsEmpty)
      throw new NotSupportedException("MotionCam muxing requires original camera JSON.");

    using var json = McrawContainer._Json(camera);
    var root = json.RootElement;
    var extra = root.TryGetProperty("extraData", out var extraData) && extraData.ValueKind == JsonValueKind.Object
      ? extraData : root;
    var rate = McrawContainer._Number(extra, "audioSampleRate");
    var channels = McrawContainer._Number(extra, "audioChannels");
    if (this._audioStream is { } audio) {
      if (rate != audio.SampleRate || channels != audio.Channels || rate < 0 || channels < 0)
        throw new NotSupportedException("MotionCam PCM stream geometry must match the camera JSON.");
    } else if (rate > 0 && channels > 0)
      throw new NotSupportedException("MotionCam camera JSON declares PCM audio; supply its stream rather than silently dropping it.");

    this._writer = new(this._output);
    this._writer.Write("MOTION "u8);
    this._writer.Write((byte)3);
    this._Item(3, camera.Span);
    foreach (var entry in metadata.TextEntries)
      if (entry.Keyword == McrawContainer.SegmentTableKeyword) {
        this._Item(McrawContainer.SegmentTableKind, Encoding.UTF8.GetBytes(entry.Text));
        break;
      }
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The MotionCam writer has already been finished.");
    if (packet.Data.IsEmpty)
      throw new InvalidDataException("MotionCam packets cannot be empty.");
    if (!this._kinds.TryGetValue(packet.StreamIndex, out var kind))
      throw new NotSupportedException($"MotionCam cannot mux stream {packet.StreamIndex}.");
    if (packet.DecodeTimestamp is { } dts && dts != packet.PresentationTimestamp)
      throw new InvalidDataException("MotionCam packets cannot carry a separate decode timestamp.");

    if (kind == 2) {
      if (packet.PresentationTimestamp is not { } timestamp)
        throw new InvalidDataException("MotionCam independent frames require a presentation timestamp.");
      using var json = McrawContainer._Json(packet.ContainerPrivateData);
      var root = json.RootElement;
      var width = McrawContainer._Number(root, "width");
      var height = McrawContainer._Number(root, "height");
      if (width < 0 || height < 0 || (width == 0) != (height == 0))
        throw new InvalidDataException("MotionCam frame JSON has invalid dimensions.");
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

    if (kind is 5 or 7) {
      if (packet.Data.Length % ((kind == 5 ? 2L : 4L) * Math.Max(1, this._audioStream!.Channels)) != 0)
        throw new InvalidDataException("MotionCam PCM data must contain whole interleaved samples.");

      var privateData = packet.ContainerPrivateData.Span;
      var indexTime = packet.PresentationTimestamp ?? -1;
      if (packet.PresentationTimestamp is { } pts) {
        if (privateData.Length is not (0 or 8 or 16)
            || privateData.Length >= 8 && BinaryPrimitives.ReadInt64LittleEndian(privateData) != pts)
          throw new InvalidDataException("MotionCam PCM timestamp metadata disagrees with the packet.");
        if (privateData.Length == 16)
          indexTime = BinaryPrimitives.ReadInt64LittleEndian(privateData[8..]);
      } else {
        if (privateData.Length is not (0 or 8))
          throw new InvalidDataException("MotionCam PCM without a timestamp may carry only its eight-byte index timestamp.");
        if (privateData.Length == 8)
          indexTime = BinaryPrimitives.ReadInt64LittleEndian(privateData);
      }

      this._audio.Add((this._output.Position, indexTime));
      this._Item(kind, packet.Data.Span);
      if (packet.PresentationTimestamp is { } audioTime) {
        this._writer.Write(6u);
        this._writer.Write(8u);
        this._writer.Write(audioTime);
      }
      return;
    }

    var motionTime = McrawContainer.MotionTimestamp(kind, packet.Data.Span);
    if (!packet.ContainerPrivateData.IsEmpty || packet.PresentationTimestamp != motionTime)
      throw new InvalidDataException($"MotionCam {McrawContainer.MotionId(kind)} packet does not match its own sample timestamp.");
    this._motion[kind].Add((this._output.Position, motionTime));
    this._Item(kind, packet.Data.Span);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The MotionCam writer has already been finished.");
    if (this._hasVideo && this._frames.Count == 0)
      throw new InvalidDataException("MotionCam video stream has no frames.");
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

    foreach (var (kind, entries) in this._motion) {
      this._writer.Write(kind - 1);
      this._writer.Write(checked((uint)(8L + 16L * entries.Count)));
      this._writer.Write(1u);
      this._writer.Write((uint)entries.Count);
      foreach (var (offset, timestamp) in entries) {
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
