using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.MpJpeg;

/// <summary>Writes a saved multipart JPEG body with one complete JPEG per part.</summary>
// The external conformance test is pending its first execution.
[VerifiedBy(ConformanceOracle.None)]
public sealed class MpJpegWriter : IVideoContainerWriter<MpJpegWriter> {

  private readonly MemoryStream _output = new();
  private bool _finished;
  private static ReadOnlySpan<byte> _Boundary => "--ffmpeg"u8;

  private MpJpegWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 1 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || !FileFormat.Codecs.MotionJpegDecoder.Accepts(streams[0]))
      throw new NotSupportedException("MIME multipart JPEG carries exactly one Motion JPEG video stream at index zero.");
  }

  public static string PrimaryExtension => MpJpegContainer.PrimaryExtension;
  public static string[] FileExtensions => MpJpegContainer.FileExtensions;

  public static MpJpegWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The MIME multipart JPEG writer has already finished.");
    if (packet.StreamIndex != 0 || !MpJpegContainer.IsCompleteJpeg(packet.Data.Span))
      throw new InvalidDataException("MIME multipart JPEG needs one complete JPEG packet on stream zero.");
    if (MpJpegContainer.FindBoundary(packet.Data.Span, 0, _Boundary) >= 0)
      throw new InvalidDataException("The JPEG contains the MIME delimiter on a line of its own.");

    ContainerWriterTools.WriteAscii(this._output, FormattableString.Invariant(
      $"--ffmpeg\r\nContent-Type: image/jpeg\r\nContent-Length: {packet.Data.Length}\r\n\r\n"));
    this._output.Write(packet.Data.Span);
    this._output.Write("\r\n"u8);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The MIME multipart JPEG writer has already finished.");
    this._finished = true;
    this._output.Write("--ffmpeg--\r\n"u8);
    return this._output.ToArray();
  }
}
