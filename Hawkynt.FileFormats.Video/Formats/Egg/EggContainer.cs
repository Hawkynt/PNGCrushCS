using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Egg;

/// <summary>Reads the fixed-sector Independence Day EGG movie from the Sega Saturn as opaque coded frames.</summary>
/// <remarks>The PC YQS variant and picture decoding require separate format evidence.</remarks>
[FormatMimeType("video/x-egg")]
public sealed class EggContainer : IVideoContainerReader<EggContainer> {

  private const int _HEADER_SIZE = 2048;
  private const int _FRAME_SIZE = 20480;
  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("egg ");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly uint _frameCount;

  private EggContainer(ReadOnlyMemory<byte> data, uint frameCount) {
    this._data = data;
    this._frameCount = frameCount;
  }

  public static string PrimaryExtension => ".egg";
  public static string[] FileExtensions => [".egg"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 8 && header[..4].SequenceEqual("EGG\0"u8)
      && BinaryPrimitives.ReadUInt32BigEndian(header[4..]) == 0x350;

  public static EggContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static EggContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static EggContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return _Open(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(EggContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _CODEC,
      CodecId = "egg",
      DeclaredFrameCount = container._frameCount,
    }];
  }

  public static IEnumerable<CodedPacket> ReadPackets(EggContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    var at = _HEADER_SIZE;
    for (uint frame = 0; frame < container._frameCount; ++frame) {
      if (at > container._data.Length - _FRAME_SIZE)
        throw new InvalidDataException($"EGG frame {frame} is truncated at byte {at}.");

      yield return new(0, container._data.Slice(at, _FRAME_SIZE));
      at += _FRAME_SIZE;
    }

    if (at != container._data.Length)
      throw new InvalidDataException("EGG contains trailing bytes beyond the declared frame count.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(EggContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(EggContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, _CODEC)] };
  }

  private static EggContainer _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < _HEADER_SIZE)
      throw new InvalidDataException("EGG requires a complete 2048-byte file header.");

    if (MatchesSignature(data.Span) != true)
      throw new NotSupportedException("Expected Independence Day EGG variant 0x350.");

    return new(data, BinaryPrimitives.ReadUInt32BigEndian(data.Span[8..]));
  }
}
