using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Defcon5;

/// <summary>Defcon 5 VID outer frame-record container. Palette, sound and picture remain compound
/// until their internal boundaries are independently established.</summary>
[FormatMimeType("video/x-defcon5")]
[FormatDetectionPriority(1000)]
public sealed class Defcon5Container : IVideoContainerReader<Defcon5Container> {

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _recordsOffset;
  private readonly ushort[] _sizes;
  private readonly MediaStreamInfo _stream;

  private Defcon5Container(ReadOnlyMemory<byte> data, int prefixLength, ushort[] sizes, int width, int height) {
    this._data = data;
    this._recordsOffset = prefixLength + sizes.Length * 2;
    this._sizes = sizes;
    this._stream = new() {
      Index = 0,
      Kind = MediaStreamKind.Data,
      CodecId = "defcon5-frame",
      Width = width,
      Height = height,
      DeclaredFrameCount = sizes.Length,
      ContainerPrivateData = data[..prefixLength],
    };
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
    return [container._stream];
  }

  public static IEnumerable<CodedPacket> ReadPackets(Defcon5Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var position = container._recordsOffset;
    foreach (var size in container._sizes) {
      if (size > container._data.Length - position)
        throw new InvalidDataException("Defcon 5 VID frame record is truncated.");

      yield return new(0, container._data.Slice(position, size));
      position += size;
    }

    if (position != container._data.Length)
      throw new InvalidDataException("Defcon 5 VID has bytes beyond its frame table.");
  }

  internal static (int Length, int Count, int Width, int Height) ReadPrefix(ReadOnlySpan<byte> data) {
    const int fixedLength = 16;
    if (data.Length < fixedLength)
      throw new InvalidDataException("Defcon 5 VID header is truncated.");

    var count = BinaryPrimitives.ReadUInt16LittleEndian(data);
    var width = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]) * 8;
    var height = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]) * 8;
    var paletteStart = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
    var paletteCount = BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);

    if (count == 0 || width == 0 || height == 0)
      throw new InvalidDataException("Defcon 5 VID requires nonzero frame count and dimensions.");
    if (paletteStart > 256 || paletteCount > 256 - paletteStart)
      throw new InvalidDataException("Defcon 5 VID initial palette exceeds 256 entries.");

    var position = fixedLength + paletteCount * 3;
    if (position >= data.Length)
      throw new InvalidDataException("Defcon 5 VID palette or square-size count is truncated.");

    var sizes = data[position++];
    if (sizes > data.Length - position)
      throw new InvalidDataException("Defcon 5 VID square-size list is truncated.");

    foreach (var size in data.Slice(position, sizes))
      if (size == 0)
        throw new InvalidDataException("Defcon 5 VID contains a zero square size.");

    return (position + sizes, count, width, height);
  }

  private static Defcon5Container _Open(ReadOnlyMemory<byte> data) {
    var (prefixLength, count, width, height) = ReadPrefix(data.Span);
    if (count * 2 > data.Length - prefixLength)
      throw new InvalidDataException("Defcon 5 VID frame length table is truncated.");

    var minimumAudioBytes = 2 * BinaryPrimitives.ReadUInt16LittleEndian(data.Span[6..]);
    var sizes = new ushort[count];
    for (var i = 0; i < sizes.Length; ++i) {
      sizes[i] = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[(prefixLength + i * 2)..]);
      if (sizes[i] == 0 || sizes[i] < minimumAudioBytes)
        throw new InvalidDataException("Defcon 5 VID frame record cannot hold its declared channel chunks.");
    }

    return new(data, prefixLength, sizes, width, height);
  }
}
