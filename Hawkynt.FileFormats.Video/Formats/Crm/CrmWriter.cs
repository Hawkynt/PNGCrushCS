using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mp4;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Crm;

/// <summary>Writes a Canon Cinema RAW Light movie by copying the coded samples of an existing one.</summary>
/// <remarks>
/// A packet-copy remux, not a new recording: the Canon metadata UUID (CNCV, CMT1–4 and the rest) and
/// every track's sample entry come from the CRM the packets were read from and are written back
/// verbatim, because what Canon requires of them beyond the published box structure is not known.
/// The movie is written as the C200 capture lays it out: an <c>ftyp</c> with major brand
/// <c>crx </c> and compatible brands <c>crx </c> and <c>isom</c>, one <c>mdat</c>, and a <c>moov</c>
/// that opens with the Canon UUID; the timecode track keeps its <c>tmcd</c> handler. Sample tables
/// are the shared MP4 writer's: one chunk per sample, 32-bit offsets, so the movie stays under 4 GiB.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class CrmWriter : IVideoContainerWriter<CrmWriter> {

  private readonly Mp4Writer _movie;

  private CrmWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (!streams.Any(s => s.Kind == MediaStreamKind.Video && s.Codec.ToString() == "CRAW"))
      throw new NotSupportedException("A CRM movie needs a CRAW video track.");

    var canon = metadata.ContainerEntries
      .Where(e => e.Container == "CRM" && e.Name == CrmContainer.CanonMetadataEntry && e.StreamIndex == null)
      .Select(e => e.Value).FirstOrDefault();
    if (canon.IsEmpty || !CrmContainer.IsCanonMetadataBox(canon.Span))
      throw new NotSupportedException(
        "A CRM movie is written only from an original one: its Canon metadata UUID with CNCV \"CanonCRM\" is required and is not synthesised.");

    this._movie = Mp4Writer.CreateWithPrologue(streams, metadata, _WriteFileType,
      moov => moov.Write(canon.Span),
      static info => info.Kind == MediaStreamKind.Data && info.Codec.ToString() == "tmcd" ? "tmcd" : null);
  }

  public static string PrimaryExtension => CrmContainer.PrimaryExtension;
  public static string[] FileExtensions => CrmContainer.FileExtensions;

  public static CrmWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) => this._movie.WritePacket(packet);

  public byte[] Finish() => this._movie.Finish();

  private static void _WriteFileType(Stream output)
    => ContainerWriterTools.WriteBox(output, "ftyp", body => {
      ContainerWriterTools.WriteAscii(body, "crx ");
      ContainerWriterTools.WriteUInt32BigEndian(body, 1);
      ContainerWriterTools.WriteAscii(body, "crx ");
      ContainerWriterTools.WriteAscii(body, "isom");
    });
}
