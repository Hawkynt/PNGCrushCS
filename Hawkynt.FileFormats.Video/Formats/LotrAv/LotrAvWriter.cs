using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.LotrAv;

/// <summary>Copies native Lord of the Rings AV packets without recoding them.</summary>
/// <remarks>No external tool has yet verified the output; this is a native-packet muxer, not an encoder.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class LotrAvWriter : IVideoContainerWriter<LotrAvWriter> {

  private readonly MemoryStream _output = new();
  private long _audio, _video;
  private bool _finished;

  private LotrAvWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 2 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || streams[0].Codec != LotrAvContainer.VideoCodec || streams[0].Width != LotrAvContainer.Width
        || streams[0].Height != LotrAvContainer.Height || streams[0].BitsPerPixel != 8
        || streams[0].CodecPrivateData.Length != LotrAvContainer.PaletteSize)
      throw new NotSupportedException("Lord of the Rings AV requires native 224x144 indexed LOTR video with its 768-byte palette.");
    var audio = streams[1];
    if (audio.Index != 1 || audio.Kind != MediaStreamKind.Audio || audio.Codec != LotrAvContainer.AudioCodec
        || audio.SampleRate != LotrAvContainer.SampleRate || audio.Channels != 1 || audio.BitsPerSample != 8)
      throw new NotSupportedException("Lord of the Rings AV requires unsigned 8-bit mono PCM at 11025 Hz.");
    if (streams[0].TimeBase != LotrAvContainer.VideoTimeBase || audio.TimeBase != LotrAvContainer.AudioTimeBase)
      throw new NotSupportedException("Lord of the Rings AV has fixed video and audio timing.");
    if (!streams[0].ContainerPrivateData.IsEmpty || !audio.ContainerPrivateData.IsEmpty || !audio.CodecPrivateData.IsEmpty
        || streams[0].Name != null || audio.Name != null || streams[0].Language != null || audio.Language != null
        || metadata.Title != null || metadata.Artist != null || metadata.Album != null || metadata.EncodedBy != null
        || metadata.CreationTime != null || metadata.CoverArt.Count != 0 || metadata.TextEntries.Count != 0)
      throw new NotSupportedException("Lord of the Rings AV has no additional stream or file metadata fields.");
    this._output.Write(streams[0].CodecPrivateData.Span);
  }

  public static string PrimaryExtension => ".av";
  public static string[] FileExtensions => [".av"];
  public static LotrAvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The Lord of the Rings AV writer is finished.");
    var expectedStream = this._audio < LotrAvContainer.InitialAudio || this._audio < LotrAvContainer.InitialAudio + this._video ? 1 : 0;
    if (packet.StreamIndex != expectedStream)
      throw new InvalidDataException("Lord of the Rings AV requires fourteen audio packets followed by alternating video and audio packets.");
    if (!packet.ContainerPrivateData.IsEmpty || packet.Fragments.Count != 1 || packet.Fragments[0] != 0)
      throw new InvalidDataException("Lord of the Rings AV does not carry packet side data or fragments.");

    var timestamp = expectedStream == 0 ? this._video : this._audio * LotrAvContainer.AudioSize;
    var duration = expectedStream == 0 ? 1 : LotrAvContainer.AudioSize;
    if (packet.PresentationTimestamp is { } pts && pts != timestamp
        || packet.DecodeTimestamp is { } dts && dts != timestamp
        || packet.Duration is { } length && length != duration)
      throw new InvalidDataException("Lord of the Rings AV cannot represent a timestamp or duration outside its fixed packet cadence.");

    if (expectedStream == 1) {
      if (packet.Data.Length != LotrAvContainer.AudioSize)
        throw new InvalidDataException("Lord of the Rings AV audio packets must contain exactly 732 samples.");
      ++this._audio;
    } else {
      var (size, _) = LotrAvContainer.PictureSize(packet.Data.Span);
      if (size != packet.Data.Length)
        throw new InvalidDataException("Lord of the Rings AV video packet has trailing bytes.");
      ++this._video;
    }

    this._output.Write(packet.Data.Span);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The Lord of the Rings AV writer is finished.");
    if (this._audio < LotrAvContainer.InitialAudio || this._video == 0)
      throw new InvalidDataException("Lord of the Rings AV requires the initial audio and at least one picture.");
    this._finished = true;
    return this._output.ToArray();
  }
}
