using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.H261;
using FileFormat.Codecs.H263;
using FileFormat.Core;

namespace FileFormat.H261Video;

/// <summary>A raw ITU-T H.261 elementary video stream, split into pictures at its picture start codes.</summary>
/// <remarks>
/// Derived from ITU-T Recommendation H.261 clause 4.2.1 (20-bit picture start code <c>0x00010</c>,
/// 5-bit temporal reference, 6-bit PTYPE, PEI/PSPARE, followed by 16-bit group-of-blocks start code
/// <c>0x0001</c> and 4-bit non-zero group number). The picture split is converted from FFmpeg's
/// LGPL-2.1-or-later <c>libavcodec/h261_parser.c</c>: start codes are found at any bit, since an
/// encoder need not align them, and the cut falls on the byte FFmpeg cuts at, so packets match
/// <c>ffprobe -f h261</c> one for one.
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
    foreach (var end in _PictureEnds(data)) {
      yield return _Packet(data.Slice(start, end - start), picture++);
      start = end;
    }

    if (start < data.Length)
      yield return _Packet(data[start..], picture);
  }

  private static CodedPacket _Packet(ReadOnlyMemory<byte> data, long picture)
    => new(
      0,
      data,
      PresentationTimestamp: null,
      DecodeTimestamp: picture,
      IsKeyFrame: picture == 0 || _HasFreezePictureRelease(data.Span));

  /// <summary>Where each picture but the last ends, cut where FFmpeg's <c>h261_parser.c</c> cuts.</summary>
  /// <remarks>
  /// The parser shifts the stream a byte at a time through a 32-bit window and looks for the 20-bit
  /// start code at each of eight bit offsets; having found the start of one picture, the next match
  /// ends it two bytes before the byte that completed the match. After a cut it resumes at the cut
  /// with the window's low bytes replaced by <c>0xFF00</c>, so it finds the code it cut at once more as
  /// the start of the following picture.
  /// </remarks>
  private static IEnumerable<int> _PictureEnds(ReadOnlyMemory<byte> data) {
    var length = data.Length;
    var state = 0u;
    var i = 0;
    while (true) {
      var found = false;
      for (; i < length && !found; ++i) {
        state = (state << 8) | data.Span[i];
        found = _HoldsStartCode(state);
      }

      if (!found)
        yield break;

      var end = -1;
      for (; i < length; ++i) {
        state = (state << 8) | data.Span[i];
        if (_HoldsStartCode(state)) {
          end = i - 2;
          break;
        }
      }

      if (end < 0)
        yield break;

      yield return end;
      state = (state >> 24) + 0xFF00;
      i = end;
    }
  }

  private static bool _HoldsStartCode(uint state) {
    for (var shift = 0; shift < 8; ++shift)
      if (((state >> shift) & 0xFFFFF0) == 0x000100)
        return true;

    return false;
  }

  public static IEnumerable<CodedPacket> ReadPackets(H261VideoContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(H261VideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, _CODEC)] };
  }

  /// <summary>Whether <paramref name="data"/> opens with a picture start code, whole or cut as the parser cuts it.</summary>
  internal static bool IsPictureStart(ReadOnlySpan<byte> data)
    => H261PictureHeader.StartCodeEndAtPacketStart(data) >= 0;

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

  /// <summary>PTYPE bit 3, Freeze Picture Release: after the start code, five bits of TR and two of PTYPE.</summary>
  private static bool _HasFreezePictureRelease(ReadOnlySpan<byte> packet) {
    var codeEnd = H261PictureHeader.StartCodeEndAtPacketStart(packet);
    if (codeEnd < 0)
      return false;

    var bit = codeEnd + 5 + 2;
    return bit < packet.Length * 8 && (packet[bit >> 3] & (0x80 >> (bit & 7))) != 0;
  }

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
}
