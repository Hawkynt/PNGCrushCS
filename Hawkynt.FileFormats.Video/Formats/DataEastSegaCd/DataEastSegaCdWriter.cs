using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.DataEastSegaCd;

/// <summary>Packet-copy muxer for existing Data East Sega CD movie records, not a game authoring encoder.</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class DataEastSegaCdWriter : IVideoContainerWriter<DataEastSegaCdWriter> {

  private readonly MediaStreamInfo _video;
  private readonly int _samples;
  private readonly byte[] _record;
  private readonly MemoryStream _output = new();
  private long _timestamp;
  private bool _hasVideo;
  private bool _finished;
  private DataEastSegaCdContainer.Layout? _layout;

  private DataEastSegaCdWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 2 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || streams[1].Index != 1 || streams[1].Kind != MediaStreamKind.Audio)
      throw new NotSupportedException("Data East Sega CD movies require video stream 0 and stereo audio stream 1.");

    this._video = streams[0];
    var audio = streams[1];
    if (!this._video.CodecPrivateData.IsEmpty || !this._video.ContainerPrivateData.IsEmpty
        || !audio.CodecPrivateData.IsEmpty || !audio.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("Data East Sega CD records cannot represent additional stream private data.");
    if (this._video.CodecId is not ("avenger" or "ccommand" or "ninja-bin")
        || this._video.Codec != DataEastSegaCdContainer.VideoTag(this._video.CodecId)
        || audio.CodecId != "sega-pcm-sm8" || audio.Codec != DataEastSegaCdContainer.AudioTag
        || audio.SampleRate != DataEastSegaCdContainer.SampleRate || audio.Channels != 2 || audio.BitsPerSample != 8)
      throw new NotSupportedException("Data East Sega CD muxing requires its original coded tile and sign/magnitude PCM streams.");

    var rate = DataEastSegaCdContainer.SampleRate;
    var clock = new Rational(1, rate);
    if (this._video.TimeBase != clock || audio.TimeBase != clock)
      throw new NotSupportedException("Data East Sega CD records require the original sample clock.");

    this._samples = this._video.FrameRate switch {
      var fps when fps == new Rational(rate, 2000) => 2000,
      var fps when fps == new Rational(rate, 1600) => 1600,
      _ => throw new NotSupportedException("Data East Sega CD records require fixed 1600- or 2000-sample frame timing."),
    };
    this._record = new byte[this._samples == 2000 ? 0x6000 : 0x5000];
  }

  public static string PrimaryExtension => ".bin";
  public static string[] FileExtensions => [".bin"];

  public static DataEastSegaCdWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The Data East Sega CD writer has already been finished.");
    if (packet.PresentationTimestamp != this._timestamp || packet.DecodeTimestamp != this._timestamp
        || packet.Duration != this._samples || !packet.ContainerPrivateData.IsEmpty)
      throw new InvalidDataException("Data East Sega CD packets must follow the original fixed record timing.");

    if (packet.FragmentOffsets is { } fragments && (fragments.Count != 1 || fragments[0] != 0))
      throw new InvalidDataException("Data East Sega CD packets cannot represent external fragment boundaries.");

    if (!this._hasVideo) {
      if (packet.StreamIndex != 0 || packet.Data.Length != this._record.Length - DataEastSegaCdContainer.VisualOffset)
        throw new InvalidDataException("Expected one complete Data East Sega CD visual record.");
      packet.Data.Span.CopyTo(this._record.AsSpan(DataEastSegaCdContainer.VisualOffset));
      this._hasVideo = true;
      return;
    }

    if (packet.StreamIndex != 1 || packet.Data.Length != this._samples * 2)
      throw new InvalidDataException("Expected one complete Data East Sega CD stereo audio block.");
    var stereo = packet.Data.Span;
    for (var i = 0; i < this._samples; ++i) {
      this._record[i] = stereo[2 * i];
      this._record[DataEastSegaCdContainer.SectorSize + i] = stereo[2 * i + 1];
    }
    if (!DataEastSegaCdContainer.TryLayout(this._record, out var layout, this._layout)
        || layout.RecordSize != this._record.Length || layout.Samples != this._samples
        || layout.CodecId != this._video.CodecId || layout.Width != this._video.Width || layout.Height != this._video.Height
        || (this._layout is { } previous && previous != layout))
      throw new InvalidDataException("The Data East Sega CD packet does not match the declared record layout.");

    this._layout = layout;
    this._output.Write(this._record);
    this._hasVideo = false;
    this._timestamp += this._samples;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The Data East Sega CD writer has already been finished.");
    if (this._hasVideo || this._layout == null)
      throw new InvalidDataException("Data East Sega CD movies require complete video/audio record pairs.");
    this._finished = true;
    return this._output.ToArray();
  }
}
