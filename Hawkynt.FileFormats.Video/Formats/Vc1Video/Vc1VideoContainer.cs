using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Vc1Video;

/// <summary>A raw SMPTE 421M Annex E / Annex G VC-1 Advanced Profile elementary byte stream.</summary>
/// <remarks>
/// Handles start-code delimited EBDUs (<c>00 00 01 0F</c> sequence header, <c>0E</c> entry point,
/// <c>0D</c> frame, <c>0C</c> field, <c>0B</c> slice, <c>0A</c> end of sequence, <c>1B..1F</c> user
/// data) and Annex E emulation-prevention byte removal (<c>00 00 03</c>).
/// <para/>
/// Cross-checked against SMPTE 421M-2006 clause 6.1 / Annex E / Annex G and FFmpeg's
/// LGPL-2.1-or-later <c>libavformat/vc1dec.c</c> and <c>libavcodec/vc1_parser.c</c>.
/// </remarks>
[FormatMimeType("video/vc1", "video/x-vc1")]
public sealed class Vc1VideoContainer : IVideoContainerReader<Vc1VideoContainer> {

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  internal Vc1VideoContainer(ReadOnlyMemory<byte> data, MediaStreamInfo stream, VideoMetadata metadata, bool interlaced) {
    this.Data = data;
    this._streams = [stream];
    this._metadata = metadata;
    this.Interlaced = interlaced;
  }

  /// <summary>The raw VC-1 Annex E elementary stream bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  /// <summary>Whether the sequence header signals interlaced coding (<c>INTERLACE == 1</c>).</summary>
  public bool Interlaced { get; }

  public static string PrimaryExtension => ".vc1";
  public static string[] FileExtensions => [".vc1"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => Vc1VideoReader.LooksLikeByteStream(header) ? true : null;

  public static Vc1VideoContainer FromSpan(ReadOnlySpan<byte> data)
    => Vc1VideoReader.FromSpan(data);

  public static Vc1VideoContainer FromBytes(byte[] data)
    => Vc1VideoReader.FromBytes(data);

  public static Vc1VideoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("VC-1 elementary stream file not found.", file.FullName);

    return Vc1VideoReader.FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Vc1VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(Vc1VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return Vc1VideoReader.Split(container.Data, container.Interlaced);
  }

  public static IEnumerable<CodedPacket> ReadPackets(Vc1VideoContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(Vc1VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }
}
