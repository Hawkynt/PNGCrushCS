using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Smjpeg;

/// <summary>A Loki SDL Motion JPEG (<c>SMJPEG</c>) container carrying Motion JPEG video and optional PCM/ADPCM audio.</summary>
/// <remarks>
/// Magic signature, header chunks (<c>_TXT</c>, <c>_VID</c>, <c>_SND</c>, <c>HEND</c>), and packet
/// chunks (<c>vidD</c>, <c>sndD</c>, <c>DONE</c>) cross-checked against FFmpeg's LGPL-2.1-or-later
/// <c>libavformat/smjpegdec.c</c> and <c>libavformat/smjpegenc.c</c>.
/// </remarks>
[FormatDetectionPriority(60)]
[FormatMimeType("video/x-smjpeg")]
public sealed class SmjpegContainer : IVideoContainerReader<SmjpegContainer> {

  internal static ReadOnlySpan<byte> Magic => "\0\nSMJPEG"u8;

  internal const uint TagTxt = 0x5458545Fu;  // "_TXT"
  internal const uint TagSnd = 0x444E535Fu;  // "_SND"
  internal const uint TagVid = 0x4449565Fu;  // "_VID"
  internal const uint TagHend = 0x444E4548u; // "HEND"
  internal const uint TagSndD = 0x44646E73u; // "sndD"
  internal const uint TagVidD = 0x44646976u; // "vidD"
  internal const uint TagDone = 0x454E4F44u; // "DONE"
  internal const uint TagJfif = 0x4649464Au; // "JFIF"

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;
  private readonly int _videoStreamIndex;
  private readonly int _audioStreamIndex;
  private readonly int _dataOffset;

  private SmjpegContainer(
    ReadOnlyMemory<byte> data,
    MediaStreamInfo[] streams,
    VideoMetadata metadata,
    int videoStreamIndex,
    int audioStreamIndex,
    int dataOffset) {
    this.Data = data;
    this._streams = streams;
    this._metadata = metadata;
    this._videoStreamIndex = videoStreamIndex;
    this._audioStreamIndex = audioStreamIndex;
    this._dataOffset = dataOffset;
  }

