using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.CrusadeFpk;

/// <summary>Reassembles existing FPK frame records; does not encode pictures.</summary>
// No independent writer conformance has been established.
[VerifiedBy(ConformanceOracle.None)]
public sealed class CrusadeFpkWriter : IVideoContainerWriter<CrusadeFpkWriter> {

  private readonly MemoryStream _output = new();
  private readonly ushort _rate;
  private ushort _count;
  private bool _finished;

  private CrusadeFpkWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 1 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || !streams[0].Codec.EqualsIgnoringCase(CrusadeFpkContainer.Codec))
      throw new NotSupportedException("Crusade FPK mux requires exactly one FPK video stream at index zero.");

    var stream = streams[0];
    var rate = stream.FrameRate.IsKnown ? stream.FrameRate
      : new Rational(stream.TimeBase.Denominator, stream.TimeBase.Numerator);
    if (rate.Numerator <= 0 || rate.Denominator <= 0 || rate.Numerator % rate.Denominator != 0
        || rate.Numerator / rate.Denominator > ushort.MaxValue)
      throw new NotSupportedException("Crusade FPK requires a positive integral 16-bit frame rate.");

    this._rate = (ushort)(rate.Numerator / rate.Denominator);
    if (stream.TimeBase.IsKnown && (stream.TimeBase.Numerator <= 0 || stream.TimeBase.Denominator <= 0
        || (Int128)stream.TimeBase.Numerator * this._rate != stream.TimeBase.Denominator))
      throw new NotSupportedException("Crusade FPK timestamps must be in frame ticks.");
    if (!stream.ContainerPrivateData.IsEmpty || !stream.CodecPrivateData.IsEmpty)
      throw new NotSupportedException("Crusade FPK has no separate stream private data.");

    this._output.SetLength(CrusadeFpkContainer.HEADER_SIZE);
    this._output.Position = CrusadeFpkContainer.HEADER_SIZE;
  }

  public static string PrimaryExtension => ".fpk";
  public static string[] FileExtensions => [".fpk"];

  public static CrusadeFpkWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null || metadata.EncodedBy != null
        || metadata.CreationTime != null || metadata.CoverArt.Count != 0 || metadata.TextEntries.Count != 0)
      throw new NotSupportedException("FPK has nowhere to keep descriptive file metadata.");
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The Crusade FPK writer has already been finished.");
    if (this._count == ushort.MaxValue)
      throw new InvalidDataException("Crusade FPK cannot hold more than 65535 frame records.");
    if (packet.StreamIndex != 0 || packet.PresentationTimestamp is { } pts && pts != this._count
        || packet.DecodeTimestamp is { } dts && dts != this._count
        || packet.Duration is { } duration && duration != 1)
      throw new InvalidDataException("Crusade FPK requires consecutive frame records on stream zero.");
    if (!packet.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("Crusade FPK has no separate packet private data.");
    if (CrusadeFpkContainer.RecordLength(packet.Data.Span) != packet.Data.Length)
      throw new InvalidDataException("Crusade FPK packet must contain exactly one complete frame record.");

    this._output.Write(packet.Data.Span);
    ++this._count;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The Crusade FPK writer has already been finished.");
    this._finished = true;
    var header = this._output.GetBuffer().AsSpan(0, CrusadeFpkContainer.HEADER_SIZE);
    "FPK_V1.0"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt16LittleEndian(header[8..], this._count);
    BinaryPrimitives.WriteUInt16LittleEndian(header[10..], this._rate);
    return this._output.ToArray();
  }
}
