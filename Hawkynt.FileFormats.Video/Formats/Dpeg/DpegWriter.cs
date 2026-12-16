using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Dpeg;

/// <summary>Copies DPEG packets with their original framing into a trailer-free test fixture.</summary>
// No independent reader has verified the output.
[VerifiedBy(ConformanceOracle.None)]
public sealed class DpegWriter : IVideoContainerWriter<DpegWriter> {

  private readonly MemoryStream _output = new();
  private readonly bool _hasAudio;
  private ReadOnlyMemory<byte> _pendingAudio;
  private int? _sizeBias;
  private long _frame;
  private bool _finished;

  private DpegWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0
        || streams[0].Kind != MediaStreamKind.Video || streams[0].Codec != DpegContainer.VideoTag)
      throw new NotSupportedException("DPEG fixture writing requires the original DPEG video stream and optional DPEG audio.");
    var video = streams[0];
    var header = video.ContainerPrivateData;
    if (header.Length != DpegContainer.HeaderSize)
      throw new NotSupportedException("DPEG fixture writing requires the original 256-byte container header.");
    if (BinaryPrimitives.ReadUInt32LittleEndian(header.Span[0x8C..]) != 0)
      throw new NotSupportedException("DPEG trailer/index writing is not documented.");
    var original = DpegContainer.Streams(DpegContainer.FromSpan(header.Span));
    if (video.Width != original[0].Width || video.Height != original[0].Height
        || streams.Count != original.Count || video.FrameRate.IsKnown || video.TimeBase.IsKnown)
      throw new NotSupportedException("DPEG fixture stream geometry or timing differs from its original header.");
    this._hasAudio = streams.Count == 2;
    if (this._hasAudio) {
      var audio = streams[1];
      if (audio.Index != 1 || audio.Kind != MediaStreamKind.Audio || audio.Codec != DpegContainer.AudioTag
          || audio.SampleRate != original[1].SampleRate || audio.Channels != original[1].Channels)
        throw new NotSupportedException("DPEG audio stream differs from the original header.");
    }

    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null
        || metadata.EncodedBy != null || metadata.CreationTime != null || metadata.Duration != null
        || metadata.TextEntries.Count != 0 || metadata.CoverArt.Count != 0)
      throw new NotSupportedException("DPEG metadata editing is not documented.");
    this._output.Write(header.Span);
  }

  public static string PrimaryExtension => ".dpg";
  public static string[] FileExtensions => [".dpg"];

  public static DpegWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The DPEG writer has already been finished.");
    if (packet.StreamIndex == 1 && this._hasAudio) {
      if (!this._pendingAudio.IsEmpty || packet.Data.Length is < 4 or > ushort.MaxValue)
        throw new InvalidDataException("DPEG needs at most one nonempty, 16-bit-sized audio block before each video frame.");
      this._pendingAudio = packet.Data.ToArray();
      return;
    }
    if (packet.StreamIndex != 0)
      throw new NotSupportedException($"DPEG cannot write stream {packet.StreamIndex}.");
    var prefix = packet.ContainerPrivateData.Span;
    if (prefix.Length != DpegContainer.PrefixSize || packet.Data.IsEmpty)
      throw new InvalidDataException("DPEG packet copy needs a nonempty picture and its original five-byte record prefix.");
    var flags = prefix[4];
    DpegContainer._ValidateFlags(flags);
    if (packet.IsKeyFrame != ((flags & 2) != 0)
        || packet.PresentationTimestamp != this._frame || packet.DecodeTimestamp != this._frame)
      throw new InvalidDataException("DPEG packet timing or key flag differs from its original frame ordinal or mode.");

    var size = BinaryPrimitives.ReadUInt32LittleEndian(prefix);
    var payloadLength = (long)packet.Data.Length + (this._hasAudio ? 2L + this._pendingAudio.Length : 0L);
    var bias = (long)size - payloadLength;
    if (bias is not (0 or 1 or 5) || (this._sizeBias.HasValue && this._sizeBias.Value != bias))
      throw new InvalidDataException("DPEG packet lengths do not match the original record framing.");
    this._sizeBias = (int)bias;

    this._output.Write(prefix);
    if (this._hasAudio) {
      Span<byte> length = stackalloc byte[2];
      BinaryPrimitives.WriteUInt16LittleEndian(length, (ushort)this._pendingAudio.Length);
      this._output.Write(length);
      this._output.Write(this._pendingAudio.Span);
      this._pendingAudio = default;
    }
    this._output.Write(packet.Data.Span);
    ++this._frame;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The DPEG writer has already been finished.");
    if (!this._pendingAudio.IsEmpty || this._frame == 0)
      throw new InvalidDataException("DPEG fixture needs a video frame and cannot end in an unmatched audio block.");
    this._finished = true;
    this._output.Write(new byte[DpegContainer.PrefixSize]);
    var result = this._output.ToArray();
    // Recheck the preserved prefix convention, geometry and audio block bounds.
    foreach (var _ in DpegContainer.ReadPackets(DpegContainer.FromBytes(result))) { }
    return result;
  }
}
