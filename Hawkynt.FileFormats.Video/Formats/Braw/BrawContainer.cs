using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using FileFormat.Core;
using FileFormat.Mp4;

namespace FileFormat.Braw;

/// <summary>Blackmagic RAW clips, demuxed as indexed QuickTime samples without decoding the sensor data.</summary>
[FormatMimeType("video/x-braw")]
public sealed class BrawContainer : IVideoContainerReader<BrawContainer> {

  private readonly Mp4Container _movie;

  private BrawContainer(Mp4Container movie) => this._movie = movie;

  public static string PrimaryExtension => ".braw";
  public static string[] FileExtensions => [".braw"];

  /// <summary>The original clip, including private atoms not interpreted by the MOV reader.</summary>
  public ReadOnlyMemory<byte> File => this._movie.File;

  /// <summary>Recognises a BRAW video sample description, not a byte pattern inside a frame.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => new BrawSignature(header).Matches() ? true : null;

  internal static bool MatchesFile(Stream stream) => new BrawSignature(stream).Matches();

  internal static bool IsBrawTag(CodecTag codec)
    => codec.ToString() is "brxq" or "brhq" or "brst" or "brlt" or "brvl" or "brvm"
      or "braw" or "brvn" or "brs2" or "brxh";

  public static BrawContainer FromSpan(ReadOnlySpan<byte> data) => _Open(Mp4Container.FromSpan(data));

  public static BrawContainer FromBytes(byte[] data) => _Open(Mp4Container.FromBytes(data));

  public static BrawContainer FromFile(FileInfo file) => _Open(Mp4Container.FromFile(file));

  private static BrawContainer _Open(Mp4Container movie) {
    if (!Mp4Container.Streams(movie).Any(stream => stream.Kind == MediaStreamKind.Video && IsBrawTag(stream.Codec)))
      throw new InvalidDataException("Blackmagic RAW clip has no recognised BRAW video sample description.");

    return new(movie);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(BrawContainer container)
    => Mp4Container.Streams(container._movie);

  /// <summary>Ordinary MOV metadata and text from the movie-level keyed metadata atom.</summary>
  public static VideoMetadata Metadata(BrawContainer container) {
    var metadata = Mp4Container.Metadata(container._movie);
    var texts = new List<TextMetadataEntry>(metadata.TextEntries);
    foreach (var entry in ReadClipMetadata(container))
      if (entry.Namespace == "mdta" && entry.Type == 1)
        texts.Add(new(entry.Key, Encoding.UTF8.GetString(entry.Value.Span)));

    return new() {
      Title = metadata.Title,
      Artist = metadata.Artist,
      Album = metadata.Album,
      EncodedBy = metadata.EncodedBy,
      CreationTime = metadata.CreationTime,
      Duration = metadata.Duration,
      Streams = metadata.Streams,
      CoverArt = metadata.CoverArt,
      TextEntries = texts,
    };
  }

  /// <summary>Movie-level metadata with original types, locales and value bytes intact.</summary>
  public static IReadOnlyList<BrawMetadataEntry> ReadClipMetadata(BrawContainer container)
    => BrawClipMetadata.Read(container.File);

  public static IEnumerable<CodedPacket> ReadPackets(BrawContainer container)
    => Mp4Container.ReadPackets(container._movie);

  public static IEnumerable<CodedPacket> ReadPackets(BrawContainer container, int streamIndex)
    => Mp4Container.ReadPackets(container._movie, streamIndex);

  /// <summary>Reads ancillary JSON without modifying the clip or interpreting camera colour science.</summary>
  /// <remarks>The caller owns the returned document and supplies the companion file explicitly.</remarks>
  public static JsonDocument ReadSidecar(Stream sidecar) {
    ArgumentNullException.ThrowIfNull(sidecar);
    return JsonDocument.Parse(sidecar);
  }
}
