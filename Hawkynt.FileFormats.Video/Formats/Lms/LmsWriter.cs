using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Lms;

/// <summary>Copies complete LMS groups, preserving the opaque framing regions.</summary>
// Packet copy only; na_game_tool 0.6.0 reads its output (LmsWriterIsDecodedByNihavWhenInstalled).
[VerifiedBy(ConformanceOracle.None)]
public sealed class LmsWriter : IVideoContainerWriter<LmsWriter> {

  private readonly MemoryStream _output = new();
  private long _frame;
  private int _framesInGroup;
  private bool _finished;

  private LmsWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 2 || streams[0].Index != 0 || streams[1].Index != 1
        || streams[0].Kind != MediaStreamKind.Video || streams[1].Kind != MediaStreamKind.Audio
        || !streams[0].Codec.EqualsIgnoringCase(LmsContainer.VideoCodec)
        || !streams[1].Codec.EqualsIgnoringCase(LmsContainer.AudioCodec))
      throw new NotSupportedException("LMS requires LMS tile video at stream 0 and LMSA planar audio at stream 1.");
    if (streams[0].Width != 128 || streams[0].Height != 128 || streams[1].Channels != 2)
      throw new NotSupportedException("LMS requires 128x128 video and two audio channels.");
    if (streams[0].TimeBase.IsKnown || streams[0].FrameRate.IsKnown || streams[1].TimeBase.IsKnown
        || streams[1].SampleRate != 0 || streams[1].BitsPerSample != 0)
      throw new NotSupportedException("LMS playback clock and PCM sample representation are not established.");
    foreach (var stream in streams)
      if (!stream.ContainerPrivateData.IsEmpty || !stream.CodecPrivateData.IsEmpty)
        throw new NotSupportedException("LMS has no stream-private header.");
  }

  public static string PrimaryExtension => ".lms";
  public static string[] FileExtensions => [".lms"];

  public static LmsWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The LMS writer is finished.");
    var expectedStream = this._framesInGroup == LmsContainer.FramesPerGroup ? 1 : 0;
    var duration = expectedStream == 1 ? LmsContainer.FramesPerGroup : 1;
    var timestamp = expectedStream == 1 ? this._frame - LmsContainer.FramesPerGroup : this._frame;
    if (packet.StreamIndex != expectedStream
        || (packet.PresentationTimestamp is { } pts && pts != timestamp)
        || (packet.DecodeTimestamp is { } dts && dts != timestamp)
        || (packet.Duration is { } declared && declared != duration))
      throw new InvalidDataException("LMS requires twelve consecutive video frames followed by one audio packet per group.");
    if (expectedStream == 1) {
      this._WriteAudio(packet);
      this._framesInGroup = 0;
      return;
    }
    if (packet.Data.Length != LmsContainer.FrameSize || !packet.ContainerPrivateData.IsEmpty)
      throw new InvalidDataException("LMS video packets must contain exactly 8192 tile bytes without private framing.");
    this._output.Write(packet.Data.Span);
    ++this._frame;
    ++this._framesInGroup;
  }

  private void _WriteAudio(CodedPacket packet) {
    if (packet.Data.Length != 2 * LmsContainer.ChannelSize
        || (!packet.ContainerPrivateData.IsEmpty && packet.ContainerPrivateData.Length != LmsContainer.FramingSize))
      throw new InvalidDataException("LMSA requires two 8820-byte channel planes and either no framing or 6936 framing bytes.");

    Span<byte> zero = stackalloc byte[LmsContainer.FramingSize];
    zero.Clear();
    ReadOnlySpan<byte> framing = packet.ContainerPrivateData.IsEmpty ? zero : packet.ContainerPrivateData.Span;
    for (var channel = 0; channel < 2; ++channel) {
      var offset = channel * (LmsContainer.PrefixSize + LmsContainer.PaddingSize);
      this._output.Write(framing.Slice(offset, LmsContainer.PrefixSize));
      this._output.Write(packet.Data.Span.Slice(channel * LmsContainer.ChannelSize, LmsContainer.ChannelSize));
      this._output.Write(framing.Slice(offset + LmsContainer.PrefixSize, LmsContainer.PaddingSize));
    }
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The LMS writer is finished.");
    if (this._framesInGroup != 0 || this._frame == 0)
      throw new InvalidDataException("LMS requires at least one complete group.");
    this._finished = true;
    return this._output.ToArray();
  }
}
