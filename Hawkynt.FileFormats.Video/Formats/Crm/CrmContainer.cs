using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mp4;
using FileFormat.Riff;

namespace FileFormat.Crm;

/// <summary>Canon Cinema RAW Light movie; coded samples and metadata without CRX decoding.</summary>
[FormatMimeType("video/x-canon-crm")]
[FormatDetectionPriority(90)]
public sealed class CrmContainer : IVideoContainerReader<CrmContainer> {

  private static readonly FourCC _FTYP = new("ftyp");
  private static readonly FourCC _MOOV = new("moov");
  private static readonly FourCC _UUID = new("uuid");
  private static readonly FourCC _CNCV = new("CNCV");
  private static ReadOnlySpan<byte> _CanonUuid => [0x85, 0xc0, 0xb6, 0x87, 0x82, 0x0f, 0x11, 0xe0, 0x81, 0x11, 0xf4, 0xce, 0x46, 0x2b, 0x6a, 0x48];

  private readonly Mp4Container _movie;

  /// <summary>The entire Canon UUID box, including its identifier and private child boxes.</summary>
  public ReadOnlyMemory<byte> CanonMetadataBox { get; }

  private CrmContainer(Mp4Container movie, ReadOnlyMemory<byte> metadata) {
    this._movie = movie;
    this.CanonMetadataBox = metadata;
  }

  public static string PrimaryExtension => ".crm";
  public static string[] FileExtensions => [".crm"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    // CR3 still images have the same ftyp brand. CNCV inside the Canon UUID
    // distinguishes the movie; arbitrary occurrences in mdat do not.
    if (header.Length < 12 || !header.Slice(4, 8).SequenceEqual("ftypcrx "u8))
      return false;

    return !_FindMetadata(header[..Math.Min(header.Length, 4096)].ToArray()).IsEmpty;
  }

  public static CrmContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static CrmContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    var metadata = _FindMetadata(data);
    if (metadata.IsEmpty)
      throw new InvalidDataException("Missing Canon CRM movie identity (crx brand and CanonCRM CNCV box).");

    var movie = Mp4Reader.FromCanonBytes(data);
    if (!Mp4Container.Streams(movie).Any(s => s.Kind == MediaStreamKind.Video && s.Codec.ToString() == "CRAW"))
      throw new InvalidDataException("CRM movie has no CRAW video track.");

    return new(movie, metadata);
  }

  public static CrmContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Length > Array.MaxLength)
      throw new NotSupportedException("CRM clips exceeding the array-backed container size limit require file-backed demuxing.");
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(CrmContainer container) => Mp4Container.Streams(container._movie);

  public static VideoMetadata Metadata(CrmContainer container) => Mp4Container.Metadata(container._movie);

  public static IEnumerable<CodedPacket> ReadPackets(CrmContainer container) => Mp4Container.ReadPackets(container._movie);

  public static IEnumerable<CodedPacket> ReadPackets(CrmContainer container, int streamIndex)
    => Mp4Container.ReadPackets(container._movie, streamIndex);

  private static ReadOnlyMemory<byte> _FindMetadata(ReadOnlyMemory<byte> file) {
    var brand = false;
    foreach (var box in BoxScanner.Walk(file, 0, file.Length)) {
      if (box.Type == _FTYP)
        brand = box.Body.Span.StartsWith("crx "u8);
      else if (brand && box.Type == _MOOV)
        foreach (var child in BoxScanner.Children(file, box)) {
          if (child.Type != _UUID || !child.Body.Span.StartsWith(_CanonUuid))
            continue;

          foreach (var tag in BoxScanner.Children(file, child, 16))
            if (tag.Type == _CNCV && tag.Body.Span.StartsWith("CanonCRM"u8))
              return child.Whole(file);
        }
    }

    return ReadOnlyMemory<byte>.Empty;
  }
}
