using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.NcVideo;

/// <summary>Writes MPEG-4 Part 2 packets as an NC camera feed (<c>.v</c>) with 16-byte <c>00 00 01 A5</c> headers.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class NcVideoWriter : IVideoContainerWriter<NcVideoWriter> {

  private readonly MemoryStream _output = new();
  private bool _finished;

  private NcVideoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1)
      throw new NotSupportedException($"NC camera feed carries exactly one video stream; received {streams.Count}.");

    var video = streams[0];
    if (video.Index != 0 || video.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("NC camera feed requires a single video stream at index 0.");

    var tag = video.Codec;
    if (!tag.EqualsIgnoringCase(CodecTag.FromCharacters("mp4v"))
        && !tag.EqualsIgnoringCase(CodecTag.FromCharacters("FMP4"))
        && !tag.EqualsIgnoringCase(CodecTag.FromCharacters("DIVX"))
        && !tag.EqualsIgnoringCase(CodecTag.FromCharacters("DX50"))
        && !tag.EqualsIgnoringCase(CodecTag.FromCharacters("XVID")))
      throw new NotSupportedException($"NC camera feed carries MPEG-4 Part 2 video, not '{tag}'.");
  }

  public static string PrimaryExtension => ".v";
  public static string[] FileExtensions => [".v"];

  public static NcVideoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("NC camera feed writer has already been finished.");
    if (packet.StreamIndex != 0)
      throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex, "NC camera feed has only stream 0.");
    if (packet.Data.IsEmpty)
      return;

    // Split packets exceeding 65535 bytes across consecutive NC chunks so the 16-bit size field never overflows.
    var remaining = packet.Data.Span;
    Span<byte> hdr = stackalloc byte[NcVideoContainer.PacketHeaderSize];
    while (!remaining.IsEmpty) {
      var chunkLen = Math.Min(remaining.Length, ushort.MaxValue);
      hdr.Clear();
      BinaryPrimitives.WriteUInt32BigEndian(hdr[0..4], NcVideoContainer.SyncFlag);
      BinaryPrimitives.WriteUInt16LittleEndian(hdr[5..7], (ushort)chunkLen);
      this._output.Write(hdr);
      this._output.Write(remaining[..chunkLen]);
      remaining = remaining[chunkLen..];
    }
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("NC camera feed writer has already been finished.");
    if (this._output.Length == 0)
      throw new InvalidDataException("NC camera feed requires at least one non-empty video packet.");

    this._finished = true;
    return this._output.ToArray();
  }
}
