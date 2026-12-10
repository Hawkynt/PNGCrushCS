using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Vc1Rcv;

/// <summary>A SMPTE 421M Annex L (RCV v1 / v2) VC-1 Simple/Main profile test bitstream container.</summary>
/// <remarks>
/// Wraps Simple and Main profile VC-1 frames with a 20-byte (RCV v1, marker <c>0x85</c>) or
/// 36-byte (RCV v2, marker <c>0xC5</c>) sequence header carrying <c>STRUCT_C</c>, <c>STRUCT_A</c>
/// (height, width) and, in v2, <c>STRUCT_B</c> (level, CBR, HRD buffer/rate, frame rate) plus
/// per-frame key-frame flags and millisecond timestamps.
/// <para/>
/// Cross-checked against SMPTE 421M Annex L and FFmpeg's LGPL-2.1-or-later
/// <c>libavformat/vc1test.c</c> and <c>libavformat/vc1testenc.c</c>.
/// </remarks>
[FormatMimeType("video/x-vc1test", "video/vc1")]
public sealed class Vc1RcvContainer : IVideoContainerReader<Vc1RcvContainer> {

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  internal Vc1RcvContainer(
    ReadOnlyMemory<byte> data,
    bool isVersion2,
    int declaredFrameCount,
    int dataOffset,
    MediaStreamInfo stream,
    VideoMetadata metadata) {
    this.Data = data;
    this.IsVersion2 = isVersion2;
    this.DeclaredFrameCount = declaredFrameCount;
    this.DataOffset = dataOffset;
    this._streams = [stream];
    this._metadata = metadata;
  }

  /// <summary>The raw RCV file bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  /// <summary>Whether the file uses RCV v2 (<c>0xC5</c>, with timestamps and key-frame flags) rather than v1 (<c>0x85</c>).</summary>
  public bool IsVersion2 { get; }

  /// <summary>The frame count stated in the 24-bit header field, or <c>0xFFFFFF</c> when unspecified.</summary>
  public int DeclaredFrameCount { get; }

  /// <summary>Byte offset where the first frame layer begins.</summary>
  internal int DataOffset { get; }

  public static string PrimaryExtension => ".rcv";
  public static string[] FileExtensions => [".rcv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => Vc1RcvReader.LooksLikeRcv(header) ? true : null;

  public static Vc1RcvContainer FromSpan(ReadOnlySpan<byte> data)
    => Vc1RcvReader.FromSpan(data);

  public static Vc1RcvContainer FromBytes(byte[] data)
    => Vc1RcvReader.FromBytes(data);

  public static Vc1RcvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("VC-1 RCV file not found.", file.FullName);

    return Vc1RcvReader.FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Vc1RcvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(Vc1RcvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return Vc1RcvReader.ReadPackets(container);
  }

  public static IEnumerable<CodedPacket> ReadPackets(Vc1RcvContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(Vc1RcvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }
}
