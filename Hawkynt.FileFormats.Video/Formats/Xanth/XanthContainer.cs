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
  private readonly int _width;
  private readonly int _height;

  private XanthContainer(ReadOnlyMemory<byte> data, int indexEnd, int width, int height) {
    this._data = data;
    this._indexEnd = indexEnd;
    this._width = width;
    this._height = height;
  }

  public static string PrimaryExtension => ".pic";
  public static string[] FileExtensions => [".pic"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < IndexEntrySize)
      return null;

    var end = BinaryPrimitives.ReadUInt32LittleEndian(header);
    if (end < IndexEntrySize || end % IndexEntrySize != 0 || end > int.MaxValue)
      return false;
    if (end > header.Length)
      return null;

    if (!_TryIndex(header, (int)end, out _, out _))
      return false;

    var start = (long)end + PrefixSize(header.Slice(4, AttributeSize));
    if (end > IndexEntrySize && start + 3 > BinaryPrimitives.ReadUInt32LittleEndian(header[IndexEntrySize..]))
      return false;
    if (start + 3 > header.Length)
      return null;

    return HasDclHeader(header[(int)start..]);
  }

  public static XanthContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static XanthContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < IndexEntrySize)
      throw new InvalidDataException("Xanth PIC has no complete index entry.");

    var indexEnd = BinaryPrimitives.ReadUInt32LittleEndian(data);
    if (indexEnd < IndexEntrySize || indexEnd % IndexEntrySize != 0 || indexEnd > data.Length
        || !_TryIndex(data, (int)indexEnd, out var width, out var height))
      throw new InvalidDataException("Xanth PIC has an invalid picture index.");

    return new(data, (int)indexEnd, width, height);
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
    }];
  }

  public static IEnumerable<CodedPacket> ReadPackets(XanthContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    for (var entry = 0; entry < container._indexEnd; entry += IndexEntrySize) {
      var offset = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[entry..]);
      var end = entry + IndexEntrySize == container._indexEnd
        ? (uint)data.Length
        : BinaryPrimitives.ReadUInt32LittleEndian(data.Span[(entry + IndexEntrySize)..]);
      var attributes = data.Slice(entry + 4, AttributeSize);
      var prefixSize = PrefixSize(attributes.Span);

      if (end > data.Length || (long)offset + prefixSize + 3 > end)
        throw new InvalidDataException($"Xanth PIC record {entry / IndexEntrySize} is truncated.");

      var payloadStart = (int)offset + prefixSize;
      var payload = data.Slice(payloadStart, (int)end - payloadStart);
      if (!HasDclHeader(payload.Span))
        throw new InvalidDataException($"Xanth PIC record {entry / IndexEntrySize} has an invalid DCL header.");

      var framing = new byte[AttributeSize + prefixSize];
      attributes.Span.CopyTo(framing);
      data.Span.Slice((int)offset, prefixSize).CopyTo(framing.AsSpan(AttributeSize));
      yield return new(0, payload, ContainerPrivateData: framing);
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(XanthContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  internal static int PrefixSize(ReadOnlySpan<byte> attributes)
    => attributes[0] * 4 + ((attributes[1] & 0x10) != 0 ? 768 : 0);

  internal static bool HasDclHeader(ReadOnlySpan<byte> payload)
    => payload.Length >= 3 && payload[0] <= 1 && payload[1] is >= 4 and <= 6;

  internal static int PictureWidth(ReadOnlySpan<byte> attributes)
    => BinaryPrimitives.ReadUInt16LittleEndian(attributes[2..]);

  internal static int PictureHeight(ReadOnlySpan<byte> attributes)
    => BinaryPrimitives.ReadUInt16LittleEndian(attributes[4..]);

  private static bool _TryIndex(ReadOnlySpan<byte> data, int indexEnd, out int width, out int height) {
    width = height = 0;
    long previousEnd = indexEnd;
    for (var entry = 0; entry < indexEnd; entry += IndexEntrySize) {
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
