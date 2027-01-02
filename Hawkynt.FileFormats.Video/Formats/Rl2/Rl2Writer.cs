using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using FileFormat.Core;

namespace FileFormat.Rl2;

/// <summary>Writes RL2 picture and optional PCM packets without re-encoding.</summary>
/// <remarks>Silent films run at 11025/1103 pictures a second; any other rate is stated by the fields of a sound track without samples.</remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Rl2Writer : IVideoContainerWriter<Rl2Writer> {
  /// <summary>The sampling rate of the films of the game.</summary>
  private const int _USUAL_RATE = 11025;

  private readonly byte[] _header;
  private readonly ReadOnlyMemory<byte> _configuration;
  private readonly int _channels;
  private readonly List<(ReadOnlyMemory<byte> Video, ReadOnlyMemory<byte> Audio, ushort Flags)> _frames = [];
  private ReadOnlyMemory<byte> _pendingAudio;
  private long _samples;
  private bool _finished;

  private Rl2Writer(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || !streams[0].Codec.EqualsIgnoringCase(Rl2Container.VideoCodec))
      throw new NotSupportedException("RL2 requires RL2V video at index zero and optionally PCM_U8 audio.");
    var video = streams[0];
    if (video.Width != 320 || video.Height != 200 || video.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("RL2 requires 320x200 eight-bit paletted pictures.");
    this._configuration = video.CodecPrivateData;
    if (this._configuration.Length < Rl2Container.ConfigurationSize
        || BinaryPrimitives.ReadUInt16LittleEndian(this._configuration.Span) >= 64000)
      throw new NotSupportedException("RL2 requires drawing offset, color count and the RGB palette.");
    var backgroundSize = this._configuration.Length - Rl2Container.ConfigurationSize;

    this._header = new byte[30];
    if (!video.ContainerPrivateData.IsEmpty) {
      if (video.ContainerPrivateData.Length != 30 || Rl2Container.MatchesSignature(video.ContainerPrivateData.Span) != true)
        throw new NotSupportedException("Invalid RL2 container header data.");
      video.ContainerPrivateData.Span.CopyTo(this._header);
      if (backgroundSize != 0 && !this._header.AsSpan(8, 4).SequenceEqual("RLV3"u8))
        throw new NotSupportedException("RLV2 cannot contain a background frame.");
    } else {
      "FORM"u8.CopyTo(this._header);
      (backgroundSize != 0 ? "RLV3"u8 : "RLV2"u8).CopyTo(this._header.AsSpan(8));
    }
    if (this._header.AsSpan(8, 4).SequenceEqual("RLV3"u8))
      _U32(this._header, 4, (uint)backgroundSize);

    var timing = video.TimeBase;
    if (!timing.IsKnown && video.FrameRate.IsKnown)
      timing = new(video.FrameRate.Denominator, video.FrameRate.Numerator);
    if (timing.Numerator <= 0 || timing.Denominator <= 0)
      throw new NotSupportedException("RL2 requires positive frame timing.");

    if (streams.Count == 2) {
      var audio = streams[1];
      if (audio.Index != 1 || audio.Kind != MediaStreamKind.Audio || audio.Codec != Rl2Container.AudioCodec
          || audio.BitsPerSample != 8 || audio.Channels is < 1 or > 42 || audio.SampleRate is < 1 or > ushort.MaxValue
          || audio.TimeBase != new Rational(1, audio.SampleRate) || !audio.ContainerPrivateData.IsEmpty || !audio.CodecPrivateData.IsEmpty)
        throw new NotSupportedException("RL2 audio must be unsigned eight-bit PCM with sample-based timing.");
      this._channels = audio.Channels;
      var numerator = (Int128)timing.Numerator * audio.SampleRate;
      var samples = numerator / timing.Denominator;
      if (numerator % timing.Denominator != 0 || samples <= 0 || samples > ushort.MaxValue)
        throw new NotSupportedException("RL2 video timing must correspond to a whole default audio sample count.");
      if (BinaryPrimitives.ReadUInt16LittleEndian(this._header.AsSpan(22)) == 0)
        _U16(this._header, 22, 1);
      _U16(this._header, 24, (ushort)audio.SampleRate);
      _U16(this._header, 26, (ushort)audio.Channels);
      _U16(this._header, 28, (ushort)samples);
    } else if ((Int128)timing.Numerator * 11025 == (Int128)timing.Denominator * 1103)
      _U16(this._header, 22, 0);
    else
      this._StateSilentTiming(timing);
  }

  /// <summary>States a frame rate through the sound fields, keeping them where they already say it.</summary>
  private void _StateSilentTiming(Rational timing) {
    var header = this._header.AsSpan();
    if (BinaryPrimitives.ReadUInt16LittleEndian(header[22..]) != 0
        && (Int128)timing.Numerator * BinaryPrimitives.ReadUInt16LittleEndian(header[24..])
          == (Int128)timing.Denominator * BinaryPrimitives.ReadUInt16LittleEndian(header[28..]))
      return;

    var divisor = (long)BigInteger.GreatestCommonDivisor(timing.Numerator, timing.Denominator);
    var (samples, rate) = (timing.Numerator / divisor, timing.Denominator / divisor);
    if (samples > ushort.MaxValue || rate > ushort.MaxValue)
      throw new NotSupportedException($"RL2 cannot state the frame rate {timing.Denominator}/{timing.Numerator} in 16-bit fields.");

    var factor = Math.Max(1, Math.Min(_USUAL_RATE / rate, ushort.MaxValue / samples));
    _U16(this._header, 22, 1);
    _U16(this._header, 24, (ushort)(rate * factor));
    _U16(this._header, 26, 1);
    _U16(this._header, 28, (ushort)(samples * factor));
  }

  public static string PrimaryExtension => ".rl2";
  public static string[] FileExtensions => [".rl2"];

  public static Rl2Writer Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The RL2 writer has already been finished.");
    if (packet.StreamIndex == 1 && this._channels != 0) {
      if (!this._pendingAudio.IsEmpty || packet.Data.IsEmpty || packet.Data.Length > ushort.MaxValue
          || packet.Data.Length % this._channels != 0 || !packet.ContainerPrivateData.IsEmpty)
        throw new InvalidDataException("RL2 requires at most one nonempty, sample-aligned PCM packet per picture.");
      var duration = packet.Data.Length / this._channels;
      _CheckTiming(packet, this._samples, duration);
      this._pendingAudio = packet.Data;
      this._samples += duration;
      return;
    }
    if (packet.StreamIndex != 0)
      throw new NotSupportedException($"RL2 cannot carry stream {packet.StreamIndex}.");
    _CheckTiming(packet, this._frames.Count, 1);
    if (packet.ContainerPrivateData.Length is not (0 or 2))
      throw new NotSupportedException("RL2 packet framing must contain exactly two audio-table flag bytes or be empty.");
    var flags = packet.ContainerPrivateData.IsEmpty ? (ushort)0 : BinaryPrimitives.ReadUInt16LittleEndian(packet.ContainerPrivateData.Span);
    this._frames.Add((packet.Data, this._pendingAudio, flags));
    this._pendingAudio = default;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The RL2 writer has already been finished.");
    this._finished = true;
    if (!this._pendingAudio.IsEmpty)
      throw new InvalidDataException("RL2 cannot carry trailing audio without a picture.");
    var table = 30 + (long)this._configuration.Length;
    var start = table + 12L * this._frames.Count;
    var length = start;
    foreach (var frame in this._frames)
      length += (long)frame.Video.Length + frame.Audio.Length;
    if (length > int.MaxValue)
      throw new NotSupportedException("RL2 output exceeds the managed array size.");
    var file = new byte[(int)length];
    this._header.CopyTo(file, 0);
    this._configuration.Span.CopyTo(file.AsSpan(30));
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(12), (uint)(length - 16));
    _U32(file, 16, (uint)this._frames.Count);
    var at = (int)start;
    for (var i = 0; i < this._frames.Count; ++i) {
      var frame = this._frames[i];
      var size = frame.Audio.Length + frame.Video.Length;
      _U32(file, (int)table + i * 4, (uint)size);
      _U32(file, (int)table + (this._frames.Count + i) * 4, (uint)at);
      _U32(file, (int)table + (2 * this._frames.Count + i) * 4, (uint)frame.Audio.Length | ((uint)frame.Flags << 16));
      frame.Audio.Span.CopyTo(file.AsSpan(at));
      frame.Video.Span.CopyTo(file.AsSpan(at + frame.Audio.Length));
      at += size;
    }
    return file;
  }

  private static void _CheckTiming(CodedPacket packet, long timestamp, long duration) {
    if ((packet.PresentationTimestamp is { } pts && pts != timestamp)
        || (packet.DecodeTimestamp is { } dts && dts != timestamp)
        || (packet.Duration is { } stated && stated != duration))
      throw new NotSupportedException("RL2 cannot represent discontinuous or reordered packet timing.");
  }

  private static void _U16(byte[] data, int at, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at), value);
  private static void _U32(byte[] data, int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), value);
}
