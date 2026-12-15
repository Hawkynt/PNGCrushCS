using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Defcon5;

/// <summary>Demuxes Defcon 5 VID's indexed picture packets and opaque planar stereo sound.</summary>
/// <remarks>The published frame layout has not yet been confirmed against real samples or NihAV.
/// See DEFCON5-VID.md for the supported interpretation and remaining uncertainties.</remarks>
[FormatMimeType("video/x-defcon5")]
[FormatDetectionPriority(999)]
public sealed class Defcon5Container : IVideoContainerReader<Defcon5Container> {

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _recordsOffset;
  private readonly ushort[] _sizes;
  private readonly int _audioBytes;
  private readonly MediaStreamInfo[] _streams;

  private Defcon5Container(ReadOnlyMemory<byte> data, int prefixLength, ushort[] sizes, int width, int height, int audioBytes) {
    this._data = data;
    this._recordsOffset = prefixLength + sizes.Length * 2;
    this._sizes = sizes;
    this._audioBytes = audioBytes;
    var video = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      CodecId = "defcon5",
      Width = width,
      Height = height,
      BitsPerPixel = 8,
      DeclaredFrameCount = sizes.Length,
      CodecPrivateData = data[12..prefixLength],
      ContainerPrivateData = data[..prefixLength],
    };
    this._streams = audioBytes == 0 ? [video] : [
      video,
      new() { Index = 1, Kind = MediaStreamKind.Audio, CodecId = "defcon5-audio", Channels = 2 },
    ];
  }

  public static string PrimaryExtension => ".vid";
  public static string[] FileExtensions => [".vid"];

  // There is no magic value. Claiming arbitrary headers would interfere with other video formats.
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => null;

  public static Defcon5Container FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static Defcon5Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static Defcon5Container FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Defcon5Container container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(Defcon5Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var position = container._recordsOffset;
    for (var i = 0; i < container._sizes.Length; ++i) {
      var size = container._sizes[i];
      if (size > container._data.Length - position)
        throw new InvalidDataException("Defcon 5 VID frame record is truncated.");

      var record = container._data.Slice(position, size);
      var paletteLength = Defcon5Picture.ReadPaletteLength(record.Span);
      var audioLength = container._audioBytes;
      if (audioLength >= size - paletteLength)
        throw new InvalidDataException("Defcon 5 VID record cannot hold its channel chunks and picture.");

      ReadOnlyMemory<byte> video = record;
      if (audioLength != 0) {
        // The palette belongs to the video codec; the two channel chunks interrupt its bytes on disk.
        var payload = new byte[size - audioLength];
        record.Span[..paletteLength].CopyTo(payload);
        record.Span[(paletteLength + audioLength)..].CopyTo(payload.AsSpan(paletteLength));
        video = payload;
        yield return new(1, record.Slice(paletteLength, audioLength));
      }

      yield return new(0, video, IsKeyFrame: i == 0);
      position += size;
    }

    if (position != container._data.Length)
      throw new InvalidDataException("Defcon 5 VID has bytes beyond its frame table.");
  }

  internal static (int Length, int Count, int Width, int Height, int AudioBytes) ReadPrefix(ReadOnlySpan<byte> data) {
    const int fixedLength = 16;
    if (data.Length < fixedLength)
      throw new InvalidDataException("Defcon 5 VID header is truncated.");

    var count = BinaryPrimitives.ReadUInt16LittleEndian(data);
    var width = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]) * 8;
    var height = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]) * 8;
    var audioBytes = 2 * BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
    if (count == 0 || width == 0 || height == 0)
      throw new InvalidDataException("Defcon 5 VID requires nonzero frame count and dimensions.");

    var position = 12 + Defcon5Picture.ReadPaletteLength(data[12..]);
    if (position >= data.Length)
      throw new InvalidDataException("Defcon 5 VID square-size count is truncated.");

    var sizes = data[position++];
    if (sizes > data.Length - position)
      throw new InvalidDataException("Defcon 5 VID square-size list is truncated.");

    foreach (var size in data.Slice(position, sizes))
      if (size == 0)
        throw new InvalidDataException("Defcon 5 VID contains a zero square size.");

    return (position + sizes, count, width, height, audioBytes);
  }

  private static Defcon5Container _Open(ReadOnlyMemory<byte> data) {
    var (prefixLength, count, width, height, audioBytes) = ReadPrefix(data.Span);
    if (count * 2 > data.Length - prefixLength)
      throw new InvalidDataException("Defcon 5 VID frame length table is truncated.");

    var sizes = new ushort[count];
    for (var i = 0; i < sizes.Length; ++i) {
      sizes[i] = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[(prefixLength + i * 2)..]);
      if (sizes[i] < 5 + audioBytes)
        throw new InvalidDataException("Defcon 5 VID record cannot hold its palette header, channel chunks and picture.");
    }

    return new(data, prefixLength, sizes, width, height, audioBytes);
  }
}
