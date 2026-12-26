using System;
using System.Buffers.Binary;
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
  private static readonly FourCC _MDAT = new("mdat");
  private static readonly FourCC _UUID = new("uuid");
  private static readonly FourCC _CNCV = new("CNCV");
  private static ReadOnlySpan<byte> _CanonUuid => [0x85, 0xc0, 0xb6, 0x87, 0x82, 0x0f, 0x11, 0xe0, 0x81, 0x11, 0xf4, 0xce, 0x46, 0x2b, 0x6a, 0x48];

  private readonly Mp4Container _movie;

  /// <summary>The entire Canon UUID box, including its identifier and private child boxes.</summary>
  public ReadOnlyMemory<byte> CanonMetadataBox { get; }

  /// <summary>Canon metadata children in file order, including unrecognised block types.</summary>
  public IReadOnlyList<CrmMetadataBlock> MetadataBlocks { get; }

  private CrmContainer(Mp4Container movie, ReadOnlyMemory<byte> metadata) {
    this._movie = movie;
    this.CanonMetadataBox = metadata;
    var blocks = new List<CrmMetadataBlock>();
    foreach (var uuid in BoxScanner.Walk(metadata, 0, metadata.Length))
      foreach (var child in BoxScanner.Children(metadata, uuid, 16))
        blocks.Add(new(child.Type.ToString(), child.Body));
    this.MetadataBlocks = blocks.AsReadOnly();
  }

  /// <summary>CRX compression description for a CRAW video track, if CMP1 is present.</summary>
  public CrmCompressionInfo? CompressionInfo(int streamIndex) {
    if ((uint)streamIndex >= (uint)this._movie.Tracks.Count)
      return null;
    var stream = this._movie.Tracks[streamIndex].Info;
    return CrmCompressionInfo.Parse(stream.CodecPrivateData, stream.Width, stream.Height);
  }

  public static string PrimaryExtension => ".crm";
  public static string[] FileExtensions => [".crm"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    // CR3 still images have the same ftyp brand. CNCV inside the Canon UUID
    // distinguishes the movie; arbitrary occurrences in mdat do not.
    if (!HasCanonBrand(header))
      return false;

    return IsCanonMovie(header[..Math.Min(header.Length, 4096)].ToArray());
  }

  internal static bool HasCanonBrand(ReadOnlySpan<byte> header) {
    if (header.Length < 12 || !header.Slice(4, 4).SequenceEqual("ftyp"u8))
      return false;

    var size = BinaryPrimitives.ReadUInt32BigEndian(header);
    if (size == 1)
      return header.Length >= 20 && BinaryPrimitives.ReadUInt64BigEndian(header[8..]) >= 24
        && header.Slice(16, 4).SequenceEqual("crx "u8);

    return size >= 16 && header.Slice(8, 4).SequenceEqual("crx "u8);
  }

  internal static bool IsCanonMovie(ReadOnlyMemory<byte> data) => !_FindMetadata(data).IsEmpty;

  internal static bool IsCanonMovie(FileInfo file) {
    try {
      using var stream = file.OpenRead();
      return IsCanonMovie(_ReadMovieHeader(stream, out _));
    } catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException) {
      return false;
    }
  }

  public static CrmContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static CrmContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    var metadata = _FindMetadata(data);
    if (metadata.IsEmpty)
      throw new InvalidDataException("Missing Canon CRM movie identity (crx brand and CanonCRM CNCV box).");

    return _Create(Mp4Reader.FromCanonBytes(data, _MediaRanges(data)), metadata);
  }

  private static CrmContainer _Create(Mp4Container movie, ReadOnlyMemory<byte> metadata) {
    if (!Mp4Container.Streams(movie).Any(s => s.Kind == MediaStreamKind.Video && s.Codec.ToString() == "CRAW"))
      throw new InvalidDataException("CRM movie has no CRAW video track.");

    return new(movie, metadata);
  }

  public static CrmContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    using var stream = file.OpenRead();
    var length = stream.Length;
    var header = _ReadMovieHeader(stream, out var mediaRanges);
    var metadata = _FindMetadata(header);
    if (metadata.IsEmpty)
      throw new InvalidDataException("Missing Canon CRM movie identity (crx brand and CanonCRM CNCV box).");

    return _Create(Mp4Reader.FromCanonHeader(header, file.FullName, length, mediaRanges), metadata);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(CrmContainer container) => Mp4Container.Streams(container._movie);

  /// <summary>The name under which <see cref="Metadata"/> carries the whole Canon metadata UUID box for a remux.</summary>
  internal const string CanonMetadataEntry = "Canon metadata UUID";

  public static VideoMetadata Metadata(CrmContainer container) {
    var movie = Mp4Container.Metadata(container._movie);
    return new() {
      Title = movie.Title, Artist = movie.Artist, Album = movie.Album, EncodedBy = movie.EncodedBy,
      CreationTime = movie.CreationTime, Duration = movie.Duration, Streams = movie.Streams,
      CoverArt = movie.CoverArt, TextEntries = movie.TextEntries,
      ContainerEntries = [.. movie.ContainerEntries, new("CRM", CanonMetadataEntry, 0, container.CanonMetadataBox)],
    };
  }

  internal static bool IsCanonMetadataBox(ReadOnlySpan<byte> box) {
    if (box.Length < 24 || BinaryPrimitives.ReadUInt32BigEndian(box) != box.Length || !box.Slice(4, 4).SequenceEqual("uuid"u8)
        || !box.Slice(8, 16).SequenceEqual(_CanonUuid))
      return false;
    var memory = box.ToArray();
    foreach (var uuid in BoxScanner.Walk(memory, 0, memory.Length))
      foreach (var tag in BoxScanner.Children(memory, uuid, 16))
        if (tag.Type == _CNCV && tag.Body.Span.StartsWith("CanonCRM"u8))
          return true;
    return false;
  }

  /// <summary>Reads one zero-based track sample directly through the chunk and timing tables.</summary>
  /// <remarks>No preceding media payload is read; the packet's timing and flags match sequential enumeration.</remarks>
  public CodedPacket ReadPacket(int streamIndex, long sampleIndex)
    => Mp4Container.ReadIndexedPacket(this._movie, streamIndex, sampleIndex);

  public static IEnumerable<CodedPacket> ReadPackets(CrmContainer container) => Mp4Container.ReadPackets(container._movie);

  public static IEnumerable<CodedPacket> ReadPackets(CrmContainer container, int streamIndex)
    => Mp4Container.ReadPackets(container._movie, streamIndex);

  // Keep only ftyp and moov in memory. All stco/co64 offsets remain absolute
  // offsets in the original file, which is opened anew for each packet walk.
  private static byte[] _ReadMovieHeader(FileStream stream, out IReadOnlyList<(long Start, long End)> mediaRanges) {
    const int maxHeaderSize = 128 * 1024 * 1024;
    using var result = new MemoryStream();
    Span<byte> header = stackalloc byte[16];
    var hasBrand = false;
    var hasMovie = false;
    var ranges = new List<(long Start, long End)>();
    var length = stream.Length;

    while (stream.Position < length) {
      var start = stream.Position;
      if (length - start < 8)
        throw new InvalidDataException("Truncated CRM box header.");

      stream.ReadExactly(header[..8]);
      var size32 = BinaryPrimitives.ReadUInt32BigEndian(header);
      var type = FourCC.ReadFrom(header[4..8]);
      var headerSize = 8;
      ulong size = size32;
      if (size32 == 1) {
        if (length - start < 16)
          throw new InvalidDataException("Truncated CRM extended box header.");
        stream.ReadExactly(header[8..]);
        size = BinaryPrimitives.ReadUInt64BigEndian(header[8..]);
        headerSize = 16;
      } else if (size32 == 0)
        size = (ulong)(length - start);

      if (size < (ulong)headerSize || size > (ulong)(length - start))
        throw new InvalidDataException($"CRM box '{type}' extends outside the file.");

      if (type == new FourCC("moof"))
        throw new NotSupportedException("Fragmented Canon CRM movies are not supported.");

      if (type == _MDAT)
        ranges.Add((start + headerSize, start + (long)size));

      if (type == _FTYP || type == _MOOV) {
        if ((type == _FTYP && hasBrand) || (type == _MOOV && hasMovie))
          throw new InvalidDataException($"Duplicate CRM '{type}' box.");
        if (size > (ulong)(maxHeaderSize - result.Length))
          throw new NotSupportedException("CRM movie header exceeds the 128 MiB limit.");

        hasBrand |= type == _FTYP;
        hasMovie |= type == _MOOV;
        stream.Position = start;
        var bytes = new byte[(int)size];
        stream.ReadExactly(bytes);
        result.Write(bytes);
      }

      stream.Position = start + (long)size;
    }

    if (!hasBrand || !hasMovie)
      throw new InvalidDataException("CRM is missing ftyp or moov.");

    if (ranges.Count == 0)
      throw new InvalidDataException("CRM is missing mdat.");

    mediaRanges = ranges;
    return result.ToArray();
  }

  private static IReadOnlyList<(long Start, long End)> _MediaRanges(ReadOnlyMemory<byte> file) {
    var ranges = new List<(long Start, long End)>();
    var end = 0;
    foreach (var box in BoxScanner.Walk(file, 0, file.Length)) {
      var whole = box.Whole(file);
      var size = BinaryPrimitives.ReadUInt32BigEndian(whole.Span);
      var declared = size switch {
        0 => (ulong)(file.Length - box.Offset),
        1 when whole.Length >= 16 => BinaryPrimitives.ReadUInt64BigEndian(whole.Span[8..]),
        _ => size,
      };
      if (box.Offset != end || declared != (ulong)whole.Length)
        throw new InvalidDataException($"Truncated CRM '{box.Type}' box.");

      end = box.BodyOffset + box.Body.Length;
      if (box.Type == _MDAT)
        ranges.Add((box.BodyOffset, end));
    }

    if (end != file.Length || ranges.Count == 0)
      throw new InvalidDataException("CRM has truncated box framing or no mdat.");

    return ranges;
  }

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
