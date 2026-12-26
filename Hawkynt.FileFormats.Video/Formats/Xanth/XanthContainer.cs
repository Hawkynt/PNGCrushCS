using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Xanth;

/// <summary>Indexed Legend VGA PIC picture records; compressed pictures are left opaque.</summary>
/// <remarks>See xanth-pic-format.md for the derived layout and the limits of cutscene identification.</remarks>
[FormatMimeType("video/x-xanth-pic")]
[FormatDetectionPriority(1000)]
public sealed class XanthContainer : IVideoContainerReader<XanthContainer> {

  internal const int IndexEntrySize = 12;
  internal const int AttributeSize = 8;
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("XANT");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _indexEnd;
  private readonly int _terminatorSize;
  private readonly int _width;
  private readonly int _height;

  private XanthContainer(ReadOnlyMemory<byte> data, int indexEnd, int terminatorSize, int width, int height) {
    this._data = data;
    this._indexEnd = indexEnd;
    this._terminatorSize = terminatorSize;
    this._width = width;
    this._height = height;
  }

  public static string PrimaryExtension => ".pic";
  public static string[] FileExtensions => [".pic"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < IndexEntrySize)
      return null;

    var end = BinaryPrimitives.ReadUInt32LittleEndian(header);
    if (end < IndexEntrySize || end % IndexEntrySize is not (0 or 4) || end > int.MaxValue)
      return false;
    if (end > header.Length)
      return null;

    if (!_TryIndex(header, (int)end, out var entriesEnd, out _, out _))
      return false;

    var start = (long)end + PrefixSize(header.Slice(4, AttributeSize));
    if (entriesEnd > IndexEntrySize && start + 3 > BinaryPrimitives.ReadUInt32LittleEndian(header[IndexEntrySize..]))
      return false;
    if (start + 3 > header.Length)
      return null;

