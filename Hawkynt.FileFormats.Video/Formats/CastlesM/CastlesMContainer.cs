using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.CastlesM;

/// <summary>Demultiplexes Castles II greyscale film frames from a BYON PIZZA file.</summary>
/// <remarks>
/// The two header words and frame payload lengths are read little-endian as a working DOS/x86 profile;
/// the public description does not state byte order or whether the length includes its prefix.
/// </remarks>
[FormatMagicBytes([0x42, 0x59, 0x4f, 0x4e, 0x20, 0x50, 0x49, 0x5a, 0x5a, 0x41])]
[FormatMimeType("video/x-castles-m")]
public sealed class CastlesMContainer : IVideoContainerReader<CastlesMContainer> {

  private const int _HEADER_SIZE = 16;
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("BYON");
  internal const string CodecId = "byon-m";

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _width;
  private readonly int _height;

  private CastlesMContainer(ReadOnlyMemory<byte> data, int width, int height) {
    this._data = data;
    this._width = width;
    this._height = height;
  }

  public static string PrimaryExtension => ".m";
  public static string[] FileExtensions => [".m"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.StartsWith("BYON PIZZA"u8) ? true : null;

  public static CastlesMContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static CastlesMContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static CastlesMContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Castles II M file not found.", file.FullName);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  private static CastlesMContainer _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < _HEADER_SIZE || MatchesSignature(data.Span) != true)
      throw new InvalidDataException("A Castles II M file needs a complete BYON PIZZA header.");

    var height = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[10..]);
    var width = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[12..]);
    if (width == 0 || height == 0 || (width & 1) != 0 || (height & 1) != 0)
      throw new InvalidDataException($"Castles II M uses 2x2 tiles and needs positive even dimensions, not {width}x{height}.");

    return new(data, width, height);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(CastlesMContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = Tag,
      CodecId = CodecId,
      Width = container._width,
      Height = container._height,
      BitsPerPixel = 6,
      ContainerPrivateData = container._data.Slice(14, 2),
    }];
  }

  public static VideoMetadata Metadata(CastlesMContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, Tag)] };
  }

  public static IEnumerable<CodedPacket> ReadPackets(CastlesMContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = _HEADER_SIZE;
    while (at < data.Length) {
      if (data.Length - at < 2)
        throw new InvalidDataException($"Truncated Castles II M frame length at byte {at}.");

      var size = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[at..]);
      at += 2;
      if (size > data.Length - at)
        throw new InvalidDataException($"Truncated Castles II M frame payload at byte {at}.");

      var payload = data.Slice(at, size);
      yield return new(0, payload, IsKeyFrame: CastlesMTileCodec.IsIndependentFrame(payload.Span, container._width, container._height));
      at += size;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(CastlesMContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];
}
