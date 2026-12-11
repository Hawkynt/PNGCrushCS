using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.MtvVideo;

/// <summary>An MTV (Chinese MP4 player <c>.mtv</c>) container interleaving 512-byte MP3 audio subchunks with bottom-up RGB565BE video frames.</summary>
/// <remarks>
/// 512-byte <c>AMV</c>/<c>MP3</c> header layout and segment interleaving cross-checked against
/// FFmpeg's LGPL-2.1-or-later <c>libavformat/mtv.c</c>.
/// </remarks>
[FormatDetectionPriority(56)]
[FormatMimeType("video/x-mtv")]
public sealed class MtvVideoContainer : IVideoContainerReader<MtvVideoContainer> {

  internal const int HeaderSize = 512;
  internal const int AudioPaddingSize = 12;
  internal const int AudioSubchunkDataSize = 500;
  internal const int AudioSubsegmentSize = AudioPaddingSize + AudioSubchunkDataSize;
  internal const int DefaultAudioSampleRate = 44100;

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;
  private readonly int _width;
  private readonly int _height;
  private readonly int _imageSegmentSize;
  private readonly int _audioSubsegments;
  private readonly int _fullSegmentSize;

  private MtvVideoContainer(
    ReadOnlyMemory<byte> data,
    int width,
    int height,
    int imageSegmentSize,
    int audioSubsegments,
    int fps) {
    this.Data = data;
    this._width = width;
    this._height = height;
    this._imageSegmentSize = imageSegmentSize;
    this._audioSubsegments = audioSubsegments;
    this._fullSegmentSize = checked(audioSubsegments * AudioSubsegmentSize + imageSegmentSize);

    var stride = (width * 3 + 3) & ~3;
    var bih = new byte[BitmapInfoHeader.StructSize];
    new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize,
      Width: width,
      Height: -height, // top-down BGR24 for RawVideoDecoder interoperability
      Planes: 1,
      BitsPerPixel: 24,
      Compression: 0,
      ImageSize: checked(stride * height),
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: 0,
      ImportantColors: 0).WriteTo(bih);