    return HasDclHeader(header[(int)start..]);
  }

  /// <summary>Probes a seekable file's index and first DCL header using fixed-size scratch storage.</summary>
  /// <remarks>The stream's position is restored, including on an unsuccessful probe.</remarks>
  public static bool MatchesFile(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!stream.CanRead || !stream.CanSeek)
      return false;

    var saved = stream.Position;
    try {
      stream.Position = 0;
      Span<byte> entry = stackalloc byte[IndexEntrySize];
      if (stream.ReadAtLeast(entry, IndexEntrySize, throwOnEndOfStream: false) != IndexEntrySize)
        return false;

      var end = BinaryPrimitives.ReadUInt32LittleEndian(entry);
      if (end < IndexEntrySize || end % IndexEntrySize is not (0 or 4) || end > int.MaxValue || end > stream.Length)
        return false;

      var start = (long)end + PrefixSize(entry[4..]);
      if (start + 3 > stream.Length)
        return false;

      long previousEnd = end;
      for (var offset = 0L; offset < end;) {
        if (offset != 0) {
          var count = (int)Math.Min(IndexEntrySize, end - offset);
          if (stream.ReadAtLeast(entry[..count], count, throwOnEndOfStream: false) != count)
            return false;
          if (offset + count == end && IsIndexTerminator(entry[..count]))
            break;
          if (count != IndexEntrySize)
            return false;
        }

        var record = BinaryPrimitives.ReadUInt32LittleEndian(entry);
        var attributes = entry[4..];
        if (record < previousEnd || record > int.MaxValue || PictureWidth(attributes) == 0 || PictureHeight(attributes) == 0)
          return false;

        previousEnd = (long)record + PrefixSize(attributes) + 3;
        offset += IndexEntrySize;
      }

      stream.Position = start;
      return stream.ReadAtLeast(entry[..3], 3, throwOnEndOfStream: false) == 3 && HasDclHeader(entry[..3]);
    } finally {
      stream.Position = saved;
    }
  }

  public static XanthContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static XanthContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < IndexEntrySize)
      throw new InvalidDataException("Xanth PIC has no complete index entry.");

    var indexEnd = BinaryPrimitives.ReadUInt32LittleEndian(data);
    if (indexEnd < IndexEntrySize || indexEnd % IndexEntrySize is not (0 or 4) || indexEnd > data.Length
        || !_TryIndex(data, (int)indexEnd, out var entriesEnd, out var width, out var height))
      throw new InvalidDataException("Xanth PIC has an invalid picture index.");

    return new(data, entriesEnd, (int)indexEnd - entriesEnd, width, height);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(XanthContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = Tag,
      CodecId = "xanth",
      Width = container._width,
      Height = container._height,
      DeclaredFrameCount = container._indexEnd / IndexEntrySize,
      BitsPerPixel = 8,
      ContainerPrivateData = container._data.Slice(container._indexEnd, container._terminatorSize),
    }];
  }

  /// <summary>Number of indexed picture records, not necessarily independently displayable frames.</summary>
  public int PictureCount => this._indexEnd / IndexEntrySize;

  /// <summary>Reads one indexed record without walking or validating preceding picture payloads.</summary>
  public CodedPacket ReadPicturePacket(int pictureIndex) {
    if ((uint)pictureIndex >= (uint)this.PictureCount)
      throw new ArgumentOutOfRangeException(nameof(pictureIndex));

    var entry = pictureIndex * IndexEntrySize;
    var data = this._data;
    var offset = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[entry..]);
    var end = entry + IndexEntrySize == this._indexEnd
      ? (uint)data.Length
      : BinaryPrimitives.ReadUInt32LittleEndian(data.Span[(entry + IndexEntrySize)..]);
    var attributes = data.Slice(entry + 4, AttributeSize);
    var prefixSize = PrefixSize(attributes.Span);

    if (end > data.Length || (long)offset + prefixSize + 3 > end)
      throw new InvalidDataException($"Xanth PIC record {pictureIndex} is truncated.");

    var payloadStart = (int)offset + prefixSize;
    var payload = data.Slice(payloadStart, (int)end - payloadStart);
    _ = XanthDcl.Validate(payload.Span);

    var framing = new byte[AttributeSize + prefixSize];
    attributes.Span.CopyTo(framing);
    data.Span.Slice((int)offset, prefixSize).CopyTo(framing.AsSpan(AttributeSize));
    return new(0, payload, ContainerPrivateData: framing);
  }

  public static IEnumerable<CodedPacket> ReadPackets(XanthContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    for (var index = 0; index < container.PictureCount; ++index)
      yield return container.ReadPicturePacket(index);
  }

  public static IEnumerable<CodedPacket> ReadPackets(XanthContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  /// <summary>Unpacks one VGA picture rectangle into row-major palette indices, without composing a cutscene frame.</summary>
  /// <param name="packet">A picture packet with its PIC record attributes.</param>
  /// <param name="maximumBytes">Maximum number of output bytes permitted.</param>
  /// <remarks>The palette, coordinate pairs and composition flags remain in the packet's private data.</remarks>
  public static byte[] DecodePictureIndices(CodedPacket packet, int maximumBytes = 64 * 1024 * 1024) {
    ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
    var attributes = PictureAttributes(packet);
    var width = PictureWidth(attributes);
    var height = PictureHeight(attributes);
    var size = (long)width * height;
    if (size == 0 || size > maximumBytes)
      throw new InvalidDataException("Xanth PIC picture exceeds the allowed output size or has empty dimensions.");
    if (XanthDcl.Validate(packet.Data.Span) != size)
      throw new InvalidDataException("Xanth PIC picture does not expand to its indexed rectangle size.");

    var pixels = new byte[(int)size];
    XanthDcl.Decode(packet.Data.Span, pixels);
    return pixels;
  }

  /// <summary>Returns the packet's local VGA palette as 256 RGB24 entries, or null when absent.</summary>
  public static byte[]? ReadPicturePalette(CodedPacket packet) {
    var attributes = PictureAttributes(packet);
    if ((attributes[1] & 0x10) == 0)
      return null;

    var source = attributes.Slice(AttributeSize + attributes[0] * 4, 768);
    var palette = new byte[768];
    for (var i = 0; i < palette.Length; ++i) {
      if (source[i] > 63)
        throw new InvalidDataException("Xanth PIC palette contains a component outside VGA six-bit range.");
      palette[i] = ChannelScaling.Expand6(source[i]);
    }

    return palette;
  }

  /// <summary>Unpacks one picture rectangle to RGB24, using its local palette or an explicit inherited RGB24 palette.</summary>
  /// <remarks>No frame composition or implicit palette state is performed.</remarks>
  public static byte[] DecodePictureRgb24(CodedPacket packet, ReadOnlySpan<byte> inheritedPalette = default,
    int maximumBytes = 64 * 1024 * 1024) {
    ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
    var local = ReadPicturePalette(packet);
    ReadOnlySpan<byte> palette = local is null ? inheritedPalette : local;
    if (palette.Length != 768)
      throw new InvalidDataException("Xanth PIC rectangle needs a local or inherited 256-entry RGB24 palette.");

    var indices = DecodePictureIndices(packet, maximumBytes / 3);
    var pixels = new byte[indices.Length * 3];
    for (var i = 0; i < indices.Length; ++i)
      palette.Slice(indices[i] * 3, 3).CopyTo(pixels.AsSpan(i * 3, 3));
    return pixels;
  }

  internal static ReadOnlySpan<byte> PictureAttributes(CodedPacket packet) {
    var attributes = packet.ContainerPrivateData.Span;
    if (packet.StreamIndex != 0 || attributes.Length < AttributeSize
        || attributes.Length != AttributeSize + PrefixSize(attributes))
      throw new InvalidDataException("Xanth PIC packet has invalid picture attributes.");
    return attributes;
  }

  /// <summary>Returns the selected origin; zero means (0,0), other selectors are one-based.</summary>
  public static (int X, int Y) ReadPictureOrigin(CodedPacket packet, int selector) {
    var attributes = PictureAttributes(packet);
    if ((uint)selector > attributes[0])
      throw new ArgumentOutOfRangeException(nameof(selector));
    if (selector == 0)
      return (0, 0);

    var offset = AttributeSize + (selector - 1) * 4;
    return (BinaryPrimitives.ReadInt16LittleEndian(attributes[offset..]),
      BinaryPrimitives.ReadInt16LittleEndian(attributes[(offset + 2)..]));
  }

  internal static int PrefixSize(ReadOnlySpan<byte> attributes)
    => attributes[0] * 4 + ((attributes[1] & 0x10) != 0 ? 768 : 0);

  internal static bool HasDclHeader(ReadOnlySpan<byte> payload)
    => payload.Length >= 3 && payload[0] <= 1 && payload[1] is >= 4 and <= 6;

  internal static int PictureWidth(ReadOnlySpan<byte> attributes)
    => BinaryPrimitives.ReadUInt16LittleEndian(attributes[2..]);

  internal static int PictureHeight(ReadOnlySpan<byte> attributes)
    => BinaryPrimitives.ReadUInt16LittleEndian(attributes[4..]);

  internal static bool IsIndexTerminator(ReadOnlySpan<byte> data)
    => data.Length is 0 or 4 or 12 && data.IndexOfAnyExcept((byte)0) < 0;

  private static bool _TryIndex(ReadOnlySpan<byte> data, int indexEnd, out int entriesEnd, out int width, out int height) {
    width = height = 0;
    entriesEnd = indexEnd;
    if (indexEnd % IndexEntrySize == 4) {
      if (!IsIndexTerminator(data.Slice(indexEnd - 4, 4)))
        return false;
      entriesEnd -= 4;
    } else if (indexEnd >= 2 * IndexEntrySize && IsIndexTerminator(data.Slice(indexEnd - IndexEntrySize, IndexEntrySize)))
      entriesEnd -= IndexEntrySize;
    if (entriesEnd < IndexEntrySize)
      return false;

    long previousEnd = indexEnd;
    for (var entry = 0; entry < entriesEnd; entry += IndexEntrySize) {
      var offset = BinaryPrimitives.ReadUInt32LittleEndian(data[entry..]);
      var attributes = data.Slice(entry + 4, AttributeSize);
      var w = PictureWidth(attributes);
      var h = PictureHeight(attributes);
      if (offset < previousEnd || offset > int.MaxValue || w == 0 || h == 0)
        return false;

      previousEnd = (long)offset + PrefixSize(attributes) + 3;
      width = Math.Max(width, w);
      height = Math.Max(height, h);
    }

    return true;
  }
}
