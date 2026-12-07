using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Filmstrip;

/// <summary>An Adobe Filmstrip (<c>.flm</c>) container of vertically stacked 32-bit RGBA frames with a 36-byte <c>Rand</c> trailer.</summary>
/// <remarks>
/// Cross-checked against MultimediaWiki's Adobe Filmstrip specification and FFmpeg's LGPL-2.1-or-later
/// <c>libavformat/filmstripdec.c</c> and <c>libavformat/filmstripenc.c</c>. Detection requires the
/// exact 36-byte <c>Rand</c> trailer and matching total file size so Flimatic <c>.flm</c> still images
/// are never claimed.
/// </remarks>
[FormatMimeType("video/x-filmstrip")]
public sealed class FilmstripContainer : IVideoContainerReader<FilmstripContainer> {

  internal const int TrailerLength = 36;
  internal const uint MagicRand = 0x52616E64u; // "Rand"

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  private FilmstripContainer(
    ReadOnlyMemory<byte> data,
    int width,
    int height,
    int frameCount,
    int leading,
    int frameRate) {
    this.Data = data;
    this.Width = width;
    this.Height = height;
    this.FrameCount = frameCount;
    this.Leading = leading;
    this.FrameRate = frameRate;

    var bih = new byte[BitmapInfoHeader.StructSize];
    new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize,
      Width: width,
      Height: -height, // top-down BGRA32
      Planes: 1,
      BitsPerPixel: 32,
      Compression: 0,
      ImageSize: checked(width * height * 4),
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: 0,
      ImportantColors: 0).WriteTo(bih);

    var rate = frameRate > 0 ? new Rational(frameRate, 1) : default;
    var tb = frameRate > 0 ? new Rational(1, frameRate) : default;

    this._streams = [
      new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.None,
        Handler = CodecTag.FromCharacters("DIB "),
        CodecId = "V_MS/VFW/FOURCC",
        Width = width,
        Height = height,
        BitsPerPixel = 32,
        FrameRate = rate,
        TimeBase = tb,
        DeclaredFrameCount = frameCount,
        CodecPrivateData = bih,
      },
    ];

    this._metadata = new() {
      TextEntries = leading > 0 ? [new("leading", leading.ToString())] : [],
      Streams = [new(0, MediaStreamKind.Video, CodecTag.None)],
    };
  }

  /// <summary>The raw Adobe Filmstrip bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  /// <summary>Frame width in pixels.</summary>
  public int Width { get; }

  /// <summary>Visible frame height in pixels.</summary>
  public int Height { get; }

  /// <summary>Number of frames declared in the trailer.</summary>
  public int FrameCount { get; }

  /// <summary>Number of leading rows inserted between frames.</summary>
  public int Leading { get; }

  /// <summary>Frame rate in frames per second declared in the trailer.</summary>
  public int FrameRate { get; }

  public static string PrimaryExtension => ".flm";
  public static string[] FileExtensions => [".flm"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= TrailerLength && MatchesTrailer(header[^TrailerLength..], header.Length) ? true : null;

  /// <summary>Validates a 36-byte Adobe Filmstrip trailer against the total byte length of the file.</summary>
  internal static bool MatchesTrailer(ReadOnlySpan<byte> trailer, long totalLength)
    => _TryParseTrailer(trailer, totalLength, out _, out _, out _, out _, out _);

  public static FilmstripContainer FromSpan(ReadOnlySpan<byte> data)
    => _Open(data.ToArray());

  public static FilmstripContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static FilmstripContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Adobe Filmstrip file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(FilmstripContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(FilmstripContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    var width = container.Width;
    var height = container.Height;
    var visibleBytes = checked(width * height * 4);
    var strideBytes = checked(width * (height + container.Leading) * 4);

    for (var i = 0; i < container.FrameCount; ++i) {
      var offset = i * strideBytes;
      var src = container.Data.Span.Slice(offset, visibleBytes);
      // Convert Filmstrip RGBA32 to BI_RGB top-down BGRA32 for RawVideoDecoder interoperability.
      var bgra = new byte[visibleBytes];
      for (var p = 0; p < visibleBytes; p += 4) {
        bgra[p] = src[p + 2];     // B
        bgra[p + 1] = src[p + 1]; // G
        bgra[p + 2] = src[p];     // R
        bgra[p + 3] = src[p + 3]; // A
      }

      yield return new(
        StreamIndex: 0,
        Data: bgra,
        PresentationTimestamp: i,
        DecodeTimestamp: i,
        IsKeyFrame: true);
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(FilmstripContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(FilmstripContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }

  private static FilmstripContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (span.Length < TrailerLength)
      throw new InvalidDataException($"An Adobe Filmstrip file requires at least a {TrailerLength}-byte trailer; found {span.Length} bytes.");

    var trailer = span[^TrailerLength..];
    if (BinaryPrimitives.ReadUInt32BigEndian(trailer) != MagicRand)
      throw new InvalidDataException("The file does not end with an Adobe Filmstrip 'Rand' 36-byte trailer.");

    var packing = BinaryPrimitives.ReadUInt16BigEndian(trailer[8..]);
    if (packing != 0)
      throw new NotSupportedException($"Adobe Filmstrip packing mode {packing} is not supported; only uncompressed RGBA (packing 0) is supported.");

    if (!_TryParseTrailer(trailer, span.Length, out var width, out var height, out var frameCount, out var leading, out var fps))
      throw new InvalidDataException("Adobe Filmstrip trailer dimensions or frame count do not match the file size.");

    return new(data, width, height, frameCount, leading, fps);
  }

  private static bool _TryParseTrailer(
    ReadOnlySpan<byte> trailer,
    long totalLength,
    out int width,
    out int height,
    out int frameCount,
    out int leading,
    out int fps) {
    width = 0;
    height = 0;
    frameCount = 0;
    leading = 0;
    fps = 0;

    if (trailer.Length < TrailerLength || totalLength < TrailerLength)
      return false;

    if (BinaryPrimitives.ReadUInt32BigEndian(trailer) != MagicRand)
      return false;

    var numFrames = BinaryPrimitives.ReadUInt32BigEndian(trailer[4..]);
    var packing = BinaryPrimitives.ReadUInt16BigEndian(trailer[8..]);
    var w = BinaryPrimitives.ReadUInt16BigEndian(trailer[12..]);
    var h = BinaryPrimitives.ReadUInt16BigEndian(trailer[14..]);
    var lead = BinaryPrimitives.ReadUInt16BigEndian(trailer[16..]);
    var rate = BinaryPrimitives.ReadUInt16BigEndian(trailer[18..]);

    if (packing != 0 || w == 0 || h == 0 || numFrames == 0)
      return false;

    var expectedBytes = (ulong)numFrames * (ulong)(h + lead) * (ulong)w * 4UL + (ulong)TrailerLength;
    if (expectedBytes != (ulong)totalLength || numFrames > int.MaxValue)
      return false;

    width = w;
    height = h;
    frameCount = (int)numFrames;
    leading = lead;
    fps = rate;
    return true;
  }
}
