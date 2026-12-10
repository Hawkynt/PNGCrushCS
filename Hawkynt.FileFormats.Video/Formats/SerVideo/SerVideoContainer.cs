using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.SerVideo;

/// <summary>A SER (<c>.ser</c>) astronomical uncompressed capture video container (<c>LUCAM-RECORDER</c>).</summary>
/// <remarks>
/// Supports all SER v3 ColorID modes (MONO, BAYER RGGB/GRBG/GBRG/BGGR/CYYM/YCMY/YMCY/MYYC, RGB, BGR),
/// 8-bit and 9–16-bit sample depths with the historically inverted <c>LittleEndian</c> header flag
/// (<c>0</c> = little-endian samples, <c>1</c> = big-endian samples), observer/instrument/telescope/date
/// metadata, and optional 64-bit UTC per-frame timestamp trailers.
/// <para/>
/// Cross-checked against the SER v3 specification (Grischa Hahn) and FFmpeg's LGPL-2.1-or-later
/// <c>libavformat/serdec.c</c>.
/// </remarks>
[FormatMimeType("video/x-ser")]
public sealed class SerVideoContainer : IVideoContainerReader<SerVideoContainer> {

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  internal SerVideoContainer(
    ReadOnlyMemory<byte> data,
    SerHeader header,
    long[]? timestamps,
    MediaStreamInfo stream,
    VideoMetadata metadata) {
    this.Data = data;
    this.Header = header;
    this.Timestamps = timestamps;
    this._streams = [stream];
    this._metadata = metadata;
  }

  /// <summary>The raw SER file bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  /// <summary>Parsed 178-byte SER header.</summary>
  internal SerHeader Header { get; }

  /// <summary>Optional per-frame 64-bit UTC timestamps (100-ns ticks since 0001-01-01).</summary>
  public IReadOnlyList<long>? Timestamps { get; }

  public static string PrimaryExtension => ".ser";
  public static string[] FileExtensions => [".ser"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => SerVideoReader.LooksLikeSer(header) ? true : null;

  public static SerVideoContainer FromSpan(ReadOnlySpan<byte> data)
    => SerVideoReader.FromSpan(data);

  public static SerVideoContainer FromBytes(byte[] data)
    => SerVideoReader.FromBytes(data);

  public static SerVideoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("SER video file not found.", file.FullName);

    return SerVideoReader.FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(SerVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(SerVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return SerVideoReader.ReadPackets(container);
  }

  public static IEnumerable<CodedPacket> ReadPackets(SerVideoContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(SerVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }
}

/// <summary>Parsed fields of the 178-byte SER file header.</summary>
internal readonly record struct SerHeader(
  int LuId,
  int ColorId,
  int RawLittleEndianFlag,
  int Width,
  int Height,
  int PixelDepthPerPlane,
  int FrameCount,
  string Observer,
  string Instrument,
  string Telescope,
  long DateTimeLocalTicks,
  long DateTimeUtcTicks) {

  /// <summary>Number of colour planes per pixel (3 for RGB/BGR, 1 for mono/Bayer).</summary>
  public int Planes => this.ColorId is 100 or 101 ? 3 : 1;

  /// <summary>Bytes stored per sample (1 for depths 1–8, 2 for depths 9–16).</summary>
  public int BytesPerSample => this.PixelDepthPerPlane <= 8 ? 1 : 2;

  /// <summary>Exact raw byte length of one stored frame.</summary>
  public int RawFrameBytes => checked(this.Width * this.Height * this.Planes * this.BytesPerSample);

  /// <summary>
  /// Whether 16-bit samples are stored little-endian. Per the SER v3 quirk matched by FFmpeg's
  /// <c>serdec.c</c>, <c>RawLittleEndianFlag == 0</c> means little-endian and <c>1</c> means big-endian.
  /// </summary>
  public bool IsLittleEndianSamples => this.RawLittleEndianFlag == 0;
}
