using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Cdg;

/// <summary>Writes a standalone CD+G stream by copying complete subchannel packets, including parity, verbatim.</summary>
/// <remarks>Graphics encoding, physical-disc parity generation and embedded audio are not part of this writer.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class CdgWriter : IVideoContainerWriter<CdgWriter> {

  private readonly MemoryStream _output = new();
  private long _nextPacket;
  private bool _finished;

  private CdgWriter() { }

  public static string PrimaryExtension => ".cdg";
  public static string[] FileExtensions => [".cdg"];

  public static CdgWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video)
      throw new NotSupportedException("CD+G carries only video stream zero; it cannot multiplex audio or other streams.");

    var stream = streams[0];
    if ((stream.Codec != CodecTag.None && !stream.Codec.EqualsIgnoringCase(CdgContainer.Codec))
        || (stream.CodecId != null && !string.Equals(stream.CodecId, "cdg", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(stream.CodecId, "cdgraphics", StringComparison.OrdinalIgnoreCase))
        || (stream.Codec == CodecTag.None && stream.CodecId == null))
      throw new NotSupportedException($"CD+G cannot mux codec {stream.CodecId ?? stream.Codec.ToString()}.");

    if (stream.Width != 300 || stream.Height != 216 || stream.BitsPerPixel is not (0 or 4)
        || (stream.TimeBase.IsKnown && (stream.TimeBase.Numerator <= 0 || (Int128)stream.TimeBase.Numerator * 300 != stream.TimeBase.Denominator))
        || (stream.FrameRate.IsKnown && (stream.FrameRate.Denominator <= 0 || (Int128)stream.FrameRate.Denominator * 300 != stream.FrameRate.Numerator)))
      throw new NotSupportedException("CD+G requires a 300x216 indexed canvas and 300 packets per second.");

    if (!stream.CodecPrivateData.IsEmpty || !stream.ContainerPrivateData.IsEmpty || stream.Language != null || stream.Name != null
        || metadata.Title != null || metadata.Artist != null || metadata.Album != null || metadata.EncodedBy != null
        || metadata.CreationTime != null || metadata.CoverArt.Count != 0 || metadata.TextEntries.Count != 0
        || metadata.Streams.Any(s => s.Index != 0 || s.Kind != MediaStreamKind.Video || s.Language != null || s.Name != null))
      throw new NotSupportedException("CD+G has no fields for stream private data, names, language, text or cover metadata.");

    return new();
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The CD+G writer has already been finished.");
    if (packet.StreamIndex != 0 || packet.Data.Length != CdgContainer.PacketSize)
      throw new InvalidDataException("CD+G requires complete 24-byte packets on stream zero.");
    if (packet.PresentationTimestamp is { } pts && pts != this._nextPacket
        || packet.DecodeTimestamp is { } dts && dts != this._nextPacket
        || packet.Duration is { } duration && duration != 1)
      throw new InvalidDataException("CD+G packet timing is implicit and must be consecutive at 300 packets per second.");
    if (!packet.ContainerPrivateData.IsEmpty || packet.Fragments.Count != 1 || packet.Fragments[0] != 0)
      throw new InvalidDataException("CD+G cannot store packet private data or fragmentation.");

    this._output.Write(packet.Data.Span);
    ++this._nextPacket;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The CD+G writer has already been finished.");
    if (this._nextPacket == 0)
      throw new InvalidDataException("A CD+G stream cannot be empty.");
    this._finished = true;
    return this._output.ToArray();
  }
}
