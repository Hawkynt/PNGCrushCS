using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Crh;

/// <summary>Copies CRH packets back into their original header and record layout.</summary>
/// <remarks>Only a complete original clip is supported. New headers and encoded pictures
/// cannot be synthesized from the documented fields. No external oracle has verified this writer.</remarks>
public sealed class CrhWriter : IVideoContainerWriter<CrhWriter> {

  private readonly MemoryStream _output = new();
  private readonly int _audioSize;
  private readonly int _audioSamples;
  private readonly int _height;
  private readonly int _frames;
  private int _written;
  private bool _expectVideo;
  private bool _finished;

  private CrhWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 2)
      throw new NotSupportedException("CRH requires exactly one video and one audio stream.");

    var video = streams[0];
    var audio = streams[1];
    if (video.Index != 0 || video.Kind != MediaStreamKind.Video || video.Width != 320
        || video.Height is not (200 or 240) || video.CodecId != (video.Height == 200 ? "crh-de" : "crh-nc")
        || !video.TimeBase.Equals(new Rational(1, 15)) || !video.FrameRate.Equals(new Rational(15, 1))
        || video.DeclaredFrameCount is not (>= 0 and <= ushort.MaxValue)
        || video.ContainerPrivateData.Length != 4
        || audio.Index != 1 || audio.Kind != MediaStreamKind.Audio || audio.CodecId != "crh-dpcm"
        || audio.ContainerPrivateData.Length != 48 || audio.Channels is not (1 or 2)
        || audio.SampleRate <= 0 || audio.BitsPerSample != 16
        || !audio.TimeBase.Equals(new Rational(1, audio.SampleRate)))
      throw new NotSupportedException("CRH packet copy requires its original video/audio declarations and audio header.");

    this._frames = (int)video.DeclaredFrameCount.Value;
    this._height = video.Height;
    var header = new byte[54];
    BinaryPrimitives.WriteUInt16LittleEndian(header, 1);
    audio.ContainerPrivateData.Span.CopyTo(header.AsSpan(2));
    video.ContainerPrivateData.Span.CopyTo(header.AsSpan(50));
    if (BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(50)) != this._frames)
      throw new InvalidDataException("CRH cannot change its original frame count.");

    var original = CrhContainer.Streams(CrhContainer.FromBytes(header, this._height))[1];
    if (original.Channels != audio.Channels || original.SampleRate != audio.SampleRate)
      throw new InvalidDataException("CRH audio declaration does not match the retained header.");

    this._audioSize = (int)((long)audio.SampleRate * audio.Channels / 15 + 2);
    this._audioSamples = (this._audioSize - audio.Channels) / audio.Channels;
    this._output.Write(header, 0, header.Length);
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
    if (this._written >= this._frames || packet.StreamIndex != (this._expectVideo ? 0 : 1))
      throw new InvalidDataException("CRH requires the original count of alternating audio/video packets.");

    var timestamp = this._expectVideo ? this._written : (long)this._written * this._audioSamples;
    var duration = this._expectVideo ? 1 : this._audioSamples;
    if (packet.PresentationTimestamp != timestamp || packet.DecodeTimestamp != timestamp
        || packet.Duration != duration)
      throw new InvalidDataException("CRH cannot store changed packet timing.");

    if (this._expectVideo) {
      var frame = CrhContainer.ValidateFrame(packet.Data.Span);
      if (frame.Size != packet.Data.Length || frame.Height != 0 && frame.Height != this._height)
        throw new InvalidDataException("CRH packet does not contain one complete frame of the declared variant.");
    } else if (packet.Data.Length != this._audioSize)
      throw new InvalidDataException("CRH audio packet length does not match the original header.");

    this._output.Write(packet.Data.Span);
    if (this._expectVideo)
      ++this._written;
    this._expectVideo = !this._expectVideo;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The CRH writer has already been finished.");
    if (this._expectVideo || this._written != this._frames)
      throw new InvalidDataException("CRH packet copy requires every original frame.");

    this._finished = true;
    return this._output.ToArray();
  }
}
