using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Imv;

/// <summary>Demultiplexes the sector-linked ICOM video format used by Sherlock Holmes: Consulting Detective.</summary>
/// <remarks>
/// The documented VIS profile carries unsigned eight-bit mono PCM and opaque indexed-video packets.
/// See IMV-SPEC.md for the measured layout, provenance and unsupported picture coding and writing.
/// </remarks>
[FormatMimeType("video/x-imv")]
public sealed class ImvContainer : IVideoContainerReader<ImvContainer> {

  private const int _SECTOR_SIZE = 2048;
  private const int _SEGMENT_HEADER = 40;
  private const int _VIDEO_HEADER_END = 68;
  private const int _BLOCK_HEADER = 10;
  private const int _FRAME_HEADER = 16;
  private const int _AUDIO_SAMPLES = 1470;
  private static readonly CodecTag _VideoCodec = CodecTag.FromCharacters("IMV ");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _width;
  private readonly int _height;
  private readonly uint _frameCount;
  private readonly ReadOnlyMemory<byte> _extraHeader;

  private ImvContainer(ReadOnlyMemory<byte> data, int width, int height, uint frameCount, ReadOnlyMemory<byte> extraHeader) {
    this._data = data;
    this._width = width;
    this._height = height;
    this._frameCount = frameCount;
    this._extraHeader = extraHeader;
  }

  /// <summary>The native filename extension.</summary>
  public static string PrimaryExtension => ".imv";

  /// <summary>All extensions claimed by the reader.</summary>
  public static string[] FileExtensions => [".imv"];

  /// <summary>Checks both fixed headers, including the previous-block sizes and types.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 50
       && _U32(header, 0) == 40 && _U32(header, 4) == 0 && _U16(header, 8) == 2
       && _U32(header, 40) == 28 && _U32(header, 44) == 40 && _U16(header, 48) == 1
      ? true : null;

  /// <summary>Opens a copy of the supplied span.</summary>
  public static ImvContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  /// <summary>Opens the caller's array without copying its payload.</summary>
  public static ImvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  /// <summary>Opens an IMV file.</summary>
  public static ImvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Describes the video and unsigned PCM streams without enumerating their packets.</summary>
  public static IReadOnlyList<MediaStreamInfo> Streams(ImvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [
      new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = _VideoCodec,
        CodecId = "imv",
        Width = container._width,
        Height = container._height,
        BitsPerPixel = 8,
        TimeBase = new(1, 15),
        FrameRate = new(15, 1),
        DeclaredFrameCount = container._frameCount,
        ContainerPrivateData = container._extraHeader,
      },
      new() {
        Index = 1,
        Kind = MediaStreamKind.Audio,
        Codec = new(1),
        TimeBase = new(1, 22050),
        SampleRate = 22050,
        Channels = 1,
        BitsPerSample = 8,
      },
    ];
  }

  /// <summary>Walks sector-linked blocks in storage order, preserving opaque picture and palette bytes.</summary>
  /// <exception cref="InvalidDataException">A block or segment is truncated or its link is invalid.</exception>
  public static IEnumerable<CodedPacket> ReadPackets(ImvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    long frame = 0, sample = 0;
    var segment = 0;

    while (true) {
      if (segment > data.Length - _SEGMENT_HEADER)
        throw new InvalidDataException("The IMV segment header is truncated.");

      var header = data.Span.Slice(segment, _SEGMENT_HEADER);
      if (_U32(header, 0) != _SEGMENT_HEADER || _U32(header, 4) != 0 || _U16(header, 8) != 2)
        throw new InvalidDataException($"Invalid IMV segment header at byte {segment}.");

      var next = _U16(header, 10) * _SECTOR_SIZE;
      if (next != 0 && next <= segment)
        throw new InvalidDataException($"IMV segment at byte {segment} has a non-forward link.");

      var end = next == 0 ? data.Length : Math.Min(next, data.Length);
      var at = segment + _SEGMENT_HEADER;
      uint previous = _SEGMENT_HEADER;
      while (at < end) {
        if (end - at < 4)
          throw new InvalidDataException($"Truncated IMV block length at byte {at}.");

        var size = _U32(data.Span, at);
        if (size == 0)
          break; // end of the chain; resume at the next sector, not inside the padding

        if (size < _BLOCK_HEADER || size > (uint)(end - at))
          throw new InvalidDataException($"Invalid or truncated IMV block at byte {at}: length {size}.");

        var block = data.Slice(at, (int)size);
        if (_U32(block.Span, 4) != previous)
          throw new InvalidDataException($"Invalid IMV previous-block length at byte {at}.");

        var type = _U16(block.Span, 8);
        switch (type) {
          case 1 when at == 40:
          case 0x200 when at == _VIDEO_HEADER_END && size == 24:
            break; // retained in the stream description, not timed media

          case 0x40:
            if (size < 14)
              throw new InvalidDataException($"Truncated IMV palette at byte {at}.");
            yield return new(0, block[10..], frame, frame, 0, ContainerPrivateData: block.Slice(8, 2));
            break;

          case 4:
          case 8:
          case 0x20:
            if (size < _FRAME_HEADER + _AUDIO_SAMPLES)
              throw new InvalidDataException($"Truncated IMV frame at byte {at}.");
            if (_U16(block.Span, 14) != 1488)
              throw new NotSupportedException($"IMV frame at byte {at} uses an unverified audio subheader.");

            yield return new(1, block.Slice(_FRAME_HEADER, _AUDIO_SAMPLES), sample, sample, _AUDIO_SAMPLES, true);
            yield return new(0, block[(_FRAME_HEADER + _AUDIO_SAMPLES)..], frame, frame, 1, type != 4,
              ContainerPrivateData: block.Slice(8, 8));
            sample += _AUDIO_SAMPLES;
            ++frame;
            break;

          default:
            throw new NotSupportedException($"IMV block type 0x{type:X} at byte {at} is not supported.");
        }

        previous = size;
        at += (int)size;
      }

      if (next == 0) {
        if (data.Length % _SECTOR_SIZE != 0)
          throw new InvalidDataException("The final IMV sector is truncated.");
        yield break;
      }

      segment = next;
    }
  }

  /// <summary>Walks only packets belonging to the requested stream.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(ImvContainer container, int streamIndex) {
    if (streamIndex is not (0 or 1))
      yield break;
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  /// <summary>Returns the two stream identities.</summary>
  public static VideoMetadata Metadata(ImvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, _VideoCodec), new(1, MediaStreamKind.Audio, new(1))] };
  }

  private static ImvContainer _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < _VIDEO_HEADER_END || MatchesSignature(data.Span) != true)
      throw new InvalidDataException("The IMV file lacks its two fixed headers.");

    var header = data.Span;
    var width = _U16(header, 56);
    var height = _U16(header, 58);
    if (width == 0 || height == 0)
      throw new InvalidDataException("The IMV picture has zero width or height.");

    if (_U16(header, 60) != 15 || _U16(header, 62) != 22050)
      throw new NotSupportedException("Only the measured IMV 15 fps, 22050 Hz audio layout is supported.");

    var extra = data.Length >= 92 && _U32(header, 68) == 24 && _U16(header, 76) == 0x200
      ? data.Slice(68, 24)
      : ReadOnlyMemory<byte>.Empty;
    return new(data, width, height, _U32(header, 52), extra);
  }

  private static uint _U32(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

  private static ushort _U16(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
}
