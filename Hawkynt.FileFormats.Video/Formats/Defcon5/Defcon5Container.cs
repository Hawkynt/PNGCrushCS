using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Defcon5;

/// <summary>Demuxes Defcon 5 VID's indexed picture packets and opaque planar stereo sound.</summary>
/// <remarks>The layout is the one NihAV Game Tool 0.6.0 reads; see DEFCON5-VID.md for the
/// interpretation, the oracle runs and what remains unverified without real samples.</remarks>
[FormatMimeType("video/x-defcon5")]
[FormatDetectionPriority(999)]
public sealed class Defcon5Container : IVideoContainerReader<Defcon5Container> {

  internal const int FixedHeaderSize = 16;
  internal const int PaletteSize = 768;

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _recordsOffset;
  private readonly ushort[] _sizes;
  private readonly Prefix _prefix;
  private readonly MediaStreamInfo[] _streams;

  /// <summary>The fixed header fields that frame the records.</summary>
  /// <param name="Length">Bytes before the frame length table.</param>
  /// <param name="Count">Number of frame records.</param>
  /// <param name="Width">Picture width in pixels.</param>
  /// <param name="Height">Picture height in pixels.</param>
  /// <param name="AudioBytes">Bytes of both channel chunks together.</param>
  /// <param name="UpdateStart">First palette entry every record replaces.</param>
  /// <param name="UpdateCount">Number of palette entries every record replaces.</param>
  internal readonly record struct Prefix(int Length, int Count, int Width, int Height, int AudioBytes, int UpdateStart, int UpdateCount) {
    internal int UpdateBytes => this.UpdateCount * 3;
  }

  private Defcon5Container(ReadOnlyMemory<byte> data, Prefix prefix, ushort[] sizes) {
    this._data = data;
    this._prefix = prefix;
    this._recordsOffset = prefix.Length + sizes.Length * 2;
    this._sizes = sizes;
    var video = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      CodecId = "defcon5",
      Width = prefix.Width,
      Height = prefix.Height,
      BitsPerPixel = 8,
      DeclaredFrameCount = sizes.Length,
      CodecPrivateData = data[FixedHeaderSize..prefix.Length],
      ContainerPrivateData = data[..prefix.Length],
    };
    this._streams = prefix.AudioBytes == 0 ? [video] : [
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
    var prefix = container._prefix;
    var position = container._recordsOffset;
    for (var i = 0; i < container._sizes.Length; ++i) {
      var record = prefix.UpdateBytes + prefix.AudioBytes + container._sizes[i];
      if (record > container._data.Length - position)
        throw new InvalidDataException("Defcon 5 VID frame record is truncated.");

      if (prefix.AudioBytes != 0)
        yield return new(1, container._data.Slice(position + prefix.UpdateBytes, prefix.AudioBytes));

      // The packet names its palette range explicitly, so the codec does not need the file header.
      var video = new byte[4 + prefix.UpdateBytes + container._sizes[i]];
      BinaryPrimitives.WriteUInt16LittleEndian(video, (ushort)prefix.UpdateStart);
      BinaryPrimitives.WriteUInt16LittleEndian(video.AsSpan(2), (ushort)prefix.UpdateCount);
      container._data.Span.Slice(position, prefix.UpdateBytes).CopyTo(video.AsSpan(4));
      container._data.Span.Slice(position + prefix.UpdateBytes + prefix.AudioBytes, container._sizes[i]).CopyTo(video.AsSpan(4 + prefix.UpdateBytes));
      // Every picture is painted from scratch; only a partial palette update ties it to earlier records.
      yield return new(0, video, IsKeyFrame: i == 0 || prefix.UpdateCount == 256);
      position += record;
    }

    if (position != container._data.Length)
      throw new InvalidDataException("Defcon 5 VID has bytes beyond its frame table.");
  }

  internal static Prefix ReadPrefix(ReadOnlySpan<byte> data) {
    if (data.Length < FixedHeaderSize + PaletteSize + 1)
      throw new InvalidDataException("Defcon 5 VID header is truncated.");

    var count = BinaryPrimitives.ReadUInt16LittleEndian(data);
    var width = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]) * 8;
    var height = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]) * 8;
    var audioBytes = 2 * BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
    var start = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
    var colours = BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);
    if (count == 0 || width == 0 || height == 0)
      throw new InvalidDataException("Defcon 5 VID requires nonzero frame count and dimensions.");
    if (start > 256 || colours > 256 - start)
      throw new InvalidDataException("Defcon 5 VID palette update range exceeds 256 entries.");

    var position = FixedHeaderSize + PaletteSize;
    foreach (var component in data[FixedHeaderSize..position])
      if (component > 63)
        throw new InvalidDataException("Defcon 5 VID palette contains a component outside VGA's six-bit range.");

    var sizes = data[position++];
    if (sizes == 0 || sizes > data.Length - position)
      throw new InvalidDataException("Defcon 5 VID square-size list is missing or truncated.");

    foreach (var size in data.Slice(position, sizes))
      if (size == 0)
        throw new InvalidDataException("Defcon 5 VID contains a zero square size.");

    return new(position + sizes, count, width, height, audioBytes, start, colours);
  }

  private static Defcon5Container _Open(ReadOnlyMemory<byte> data) {
    var prefix = ReadPrefix(data.Span);
    if (prefix.Count * 2 > data.Length - prefix.Length)
      throw new InvalidDataException("Defcon 5 VID frame length table is truncated.");

    var sizes = new ushort[prefix.Count];
    for (var i = 0; i < sizes.Length; ++i) {
      sizes[i] = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[(prefix.Length + i * 2)..]);
      if (sizes[i] == 0)
        throw new InvalidDataException("Defcon 5 VID frame record has no picture.");
    }

    return new(data, prefix, sizes);
  }
}
