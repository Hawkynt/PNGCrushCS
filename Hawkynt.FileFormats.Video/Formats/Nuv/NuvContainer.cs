using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace FileFormat.Nuv;

/// <summary>Demultiplexes NuppelVideo and MythTV RTJPEG recordings.</summary>
/// <remarks>Header and record layout adapted from FFmpeg libavformat/nuv.c, copyright 2006
/// Reimar Doeffinger, LGPL-2.1-or-later; see the notice beside the RTJPEG codec.</remarks>
[FormatDetectionPriority(56)]
[FormatMimeType("video/x-nuv")]
public sealed class NuvContainer : IVideoContainerReader<NuvContainer> {
  internal const int HeaderSize = 72;
  private readonly MediaStreamInfo[] _streams;
  private readonly int _firstQuantizerOffset;
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".nuv";
  public static string[] FileExtensions => [".nuv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.StartsWith("NuppelVideo\0"u8) || header.StartsWith("MythTVVideo\0"u8) ? true : null;

  public static NuvContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static NuvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static NuvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  private NuvContainer(ReadOnlyMemory<byte> data) {
    this.Data = data;
    var span = data.Span;
    if (span.Length < HeaderSize || MatchesSignature(span) != true)
      throw new InvalidDataException("Invalid NuppelVideo file header.");
    var myth = span.StartsWith("MythTVVideo\0"u8);
    var (width, height) = NuvVideoDecoder.Geometry(_Int(span, 20), _Int(span, 24));
    var count = _Int(span, 56);
    if (count == 0)
      throw new NotSupportedException("NUV file does not declare a video stream.");
    var audioCount = _Int(span, 60);
    var fps = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(span[48..]));
    if (!double.IsFinite(fps) || fps < 0 || fps > 10000)
      throw new InvalidDataException("Invalid NUV frame rate.");
    var tag = NuvVideoDecoder.Tag;
    var audioTag = CodecTag.FromCharacters("RAWA");
    var sampleRate = 44100;
    var channels = 2;
    var bits = 16;
    ReadOnlyMemory<byte> quant = default;
    this._firstQuantizerOffset = -1;
    var pos = HeaderSize;
    while (pos < data.Length) {
      var size = _RecordSize(data, pos);
      var type = span[pos];
      if (type is (byte)'V' or (byte)'A')
        break;
      if (type == (byte)'D' && span[pos + 1] == (byte)'R' && quant.IsEmpty) {
        if (size < 512)
          throw new InvalidDataException("NUV quantizer record is truncated.");
        quant = data.Slice(pos + 12, size);
        this._firstQuantizerOffset = pos;
      } else if (myth && type == (byte)'X' && size == 512) {
        var ext = span[(pos + 12)..];
        var videoTag = new CodecTag(BinaryPrimitives.ReadUInt32LittleEndian(ext[4..]));
        if (!videoTag.EqualsIgnoringCase(NuvVideoDecoder.MythTag))
          throw new NotSupportedException($"MythTV video codec {videoTag} is not RTJPEG.");
        tag = videoTag;
        audioTag = new(BinaryPrimitives.ReadUInt32LittleEndian(ext[8..]));
        sampleRate = _Int(ext, 12);
        bits = _Int(ext, 16);
        channels = _Int(ext, 20);
      }
      pos += 12 + size;
    }

    var rate = fps > 0 ? new Rational((long)Math.Round(fps * 60000), 60000) : Rational.Unknown;
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = tag, CodecId = "nuv",
      Width = width, Height = height, BitsPerPixel = 12,
      TimeBase = new(1, 1000), FrameRate = rate, DeclaredFrameCount = count > 0 ? count : null,
      CodecPrivateData = quant,
    };
    if (audioCount == 0) {
      this._streams = [video];
      return;
    }
    if (sampleRate <= 0 || channels <= 0 || bits <= 0)
      throw new InvalidDataException("Invalid MythTV audio parameters.");
    this._streams = [video, new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = audioTag,
      CodecId = audioTag.EqualsIgnoringCase(CodecTag.FromCharacters("RAWA")) && bits == 16 ? "A_PCM/INT/LIT"
        : audioTag.EqualsIgnoringCase(CodecTag.FromCharacters("LAME")) ? "A_MPEG/L3" : null,
      SampleRate = sampleRate, Channels = channels, BitsPerSample = bits,
      TimeBase = new(1, 1000), DeclaredFrameCount = audioCount > 0 ? audioCount : null,
    }];
  }

  private static int _Int(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);

  private static int _RecordSize(ReadOnlyMemory<byte> data, int offset) {
    if (data.Length - offset < 12)
      throw new InvalidDataException("Truncated NUV record header.");
    var span = data.Span[offset..];
    if (span[0] == (byte)'R')
      return 0;
    var size = NuvVideoDecoder.PayloadLength(span);
    if (size > span.Length - 12)
      throw new InvalidDataException("Truncated NUV record payload.");
    return size;
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(NuvContainer container) => container._streams;

  public static IEnumerable<CodedPacket> ReadPackets(NuvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container.Data;
    var quantizerChanged = false;
    for (var pos = HeaderSize; pos < data.Length;) {
      var size = _RecordSize(data, pos);
      var record = data.Slice(pos, size + 12);
      var type = record.Span[0];
      var subtype = record.Span[1];
      var time = BinaryPrimitives.ReadUInt32LittleEndian(record.Span[4..]);
      if (type == (byte)'V' || (type == (byte)'D' && subtype == (byte)'R' && pos != container._firstQuantizerOffset)) {
        // A later quantizer record is decoder state, not part of the stream description.
        // Do not advertise a cold restart point that would omit that state.
        if (type == (byte)'D')
          quantizerChanged = true;
        var key = !quantizerChanged && type == (byte)'V' && subtype != (byte)'L'
          && (subtype is not ((byte)'1' or (byte)'2') || record.Span[2] == 0);
        yield return new(0, record, time, time, IsKeyFrame: key);
      } else if (type == (byte)'A' && container._streams.Length > 1)
        yield return new(1, record[12..], time, time, IsKeyFrame: true, ContainerPrivateData: record[..12]);
      pos += 12 + size;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(NuvContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  public static VideoMetadata Metadata(NuvContainer container) {
    var streams = new MediaStreamMetadata[container._streams.Length];
    for (var i = 0; i < streams.Length; ++i) {
      var stream = container._streams[i];
      streams[i] = new(stream.Index, stream.Kind, stream.Codec);
    }
    return new() { Streams = streams };
  }
}
