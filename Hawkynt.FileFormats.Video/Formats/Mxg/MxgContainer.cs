using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Mxg;

/// <summary>A Mobotix MxPEG clip, carrying full and sparse JPEG frames and G.711 A-law audio.</summary>
/// <remarks>Packet data remains opaque to the container; decoding sparse tiles is the codec's job.</remarks>
[FormatMimeType("video/x-mxpeg")]
public sealed class MxgContainer : IVideoContainerReader<MxgContainer> {

  private readonly ReadOnlyMemory<byte> _data;
  private static readonly Rational _timeBase = new(1, 1000000);

  private MxgContainer(ReadOnlyMemory<byte> data) {
    if (!MatchesSignature(data.Span).GetValueOrDefault())
      throw new InvalidDataException("No Mobotix MXF frame header found in the MXG clip.");

    this._data = data;
  }

  public static string PrimaryExtension => ".mxg";
  public static string[] FileExtensions => [".mxg"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    var inFrame = false;
    var at = 0;
    while (_NextMarker(header, ref at, out var marker)) {
      if (marker.Code == 0xd8)
        inFrame = true;
      else if (marker.Code is 0xd9 or 0)
        inFrame = false;
      else if (inFrame && _IsMxf(header, marker))
        return true;
    }

    return false;
  }

  public static MxgContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static MxgContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(MxgContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data.Span;
    var width = 0;
    var height = 0;
    var at = 0;
    var inFrame = false;
    while (_NextMarker(data, ref at, out var marker)) {
      if (marker.Code == 0xd8)
        inFrame = true;
      else if (marker.Code is 0xd9 or 0)
        inFrame = false;
      else if (inFrame && _IsSof(marker.Code) && marker.Length >= 6) {
        height = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(marker.Payload + 1, 2));
        width = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(marker.Payload + 3, 2));
        if (width > 0 && height > 0)
          break;
      }
    }

    return [
      new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MXPG"),
        CodecId = "mxpeg", Width = width, Height = height, TimeBase = _timeBase },
      new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("alaw"),
        CodecId = "pcm_alaw", SampleRate = 8000, Channels = 1, BitsPerSample = 8, TimeBase = _timeBase },
    ];
  }

  public static VideoMetadata Metadata(MxgContainer container) {
    var streams = Streams(container);
    return new() { Streams = [
      new(0, MediaStreamKind.Video, streams[0].Codec),
      new(1, MediaStreamKind.Audio, streams[1].Codec),
    ] };
  }

  public static IEnumerable<CodedPacket> ReadPackets(MxgContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return _Packets(container._data);
  }

  private static IEnumerable<CodedPacket> _Packets(ReadOnlyMemory<byte> data) {
    var at = 0;
    var start = -1;
    long? timestamp = null;
    var mask = false;
    var quantization = false;
    var huffman = false;
    var geometry = false;
    var scan = false;
    while (_NextMarker(data.Span, ref at, out var marker)) {
      switch (marker.Code) {
        case 0xd8:
          start = marker.Start;
          timestamp = null;
          mask = quantization = huffman = geometry = scan = false;
          break;
        case 0:
          start = -1;
          break;
        case 0xd9:
          if (start >= 0)
            yield return new(0, data.Slice(start, at - start), timestamp, timestamp,
              IsKeyFrame: !mask && quantization && huffman && geometry && scan);
          start = -1;
          break;
        case 0xed when marker.Length >= 14:
          var audioTimestamp = BinaryPrimitives.ReadInt64LittleEndian(data.Span.Slice(marker.Payload + 4, 8));
          var duration = BinaryPrimitives.ReadUInt32LittleEndian(data.Span.Slice(marker.Payload, 4));
          yield return new(1, data.Slice(marker.Payload + 12, marker.Length - 12),
            audioTimestamp, audioTimestamp, duration, IsKeyFrame: true);
          break;
        case 0xfe when start >= 0:
          if (_IsMxf(data.Span, marker))
            timestamp = BinaryPrimitives.ReadInt64LittleEndian(data.Span.Slice(marker.Payload + 8, 8));
          else if (marker.Length >= 4 && data.Span.Slice(marker.Payload, 4).SequenceEqual("MXM\0"u8))
            mask = true;
          break;
        case 0xdb when start >= 0:
          quantization = true;
          break;
        case 0xc4 when start >= 0:
          huffman = true;
          break;
        case 0xda when start >= 0:
          scan = true;
          break;
        default:
          if (start >= 0 && _IsSof(marker.Code))
            geometry = true;
          break;
      }
    }
  }

  private static bool _IsMxf(ReadOnlySpan<byte> data, Marker marker)
    => marker.Code == 0xfe && marker.Length >= 16
      && data.Slice(marker.Payload, 4).SequenceEqual("MXF\0"u8);

  private static bool _IsSof(byte code) => code is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc);

  private readonly record struct Marker(byte Code, int Start, int Payload = 0, int Length = 0);

  // The marker walk is shared by the probe, stream description and packet enumerator.
  // Length-delimited payloads may contain any byte, including SOI and EOI.
  private static bool _NextMarker(ReadOnlySpan<byte> data, ref int at, out Marker marker) {
    while (at < data.Length) {
      var relative = data[at..].IndexOf((byte)0xff);
      if (relative < 0)
        break;

      at += relative;
      while (at + 1 < data.Length && data[at + 1] == 0xff)
        ++at;
      if (at + 1 >= data.Length)
        break;

      var start = at;
      var code = data[at + 1];
      at += 2;
      if (code is 0 or 1 or >= 0xd0 and <= 0xd7)
        continue;

      if (code is >= 0xc0 and <= 0xcf or >= 0xda and <= 0xfe) {
        if (data.Length - at < 2)
          break;

        var length = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(at, 2));
        if (length < 2 || length > data.Length - at) {
          marker = new(0, start);
          return true;
        }

        marker = new(code, start, at + 2, length - 2);
        at += length;
        return true;
      }

      marker = new(code, start);
      return true;
    }

    marker = default;
    return false;
  }

}