  /// <summary>The raw SMJPEG bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".smj";
  public static string[] FileExtensions => [".smj", ".smjpeg", ".mjpg"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 8 && header[..8].SequenceEqual(Magic) ? true : null;

  public static SmjpegContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static SmjpegContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static SmjpegContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("SMJPEG file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(SmjpegContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(SmjpegContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var pos = container._dataOffset;
    var length = container.Data.Length;

    while (pos + 4 <= length) {
      var tag = _ReadU32Le(container.Data, pos);
      pos += 4;

      if (tag == TagDone)
        yield break;

      if (tag is not (TagVidD or TagSndD))
        throw new InvalidDataException($"Unknown SMJPEG data chunk 0x{tag:X8} at offset {pos - 4}.");

      if (pos + 8 > length)
        throw new InvalidDataException($"Truncated SMJPEG packet header at offset {pos - 4}.");

      var pts = _ReadU32Be(container.Data, pos);
      var size = _ReadU32Be(container.Data, pos + 4);
      pos += 8;

      if (size > (uint)(length - pos))
        throw new InvalidDataException($"Truncated SMJPEG packet payload ({size} bytes) at offset {pos}.");

      var streamIndex = tag == TagVidD ? container._videoStreamIndex : container._audioStreamIndex;
      if (streamIndex < 0)
        throw new InvalidDataException("SMJPEG data chunk arrived for an undeclared stream.");

      yield return new(
        StreamIndex: streamIndex,
        Data: container.Data.Slice(pos, (int)size),
        PresentationTimestamp: pts,
        DecodeTimestamp: pts,
        IsKeyFrame: true);

      pos += (int)size;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(SmjpegContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    foreach (var pkt in ReadPackets(container))
      if (pkt.StreamIndex == streamIndex)
        yield return pkt;
  }

  public static VideoMetadata Metadata(SmjpegContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }

  private static SmjpegContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (span.Length < 20 || !span[..8].SequenceEqual(Magic))
      throw new InvalidDataException("Data does not begin with the 8-byte Loki SMJPEG signature.");

    var version = BinaryPrimitives.ReadUInt32BigEndian(span[8..]);
    if (version != 0)
      throw new NotSupportedException($"Unsupported SMJPEG header version {version}.");

    var durationMs = BinaryPrimitives.ReadUInt32BigEndian(span[12..]);
    var pos = 16;
    var streams = new List<MediaStreamInfo>();
    var streamMeta = new List<MediaStreamMetadata>();
    var textEntries = new List<TextMetadataEntry>();
    var videoIdx = -1;
    var audioIdx = -1;

    while (pos + 4 <= span.Length) {
      var htype = BinaryPrimitives.ReadUInt32LittleEndian(span[pos..]);
      pos += 4;

      if (htype == TagHend) {
        if (streams.Count == 0)
          throw new InvalidDataException("SMJPEG header declares no streams before HEND.");

        var meta = new VideoMetadata {
          Duration = durationMs > 0 ? TimeSpan.FromMilliseconds(durationMs) : null,
          TextEntries = textEntries,
          Streams = streamMeta,
        };
        return new(data, [.. streams], meta, videoIdx, audioIdx, pos);
      }

      if (pos + 4 > span.Length)
        throw new InvalidDataException("Truncated SMJPEG header chunk length.");

      var hlen = BinaryPrimitives.ReadUInt32BigEndian(span[pos..]);
      pos += 4;
      if (hlen > (uint)(span.Length - pos))
        throw new InvalidDataException($"Truncated SMJPEG header chunk ({hlen} bytes).");

      var body = span.Slice(pos, (int)hlen);
      pos += (int)hlen;

      switch (htype) {
        case TagTxt:
          textEntries.Add(new("comment", Encoding.ASCII.GetString(body)));
          break;

        case TagVid: {
          if (videoIdx >= 0)
            throw new InvalidDataException("SMJPEG declares multiple video streams.");
          if (body.Length < 12)
            throw new InvalidDataException("Truncated SMJPEG _VID header.");

          var nbFrames = BinaryPrimitives.ReadUInt32BigEndian(body[0..4]);
          var width = BinaryPrimitives.ReadUInt16BigEndian(body[4..6]);
          var height = BinaryPrimitives.ReadUInt16BigEndian(body[6..8]);
          var rawTag = BinaryPrimitives.ReadUInt32LittleEndian(body[8..12]);
          var codec = rawTag == TagJfif ? CodecTag.FromCharacters("MJPG") : new CodecTag(rawTag);

          videoIdx = streams.Count;
          streams.Add(new() {
            Index = videoIdx,
            Kind = MediaStreamKind.Video,
            Codec = codec,
            Width = width,
            Height = height,
            TimeBase = new Rational(1, 1000),
            DeclaredFrameCount = nbFrames > 0 ? nbFrames : null,
          });
          streamMeta.Add(new(videoIdx, MediaStreamKind.Video, codec));
          break;
        }

        case TagSnd: {
          if (audioIdx >= 0)
            throw new InvalidDataException("SMJPEG declares multiple audio streams.");
          if (body.Length < 8)
            throw new InvalidDataException("Truncated SMJPEG _SND header.");

          var sampleRate = BinaryPrimitives.ReadUInt16BigEndian(body[0..2]);
          var bits = body[2];
          var channels = body[3];
          var rawTag = BinaryPrimitives.ReadUInt32LittleEndian(body[4..8]);
          var codec = new CodecTag(rawTag);

          audioIdx = streams.Count;
          streams.Add(new() {
            Index = audioIdx,
            Kind = MediaStreamKind.Audio,
            Codec = codec,
            SampleRate = sampleRate,
            BitsPerSample = bits,
            Channels = channels,
            TimeBase = new Rational(1, 1000),
          });
          streamMeta.Add(new(audioIdx, MediaStreamKind.Audio, codec));
          break;
        }

        default:
          throw new InvalidDataException($"Unknown SMJPEG header chunk 0x{htype:X8}.");
      }
    }

    throw new InvalidDataException("SMJPEG header ended without a HEND marker.");
  }

  private static uint _ReadU32Le(ReadOnlyMemory<byte> data, int offset)
    => BinaryPrimitives.ReadUInt32LittleEndian(data.Span[offset..]);

  private static uint _ReadU32Be(ReadOnlyMemory<byte> data, int offset)
    => BinaryPrimitives.ReadUInt32BigEndian(data.Span[offset..]);
}