    var frameCount = Math.Max(0, (data.Length - HeaderSize) / this._fullSegmentSize);
    this._streams = [
      new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.None,
        Handler = CodecTag.FromCharacters("DIB "),
        CodecId = "V_MS/VFW/FOURCC",
        Width = width,
        Height = height,
        BitsPerPixel = 24,
        FrameRate = new Rational(fps, 1),
        TimeBase = new Rational(1, fps),
        DeclaredFrameCount = frameCount,
        CodecPrivateData = bih,
      },
      new() {
        Index = 1,
        Kind = MediaStreamKind.Audio,
        Codec = CodecTag.FromCharacters(".mp3"),
        CodecId = "A_MPEG/L3",
        SampleRate = DefaultAudioSampleRate,
        Channels = 2,
        TimeBase = new Rational(1, DefaultAudioSampleRate),
      },
    ];

    this._metadata = new() {
      Streams = [
        new(0, MediaStreamKind.Video, CodecTag.None),
        new(1, MediaStreamKind.Audio, CodecTag.FromCharacters(".mp3")),
      ],
    };
  }

  /// <summary>The raw MTV video file bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".mtv";
  public static string[] FileExtensions => [".mtv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 64
       && header[0] == (byte)'A' && header[1] == (byte)'M' && header[2] == (byte)'V'
       && header[43] == (byte)'M' && header[44] == (byte)'P' && header[45] == (byte)'3'
       && header[51] != 0
       && (BinaryPrimitives.ReadUInt16LittleEndian(header[52..]) != 0
           || BinaryPrimitives.ReadUInt16LittleEndian(header[54..]) != 0)
      ? true
      : null;

  public static MtvVideoContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static MtvVideoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static MtvVideoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("MTV file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(MtvVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(MtvVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var pos = HeaderSize;
    var length = container.Data.Length;
    var videoPts = 0L;
    var audioOrdinal = 0L;

    while (pos < length) {
      var rel = (pos - HeaderSize + container._imageSegmentSize) % container._fullSegmentSize;
      if (rel != 0) {
        if (pos + AudioSubsegmentSize > length)
          yield break;

        yield return new(
          StreamIndex: 1,
          Data: container.Data.Slice(pos + AudioPaddingSize, AudioSubchunkDataSize),
          PresentationTimestamp: audioOrdinal,
          DecodeTimestamp: audioOrdinal,
          IsKeyFrame: true);

        ++audioOrdinal;
        pos += AudioSubsegmentSize;
      } else {
        if (pos + container._imageSegmentSize > length)
          yield break;

        var bgr = _Rgb565BeBottomUpToTopDownBgr24(
          container.Data.Span.Slice(pos, container._imageSegmentSize),
          container._width,
          container._height);

        yield return new(
          StreamIndex: 0,
          Data: bgr,
          PresentationTimestamp: videoPts,
          DecodeTimestamp: videoPts,
          IsKeyFrame: true);

        ++videoPts;
        pos += container._imageSegmentSize;
      }
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(MtvVideoContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    foreach (var pkt in ReadPackets(container))
      if (pkt.StreamIndex == streamIndex)
        yield return pkt;
  }

  public static VideoMetadata Metadata(MtvVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }

  private static MtvVideoContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (span.Length < HeaderSize)
      throw new InvalidDataException($"MTV requires a {HeaderSize}-byte header; found {span.Length} bytes.");
    if (span[0] != (byte)'A' || span[1] != (byte)'M' || span[2] != (byte)'V'
        || span[43] != (byte)'M' || span[44] != (byte)'P' || span[45] != (byte)'3')
      throw new InvalidDataException("Data does not carry the MTV 'AMV'/'MP3' header.");

    var audioBitrate = BinaryPrimitives.ReadUInt16LittleEndian(span[46..]);
    var width = (int)BinaryPrimitives.ReadUInt16LittleEndian(span[52..]);
    var height = (int)BinaryPrimitives.ReadUInt16LittleEndian(span[54..]);
    var imageSegSize = (int)BinaryPrimitives.ReadUInt16LittleEndian(span[56..]);
    var audioSubsegments = (int)BinaryPrimitives.ReadUInt16LittleEndian(span[62..]);

    if (width == 0 && height > 0)
      width = imageSegSize / 2 / height;
    if (height == 0 && width > 0)
      height = imageSegSize / 2 / width;

    if (width <= 0 || height <= 0 || imageSegSize < width * height * 2)
      throw new InvalidDataException($"Invalid MTV picture geometry {width}x{height} (image segment {imageSegSize}).");
    if (audioSubsegments <= 0)
      throw new InvalidDataException("MTV audio subsegment count must be positive.");

    var fps = (audioBitrate / 4) / audioSubsegments;
    if (fps <= 0)
      throw new InvalidDataException($"Invalid MTV frame rate derived from bitrate {audioBitrate} and {audioSubsegments} audio subsegments.");

    return new(data, width, height, imageSegSize, audioSubsegments, fps);
  }

  private static byte[] _Rgb565BeBottomUpToTopDownBgr24(ReadOnlySpan<byte> src, int width, int height) {
    var dstStride = (width * 3 + 3) & ~3;
    var dst = new byte[checked(dstStride * height)];
    for (var y = 0; y < height; ++y) {
      var srcRow = src.Slice((height - 1 - y) * width * 2, width * 2);
      var dstRow = dst.AsSpan(y * dstStride, dstStride);
      for (var x = 0; x < width; ++x) {
        var v = BinaryPrimitives.ReadUInt16BigEndian(srcRow.Slice(x * 2, 2));
        var r5 = (v >> 11) & 0x1F;
        var g6 = (v >> 5) & 0x3F;
        var b5 = v & 0x1F;
        dstRow[x * 3] = (byte)((b5 << 3) | (b5 >> 2));
        dstRow[x * 3 + 1] = (byte)((g6 << 2) | (g6 >> 4));
        dstRow[x * 3 + 2] = (byte)((r5 << 3) | (r5 >> 2));
      }
    }

    return dst;
  }
}
