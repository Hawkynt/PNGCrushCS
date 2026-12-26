using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.InteractivePicturesVid;

/// <summary>Reassembles demux-shaped VID packets; does not encode pictures or audio.</summary>
// No external reader has validated the output yet.
[VerifiedBy(ConformanceOracle.None)]
public sealed class InteractivePicturesVidWriter : IVideoContainerWriter<InteractivePicturesVidWriter> {

  private readonly MemoryStream _output = new();
  private readonly bool _hasAudio;
  private ReadOnlyMemory<byte> _pendingAudio;
  private uint _frameCount;
  private bool _finished;

  private InteractivePicturesVidWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || streams[0].Codec != InteractivePicturesVidContainer.VideoTag)
      throw new NotSupportedException("Interactive Pictures VID requires an IVD video stream followed by optional IVDA audio.");
    var video = streams[0];
    var header = video.ContainerPrivateData.ToArray();
    if (header.Length != InteractivePicturesVidContainer.HeaderSize || InteractivePicturesVidContainer.MatchesSignature(header) != true)
      throw new NotSupportedException("Interactive Pictures VID packet copy requires the original 256-byte header.");
    if (video.Width != BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(13))
        || video.Height != BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(15))
        || header[18] == 0 || video.TimeBase != new Rational(1, header[18])
        || video.CodecPrivateData.Length > 768 || video.CodecPrivateData.Length % 3 != 0)
      throw new NotSupportedException("Interactive Pictures VID video geometry, timing or palette does not match its header.");
    var rate = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(21));
    this._hasAudio = streams.Count == 2;
    if (this._hasAudio != (rate != 0) || (this._hasAudio
        && (streams[1].Index != 1 || streams[1].Kind != MediaStreamKind.Audio
          || streams[1].Codec != InteractivePicturesVidContainer.AudioTag || streams[1].SampleRate != rate
          || streams[1].TimeBase != video.TimeBase)))
      throw new NotSupportedException("Interactive Pictures VID requires the original audio declaration.");
    if (this._hasAudio && (!streams[1].CodecPrivateData.IsEmpty || !streams[1].ContainerPrivateData.IsEmpty))
      throw new NotSupportedException("Interactive Pictures VID cannot store additional audio stream private data.");
    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null || metadata.EncodedBy != null
        || metadata.CreationTime != null || metadata.CoverArt.Count != 0 || metadata.TextEntries.Count != 0)
      throw new NotSupportedException("Interactive Pictures VID cannot store descriptive metadata.");
    foreach (var stream in streams)
      if (stream.Name != null || stream.Language != null)
        throw new NotSupportedException("Interactive Pictures VID cannot store stream names or languages.");
    foreach (var stream in metadata.Streams)
      if (stream.Name != null || stream.Language != null)
        throw new NotSupportedException("Interactive Pictures VID cannot store stream names or languages.");
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(19), (ushort)(video.CodecPrivateData.Length / 3));
    this._output.Write(header);
    this._output.Write(video.CodecPrivateData.Span);
  }

  public static string PrimaryExtension => InteractivePicturesVidContainer.PrimaryExtension;
  public static string[] FileExtensions => InteractivePicturesVidContainer.FileExtensions;

  public static InteractivePicturesVidWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("Interactive Pictures VID writer is finished.");
    if ((packet.PresentationTimestamp is { } pts && pts != this._frameCount)
        || (packet.DecodeTimestamp is { } dts && dts != this._frameCount)
        || (packet.Duration is { } duration && duration != 1))
      throw new InvalidDataException("Interactive Pictures VID packets must follow consecutive frame timestamps.");
    if (!packet.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("Interactive Pictures VID cannot store additional packet metadata.");
    if (packet.Fragments.Count != 1 || packet.Fragments[0] != 0)
      throw new NotSupportedException("Interactive Pictures VID cannot store packet fragment boundaries.");
    if (packet.StreamIndex == 1 && this._hasAudio) {
      if (!this._pendingAudio.IsEmpty || packet.Data.IsEmpty || packet.Data.Length > ushort.MaxValue)
        throw new InvalidDataException("Interactive Pictures VID requires at most one nonempty audio chunk per frame.");
      this._pendingAudio = packet.Data.ToArray();
      return;
    }
    if (packet.StreamIndex != 0)
      throw new InvalidDataException("Interactive Pictures VID packet references an undeclared stream.");
    if (packet.Data.Length < 2 || this._frameCount == uint.MaxValue)
      throw new InvalidDataException("Interactive Pictures VID packet lacks a palette length or exceeds the frame count limit.");
    var palette = BinaryPrimitives.ReadUInt16LittleEndian(packet.Data.Span);
    var video = packet.Data.Length - 2 - palette;
    if (palette > 768 || palette % 3 != 0 || video is < 0 or > ushort.MaxValue)
      throw new InvalidDataException("Interactive Pictures VID packet has an invalid palette or video length.");
    // Each payload follows its own length; the audio length only when the header declares a rate.
    Span<byte> length = stackalloc byte[2];
    if (this._hasAudio) {
      BinaryPrimitives.WriteUInt16LittleEndian(length, (ushort)this._pendingAudio.Length);
      this._output.Write(length);
      this._output.Write(this._pendingAudio.Span);
    }
    this._output.Write(packet.Data.Span[..(2 + palette)]);
    BinaryPrimitives.WriteUInt16LittleEndian(length, (ushort)video);
    this._output.Write(length);
    this._output.Write(packet.Data.Span[(2 + palette)..]);
    this._pendingAudio = default;
    ++this._frameCount;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("Interactive Pictures VID writer is finished.");
    if (!this._pendingAudio.IsEmpty)
      throw new InvalidDataException("Interactive Pictures VID has audio without a following video frame.");
    this._finished = true;
    BinaryPrimitives.WriteUInt32LittleEndian(this._output.GetBuffer().AsSpan(4), this._frameCount);
    return this._output.ToArray();
  }
}
