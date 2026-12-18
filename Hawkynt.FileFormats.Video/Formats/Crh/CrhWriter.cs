using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Crh;

/// <summary>Writes Kalisto CRH clips: original packet copies under their header, or new clips under a built one.</summary>
/// <remarks>
/// A video stream carrying its original header words is copied exactly, record for record. A
/// video stream without them, such as the output of the CRH video encoder, gets a new header laid
/// out like those of the original Dark Earth and Nightmare Creatures clips: version one, the PCM
/// description of the audio, the frame count and fifteen frames per second. Every record needs an
/// audio block, so a clip without an audio stream carries the silent 22050 Hz stereo DPCM blocks
/// of the original clips' format; a supplied CRH DPCM stream is placed one block per frame and
/// padded with silence when it runs short.
/// </remarks>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class CrhWriter : IVideoContainerWriter<CrhWriter> {

  private const int _FPS = 15;
  private const int _DEFAULT_RATE = 22050;
  private const int _DEFAULT_CHANNELS = 2;

  private readonly MemoryStream _output = new();
  private readonly int _audioSize;
  private readonly int _audioSamples;
  private readonly int _height;
  private readonly int _frames;
  private readonly bool _native;
  private readonly bool _hasAudio;
  private readonly byte[] _audioHeader;
  private readonly int _rate;
  private readonly int _channels;
  private readonly List<ReadOnlyMemory<byte>> _videoQueue = [];
  private readonly List<ReadOnlyMemory<byte>> _audioQueue = [];
  private int _written;
  private bool _expectVideo;
  private bool _finished;

  private CrhWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is not (1 or 2))
      throw new NotSupportedException("CRH carries one video and at most one audio stream.");

    var video = streams[0];
    if (video.Index != 0 || video.Kind != MediaStreamKind.Video || video.Width != 320
        || video.Height is not (200 or 240) || video.CodecId != (video.Height == 200 ? "crh-de" : "crh-nc")
        || !video.TimeBase.Equals(new Rational(1, _FPS)) || !video.FrameRate.Equals(new Rational(_FPS, 1)))
      throw new NotSupportedException("CRH requires its 320x200 or 320x240 video at fifteen frames per second.");
    this._height = video.Height;
    this._native = !video.ContainerPrivateData.IsEmpty;

    var audio = streams.Count == 2 ? streams[1] : null;
    this._hasAudio = audio != null;
    if (audio != null && (audio.Index != 1 || audio.Kind != MediaStreamKind.Audio || audio.CodecId != "crh-dpcm"
        || audio.Channels is not (1 or 2) || audio.SampleRate <= 0 || audio.BitsPerSample != 16
        || !audio.TimeBase.Equals(new Rational(1, audio.SampleRate))
        || audio.ContainerPrivateData.Length is not (0 or 48)))
      throw new NotSupportedException("CRH audio is the clip's own 16-bit DPCM stream.");

    if (this._native) {
      if (audio == null || video.ContainerPrivateData.Length != 4 || audio.ContainerPrivateData.Length != 48
          || video.DeclaredFrameCount is not (>= 0 and <= ushort.MaxValue))
        throw new NotSupportedException("CRH packet copy requires its original video/audio declarations and audio header.");
      this._frames = (int)video.DeclaredFrameCount.Value;
      var header = new byte[54];
      BinaryPrimitives.WriteUInt16LittleEndian(header, 1);
      audio.ContainerPrivateData.Span.CopyTo(header.AsSpan(2));
      video.ContainerPrivateData.Span.CopyTo(header.AsSpan(50));
      if (BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(50)) != this._frames)
        throw new InvalidDataException("CRH cannot change its original frame count.");

      var original = CrhContainer.Streams(CrhContainer.FromBytes(header, this._height))[1];
      if (original.Channels != audio.Channels || original.SampleRate != audio.SampleRate)
        throw new InvalidDataException("CRH audio declaration does not match the retained header.");
      this._output.Write(header, 0, header.Length);
    }

    this._rate = audio?.SampleRate ?? _DEFAULT_RATE;
    this._channels = audio?.Channels ?? _DEFAULT_CHANNELS;
    this._audioHeader = audio?.ContainerPrivateData.Length == 48 ? audio.ContainerPrivateData.ToArray() : _AudioHeader(this._rate, this._channels);
    this._audioSize = (int)((long)this._rate * this._channels / _FPS + 2);
    this._audioSamples = (this._audioSize - this._channels) / this._channels;
    if ((this._audioSize - this._channels) % this._channels != 0)
      throw new NotSupportedException("CRH audio blocks must hold whole samples for every channel.");
  }

  public static string PrimaryExtension => ".crh";
  public static string[] FileExtensions => [".crh"];

  public static CrhWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The CRH writer has already been finished.");
    if (!this._native) {
      this._Queue(packet);
      return;
    }
    if (this._written >= this._frames || packet.StreamIndex != (this._expectVideo ? 0 : 1))
      throw new InvalidDataException("CRH requires the original count of alternating audio/video packets.");

    var timestamp = this._expectVideo ? this._written : (long)this._written * this._audioSamples;
    var duration = this._expectVideo ? 1 : this._audioSamples;
    if (packet.PresentationTimestamp != timestamp || packet.DecodeTimestamp != timestamp
        || packet.Duration != duration)
      throw new InvalidDataException("CRH cannot store changed packet timing.");

    this._Check(packet);
    this._output.Write(packet.Data.Span);
    if (this._expectVideo)
      ++this._written;
    this._expectVideo = !this._expectVideo;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The CRH writer has already been finished.");
    this._finished = true;
    if (this._native) {
      if (this._expectVideo || this._written != this._frames)
        throw new InvalidDataException("CRH packet copy requires every original frame.");
      return this._output.ToArray();
    }

    var frames = this._videoQueue.Count;
    if (frames is 0 or > ushort.MaxValue)
      throw new InvalidDataException("A CRH clip holds between one and 65535 frames.");
    if (this._audioQueue.Count > frames)
      throw new InvalidDataException("CRH stores one audio block per frame; the audio outlasts the video.");

    var header = new byte[54];
    BinaryPrimitives.WriteUInt16LittleEndian(header, 1);
    this._audioHeader.CopyTo(header, 2);
    // The PCM byte size of the whole clip, as the original headers state it.
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(6), (uint)Math.Min(uint.MaxValue, (long)frames * (this._audioSamples * this._channels * 2)));
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(50), (ushort)frames);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(52), _FPS);
    this._output.Write(header);
    var silence = new byte[this._audioSize];
    for (var i = 0; i < frames; ++i) {
      this._output.Write(i < this._audioQueue.Count ? this._audioQueue[i].Span : silence);
      this._output.Write(this._videoQueue[i].Span);
    }
    return this._output.ToArray();
  }

  private void _Queue(CodedPacket packet) {
    if ((uint)packet.StreamIndex > 1 || packet.StreamIndex == 1 && !this._hasAudio)
      throw new NotSupportedException("CRH packet names an undeclared stream.");
    this._expectVideo = packet.StreamIndex == 0;
    this._Check(packet);
    (packet.StreamIndex == 0 ? this._videoQueue : this._audioQueue).Add(packet.Data);
  }

  private void _Check(CodedPacket packet) {
    if (this._expectVideo) {
      var frame = CrhContainer.ValidateFrame(packet.Data.Span);
      if (frame.Size != packet.Data.Length || frame.Height != 0 && frame.Height != this._height)
        throw new InvalidDataException("CRH packet does not contain one complete frame of the declared variant.");
    } else if (packet.Data.Length != this._audioSize)
      throw new InvalidDataException("CRH audio packet length does not match the header.");
  }

  // The 48 header bytes after the version, as the original clips fill them: the sample rate, the
  // PCM size (completed later), constant words 0/4/1, the channel count, the byte rate, sixteen
  // bits per sample and the constant 3 at absolute offset 42.
  private static byte[] _AudioHeader(int rate, int channels) {
    var header = new byte[48];
    BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)rate);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), (ushort)channels);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), (uint)(rate * channels * 2));
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(24), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(40), 3);
    return header;
  }
}
