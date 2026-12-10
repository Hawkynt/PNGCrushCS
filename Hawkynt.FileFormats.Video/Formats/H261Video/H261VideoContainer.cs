using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.H261;
using FileFormat.Codecs.H263;
using FileFormat.Core;

namespace FileFormat.H261Video;

/// <summary>A raw ITU-T H.261 elementary video stream, split at byte-aligned picture start codes.</summary>
/// <remarks>
/// Derived from ITU-T Recommendation H.261 clause 4.2.1 (20-bit picture start code <c>0x00010</c>,
/// 5-bit temporal reference, 6-bit PTYPE, PEI/PSPARE, followed by 16-bit group-of-blocks start code
/// <c>0x0001</c> and 4-bit non-zero group number) and cross-checked against FFmpeg's LGPL-2.1-or-later
/// <c>libavformat/h261dec.c</c> and <c>libavcodec/h261_parser.c</c>.
/// </remarks>
[FormatMimeType("video/H261", "video/h261", "video/x-h261")]
public sealed class H261VideoContainer : IVideoContainerReader<H261VideoContainer> {

  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("H261");
  private static readonly Rational _SOURCE_CLOCK = new(30_000, 1_001);

  private readonly MediaStreamInfo[] _streams;

  private H261VideoContainer(ReadOnlyMemory<byte> data, H261PictureHeader firstHeader) {
    this.Data = data;
    var width = firstHeader.IsStillImage ? firstHeader.Width * 2 : firstHeader.Width;
    var height = firstHeader.IsStillImage ? firstHeader.Height * 2 : firstHeader.Height;
    this._streams = [
      new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = _CODEC,
        CodecId = "H261",
        Width = width,
        Height = height,
        FrameRate = _SOURCE_CLOCK,
      },
    ];
  }

  /// <summary>The raw elementary stream bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".h261";
  public static string[] FileExtensions => [".h261"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => _TryParsePictureHeader(header, 0, out _, out _) ? true : null;

  public static H261VideoContainer FromSpan(ReadOnlySpan<byte> data)
    => _Open(data.ToArray());

  public static H261VideoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static H261VideoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("H.261 video file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(H261VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(H261VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    var data = container.Data;
    var start = 0;
    long picture = 0;
    while (start < data.Length) {
      var next = _FindNextPictureStart(data.Span, start + 3);
      var end = next < 0 ? data.Length : next;
      var isKey = picture == 0 || _HasFreezePictureRelease(data.Span, start);
      yield return new(
        0,
        data.Slice(start, end - start),
        PresentationTimestamp: null,
        DecodeTimestamp: picture,
        IsKeyFrame: isKey);

      if (next < 0)
        yield break;

      start = next;
      ++picture;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(H261VideoContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(H261VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, _CODEC)] };
  }

  internal static bool IsPictureStart(ReadOnlySpan<byte> data)
    => _IsPictureStartCode(data, 0);

  private static H261VideoContainer _Open(ReadOnlyMemory<byte> data) {
    if (!_TryParsePictureHeader(data.Span, 0, out var header, out _))
      throw new InvalidDataException("The stream does not begin with a valid ITU-T H.261 picture start code and group-of-blocks header.");

    return new(data, header!);
  }

  private static bool _IsPictureStartCode(ReadOnlySpan<byte> data, int offset)
    => offset >= 0 && offset <= data.Length - 3
      && data[offset] == 0x00
      && data[offset + 1] == 0x01
      && (data[offset + 2] & 0xF0) == 0x00;

  private static bool _HasFreezePictureRelease(ReadOnlySpan<byte> data, int offset)
    => offset >= 0 && offset <= data.Length - 4 && (data[offset + 3] & 0x10) != 0;

  private static bool _TryParsePictureHeader(
    ReadOnlySpan<byte> data,
    int offset,
    out H261PictureHeader? header,
    out int groupNumber) {
    header = null;
    groupNumber = 0;

    // Minimum picture header + GBSC + GN is 20 (PSC) + 5 (TR) + 6 (PTYPE) + 1 (PEI=0) + 16 (GBSC) + 4 (GN) = 52 bits = 7 bytes.
    // Allow 6 bytes if we check bits carefully (52 bits requires byte index 6, i.e., 7 bytes).
    if (!_IsPictureStartCode(data, offset) || data.Length - offset < 7)
      return false;

    var reader = new H263BitReader(data[offset..]);
    try {
      var psc = reader.ReadBits(H261PictureHeader.StartCodeLength);
      if (psc != H261PictureHeader.StartCode)
        return false;

      var parsed = H261PictureHeader.Parse(ref reader);

      // Immediately after the picture header comes either a 16-bit GBSC (0x0001) + 4-bit GN (1..12)
      // or zero stuffing bits before GBSC. Check for GBSC + valid GN.
      if (reader.BitsRemaining < H261PictureHeader.GroupStartCodeLength + 4)
        return false;

      var gbsc = reader.ReadBits(H261PictureHeader.GroupStartCodeLength);
      if (gbsc != H261PictureHeader.GroupStartCode)
        return false;

      var gn = reader.ReadBits(4);
      if (gn is < 1 or > 12)
        return false;

      if (!parsed.IsCif && gn is not (1 or 3 or 5))
        return false;

      header = parsed;
      groupNumber = gn;
      return true;
    } catch (InvalidDataException) {
      return false;
    } catch (EndOfStreamException) {
      return false;
    }
  }

  private static int _FindNextPictureStart(ReadOnlySpan<byte> span, int offset) {
    for (var i = Math.Max(0, offset); i <= span.Length - 7; ++i) {
      if (_IsPictureStartCode(span, i) && _TryParsePictureHeader(span, i, out _, out _))
        return i;
    }

    return -1;
  }
}
