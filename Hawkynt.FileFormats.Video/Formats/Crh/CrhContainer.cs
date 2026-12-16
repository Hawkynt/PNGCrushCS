using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Crh;

/// <summary>Kalisto CRH game video, with interleaved DPCM and RGB555 component packets.</summary>
/// <remarks>The game determines the video geometry; the file header does not name it.
/// A caller may explicitly choose the height when automatic tile-map inference is insufficient.</remarks>
[FormatMimeType("video/x-crh")]
public sealed class CrhContainer : IVideoContainerReader<CrhContainer> {

  private const int _HEADER_SIZE = 54;
  private const int _FPS = 15;

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _rate;
  private readonly int _channels;
  private readonly int _frames;
  private readonly int _audioSize;
  private readonly int _height;

  private CrhContainer(ReadOnlyMemory<byte> data, int? height) {
    var header = data.Span;
    if (header.Length < _HEADER_SIZE || _U16(header, 0) != 1)
      throw new InvalidDataException("CRH requires a complete version-one header.");

    var rate = _U32(header, 2);
    this._channels = _U16(header, 16);
    this._frames = _U16(header, 50);
    if (rate == 0 || rate > int.MaxValue || this._channels is not (1 or 2)
        || _U16(header, 26) != 16 || _U16(header, 52) != _FPS)
      throw new InvalidDataException("CRH requires mono or stereo 16-bit audio and 15 fps.");

    this._rate = (int)rate;
    this._audioSize = (int)((long)rate * this._channels / _FPS + 2);
    if (this._audioSize < 2 * this._channels || (this._audioSize - this._channels) % this._channels != 0)
      throw new InvalidDataException("CRH audio block does not contain whole channel samples.");

    this._data = data;
    if (height is not null and not (200 or 240))
      throw new ArgumentOutOfRangeException(nameof(height), "CRH supports 200 or 240 lines.");

    if (height is { } selected) {
      this._height = selected;
      return;
    }

    if (this._frames == 0 || this._audioSize > data.Length - _HEADER_SIZE)
      throw new InvalidDataException("CRH variant is not declared; select 200 or 240 lines explicitly.");

    var first = ValidateFrame(header[(_HEADER_SIZE + this._audioSize)..]);
    this._height = first.Height != 0 ? first.Height
      : throw new InvalidDataException("CRH tile map does not uniquely identify the game; select its height explicitly.");
  }

  public static string PrimaryExtension => ".crh";
  public static string[] FileExtensions => [".crh"];

  /// <summary>CRH has no distinctive magic; recognition requires the extension.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 2 && _U16(header, 0) != 1 ? false : null;

  public static CrhContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray(), null);

  public static CrhContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data, null);
  }

  /// <summary>Opens a CRH file with game-specific geometry supplied by the caller.</summary>
  public static CrhContainer FromBytes(byte[] data, int height) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data, height);
  }

  public static CrhContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  private string _CodecId => this._height == 200 ? "crh-de" : "crh-nc";

  public static IReadOnlyList<MediaStreamInfo> Streams(CrhContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [
      new() {
        Index = 0, Kind = MediaStreamKind.Video, CodecId = container._CodecId,
        Width = 320, Height = container._height, BitsPerPixel = 15,
        TimeBase = new Rational(1, _FPS), FrameRate = new Rational(_FPS, 1),
        DeclaredFrameCount = container._frames,
        ContainerPrivateData = container._data.Slice(50, 4),
      },
      new() {
        Index = 1, Kind = MediaStreamKind.Audio, CodecId = "crh-dpcm",
        Channels = container._channels, SampleRate = container._rate, BitsPerSample = 16,
        TimeBase = new Rational(1, container._rate),
        ContainerPrivateData = container._data.Slice(2, 48),
      },
    ];
  }

  public static IEnumerable<CodedPacket> ReadPackets(CrhContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = _HEADER_SIZE;
    var samples = (container._audioSize - container._channels) / container._channels;
    for (var index = 0; index < container._frames; ++index) {
      if (container._audioSize > data.Length - at)
        throw new InvalidDataException("Truncated CRH audio block.");

      var videoAt = at + container._audioSize;
      var frame = ValidateFrame(data.Span[videoAt..]);
      if (frame.Height != 0 && frame.Height != container._height)
        throw new InvalidDataException("CRH video geometry changes between records.");

      var audioPts = (long)index * samples;
      yield return new(1, data.Slice(at, container._audioSize), audioPts, audioPts, samples, true);
      var video = data.Slice(videoAt, frame.Size);
      yield return new(0, video, index, index, 1, FileFormat.Codecs.CrhVideoDecoder.IsIntra(video.Span, container._height));
      at = videoAt + frame.Size;
    }

    if (at != data.Length)
      throw new InvalidDataException("Unexpected bytes after the declared CRH records.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(CrhContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  public static VideoMetadata Metadata(CrhContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [
      new(0, MediaStreamKind.Video, CodecTag.None),
      new(1, MediaStreamKind.Audio, CodecTag.None),
    ] };
  }

  internal static (int Size, int Height) ValidateFrame(ReadOnlySpan<byte> data) {
    if (data.Length < 20)
      throw new InvalidDataException("Truncated CRH video header.");

    var declared = _U32(data, 0);
    var tileAt = 16L + _U32(data, 4) + _U32(data, 8) + _U32(data, 12);
    if (tileAt > data.Length - 4)
      throw new InvalidDataException("CRH component sizes exceed the available frame data.");

    var tileSize = _U32(data, (int)tileAt);
    // The published layout does not specify whether either length includes its prefix.
    // The independent extents must agree and fit; never choose between two possible ends.
    var size = 0;
    var height = 0;
    var ambiguous = false;
    for (var framePrefix = 0; framePrefix <= 4; framePrefix += 4)
      for (var tilePrefix = 0; tilePrefix <= 4; tilePrefix += 4) {
        var end = (long)declared + framePrefix;
        var tileBytes = (long)tileSize - tilePrefix;
        if (tileBytes < 2 || end != tileAt + 4 + tileBytes || end > data.Length)
          continue;

        var tile = data.Slice((int)tileAt + 4, (int)tileBytes);
        var candidateHeight = tile[0] == 0x28 && tile[1] == 0x28
          ? tileBytes switch { 362 => 200, 434 => 240, _ => 0 }
          : 0;
        if (size != 0 && size != end) {
          if (height != 0 && candidateHeight == 0)
            continue;
          if (height == 0 && candidateHeight != 0)
            ambiguous = false;
          else
            ambiguous = true;
        }

        size = (int)end;
        height = candidateHeight;
      }

    if (size == 0)
      throw new InvalidDataException("Truncated or inconsistent CRH video frame extent.");

    if (ambiguous)
      throw new InvalidDataException("Ambiguous CRH video frame extent.");

    return (size, height);
  }

  private static ushort _U16(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);

  private static uint _U32(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
}
