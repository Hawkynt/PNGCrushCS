using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg2000;

namespace FileFormat.Codecs;

/// <summary>Decodes independent standard JPEG 2000 pictures tagged IPJ2.</summary>
public sealed class Ipj2VideoDecoder : IVideoCodecDecoder<Ipj2VideoDecoder> {

  private static readonly CodecTag _codec = CodecTag.FromCharacters("IPJ2");
  internal const int MaximumPixels = 16_777_216;
  internal const int MaximumAxis = 16_384;

  public static string CodecName => "ImagePower Motion JPEG 2000 (IPJ2)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_codec);
  }

  public static Ipj2VideoDecoder Create(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException("Expected an IPJ2 video stream.");
    return new();
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    if (packet.Data.IsEmpty)
      return false;

    var data = _Codestream(packet.Data.Span, out var colorComponents);
    _ValidateSize(data, colorComponents);
    frame = Jpeg2000File.ToRawImage(Jpeg2000Reader.FromSpan(data));
    return true;
  }

  // Accept a complete bare codestream or a JP2 signature followed by bounded top-level boxes.
  private static ReadOnlySpan<byte> _Codestream(ReadOnlySpan<byte> data, out int colorComponents) {
    colorComponents = 0;
    if (data.StartsWith(new byte[] { 0xff, 0x4f }))
      return data;
    if (!data.StartsWith(new byte[] { 0, 0, 0, 12, 0x6a, 0x50, 0x20, 0x20, 13, 10, 0x87, 10 }))
      throw new InvalidDataException("IPJ2 packet is not a JPEG 2000 codestream or JP2 image.");

    ReadOnlySpan<byte> result = default;
    while (!data.IsEmpty) {
      var length = _BoxLength(data, out var header);
      var body = data[header..length];
      if (data[4..8].SequenceEqual("jp2c"u8)) {
        if (!result.IsEmpty)
          throw new NotSupportedException("Multiple JPEG 2000 codestreams in an IPJ2 packet are not supported.");
        if (body.IsEmpty)
          throw new InvalidDataException("Empty IPJ2 codestream box.");
        result = body;
      } else if (data[4..8].SequenceEqual("jp2h"u8)) {
        if (colorComponents != 0)
          throw new InvalidDataException("Multiple IPJ2 JP2 headers.");
        colorComponents = _ColorComponents(body);
      }

      data = data[length..];
    }

    if (result.IsEmpty || colorComponents == 0)
      throw new InvalidDataException("IPJ2 JP2 packet needs a codestream and a colour specification.");
    return result;
  }

  private static int _BoxLength(ReadOnlySpan<byte> data, out int header) {
    if (data.Length < 8)
      throw new InvalidDataException("Truncated IPJ2 JP2 box.");
    var length = (ulong)BinaryPrimitives.ReadUInt32BigEndian(data);
    header = 8;
    if (length == 1) {
      if (data.Length < 16)
        throw new InvalidDataException("Truncated IPJ2 extended JP2 box.");
      length = BinaryPrimitives.ReadUInt64BigEndian(data[8..]);
      header = 16;
    } else if (length == 0)
      length = (ulong)data.Length;

    if (length < (ulong)header || length > (ulong)data.Length)
      throw new InvalidDataException("Invalid IPJ2 JP2 box length.");
    return (int)length;
  }

  private static int _ColorComponents(ReadOnlySpan<byte> data) {
    var components = 0;
    while (!data.IsEmpty) {
      var length = _BoxLength(data, out var header);
      var type = data[4..8];
      if (type.SequenceEqual("colr"u8)) {
        var body = data[header..length];
        if (components != 0 || body.Length != 7 || body[0] != 1)
          throw new NotSupportedException("IPJ2 JP2 supports a single enumerated grayscale or sRGB colour space.");
        components = BinaryPrimitives.ReadUInt32BigEndian(body[3..]) switch {
          16 => 3,
          17 => 1,
          _ => throw new NotSupportedException("IPJ2 JP2 colour space is not grayscale or sRGB."),
        };
      } else if (type.SequenceEqual("pclr"u8) || type.SequenceEqual("cmap"u8) || type.SequenceEqual("cdef"u8))
        throw new NotSupportedException("IPJ2 JP2 palette, component mapping and channel definition boxes are not supported.");

      data = data[length..];
    }

    if (components == 0)
      throw new InvalidDataException("IPJ2 JP2 header has no colour specification.");
    return components;
  }

  // Bound geometry before the shared decoder allocates coefficient planes.
  private static void _ValidateSize(ReadOnlySpan<byte> data, int colorComponents) {
    if (data.Length < 45 || !data[..4].SequenceEqual(new byte[] { 0xff, 0x4f, 0xff, 0x51 })
        || !data[^2..].SequenceEqual(new byte[] { 0xff, 0xd9 }))
      throw new InvalidDataException("IPJ2 requires a complete JPEG 2000 codestream with SIZ and EOC.");
    var length = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
    var count = BinaryPrimitives.ReadUInt16BigEndian(data[40..]);
    if (length != 38 + 3 * count || length > data.Length - 6)
      throw new InvalidDataException("Invalid IPJ2 JPEG 2000 SIZ length.");

    var width = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
    var height = BinaryPrimitives.ReadUInt32BigEndian(data[12..]);
    var tileWidth = BinaryPrimitives.ReadUInt32BigEndian(data[24..]);
    var tileHeight = BinaryPrimitives.ReadUInt32BigEndian(data[28..]);
    if (width == 0 || height == 0 || tileWidth == 0 || tileHeight == 0)
      throw new InvalidDataException("IPJ2 JPEG 2000 geometry is empty.");
    if (width > MaximumAxis || height > MaximumAxis || (ulong)width * height > MaximumPixels
        || tileWidth > MaximumAxis || tileHeight > MaximumAxis
        || ((width + tileWidth - 1) / tileWidth) * ((height + tileHeight - 1) / tileHeight) > 4096)
      throw new NotSupportedException("IPJ2 JPEG 2000 geometry exceeds the bounded frame profile.");
    if (BinaryPrimitives.ReadUInt64BigEndian(data[16..]) != 0 || BinaryPrimitives.ReadUInt64BigEndian(data[32..]) != 0)
      throw new NotSupportedException("Non-zero IPJ2 JPEG 2000 image or tile origins are not supported.");
    if (count is not (1 or 3))
      throw new NotSupportedException("IPJ2 supports grayscale or RGB components only.");
    if (colorComponents != 0 && count != colorComponents)
      throw new InvalidDataException("IPJ2 JP2 colour space disagrees with the codestream component count.");
    for (var c = 0; c < count; ++c)
      if (!data.Slice(42 + 3 * c, 3).SequenceEqual(new byte[] { 7, 1, 1 }))
        throw new NotSupportedException("IPJ2 supports unsigned eight-bit full-resolution components only.");

    var tileCount = checked((int)(((width + tileWidth - 1) / tileWidth) * ((height + tileHeight - 1) / tileHeight)));
    _ValidateTileParts(data, 4 + length, tileCount);
  }

  // The still-image reader tolerates missing tiles. A video packet claiming a complete picture
  // must not silently replace those missing tiles with neutral samples.
  private static void _ValidateTileParts(ReadOnlySpan<byte> data, int position, int tileCount) {
    var nextPart = new int[tileCount];
    var declaredParts = new int[tileCount];
    var hasCodingStyle = false;
    var hasQuantization = false;
    var hasTile = false;
    var end = data.Length - 2; // The EOC has already been checked.

    while (position < end) {
      if (end - position < 4)
        throw new InvalidDataException("Truncated IPJ2 JPEG 2000 marker.");
      var marker = BinaryPrimitives.ReadUInt16BigEndian(data[position..]);
      if (marker == 0xff90) {
        if (!hasCodingStyle || !hasQuantization || end - position < 12
            || BinaryPrimitives.ReadUInt16BigEndian(data[(position + 2)..]) != 10)
          throw new InvalidDataException("IPJ2 JPEG 2000 tile-part header is incomplete.");
        var tile = BinaryPrimitives.ReadUInt16BigEndian(data[(position + 4)..]);
        var partLength = BinaryPrimitives.ReadUInt32BigEndian(data[(position + 6)..]);
        var part = data[position + 10];
        var total = data[position + 11];
        if (tile >= tileCount || part != nextPart[tile]
            || (total != 0 && (part >= total || declaredParts[tile] != 0 && declaredParts[tile] != total)))
          throw new InvalidDataException("Invalid IPJ2 JPEG 2000 tile-part numbering.");
        ++nextPart[tile];
        if (total != 0)
          declaredParts[tile] = total;

        if (partLength != 0 && (partLength < 14 || partLength > (uint)(end - position)))
          throw new InvalidDataException("IPJ2 JPEG 2000 tile-part length extends outside the packet.");
        var tileEnd = partLength == 0 ? end : position + (int)partLength;
        position += 12;
        while (tileEnd - position >= 2 && BinaryPrimitives.ReadUInt16BigEndian(data[position..]) != 0xff93)
          position = _SkipMarker(data, position, tileEnd);
        if (tileEnd - position < 2)
          throw new InvalidDataException("IPJ2 JPEG 2000 tile-part has no SOD marker.");
        position += 2;
        if (position == tileEnd || data[position..tileEnd].IndexOf(new byte[] { 0xff, 0xd9 }) >= 0)
          throw new InvalidDataException("Empty or prematurely terminated IPJ2 JPEG 2000 tile-part.");
        position = tileEnd;
        hasTile = true;
        continue;
      }

      if (hasTile)
        throw new InvalidDataException("Unexpected IPJ2 JPEG 2000 marker between tile-parts.");
      hasCodingStyle |= marker == 0xff52;
      hasQuantization |= marker == 0xff5c;
      position = _SkipMarker(data, position, end);
    }

    for (var tile = 0; tile < tileCount; ++tile)
      if (nextPart[tile] == 0 || declaredParts[tile] != 0 && nextPart[tile] != declaredParts[tile])
        throw new InvalidDataException("IPJ2 JPEG 2000 packet has missing tile-parts.");
  }

  private static int _SkipMarker(ReadOnlySpan<byte> data, int position, int end) {
    if (end - position < 4)
      throw new InvalidDataException("Truncated IPJ2 JPEG 2000 marker segment.");
    var marker = BinaryPrimitives.ReadUInt16BigEndian(data[position..]);
    if ((marker & 0xff00) != 0xff00 || marker is 0xff4f or 0xff51 or 0xff90 or 0xff93 or 0xffd9)
      throw new InvalidDataException("Unexpected IPJ2 JPEG 2000 marker in a header.");
    var length = BinaryPrimitives.ReadUInt16BigEndian(data[(position + 2)..]);
    if (length < 2 || length > end - position - 2)
      throw new InvalidDataException("Invalid IPJ2 JPEG 2000 marker segment length.");
    return position + 2 + length;
  }
}
