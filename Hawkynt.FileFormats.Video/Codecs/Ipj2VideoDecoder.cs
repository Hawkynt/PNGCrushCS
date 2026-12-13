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

    var data = _Codestream(packet.Data.Span);
    _ValidateSize(data);
    frame = Jpeg2000File.ToRawImage(Jpeg2000Reader.FromSpan(data));
    return true;
  }

  // Accept a complete bare codestream or a JP2 signature followed by bounded top-level boxes.
  private static ReadOnlySpan<byte> _Codestream(ReadOnlySpan<byte> data) {
    if (data.StartsWith(new byte[] { 0xff, 0x4f }))
      return data;
    if (!data.StartsWith(new byte[] { 0, 0, 0, 12, 0x6a, 0x50, 0x20, 0x20, 13, 10, 0x87, 10 }))
      throw new InvalidDataException("IPJ2 packet is not a JPEG 2000 codestream or JP2 image.");

    ReadOnlySpan<byte> result = default;
    while (!data.IsEmpty) {
      if (data.Length < 8)
        throw new InvalidDataException("Truncated IPJ2 JP2 box.");
      var length = (ulong)BinaryPrimitives.ReadUInt32BigEndian(data);
      var header = 8;
      if (length == 1) {
        if (data.Length < 16)
          throw new InvalidDataException("Truncated IPJ2 extended JP2 box.");
        length = BinaryPrimitives.ReadUInt64BigEndian(data[8..]);
        header = 16;
      } else if (length == 0)
        length = (ulong)data.Length;

      if (length < (ulong)header || length > (ulong)data.Length)
        throw new InvalidDataException("Invalid IPJ2 JP2 box length.");
      if (data[4..8].SequenceEqual("jp2c"u8)) {
        if (!result.IsEmpty)
          throw new NotSupportedException("Multiple JPEG 2000 codestreams in an IPJ2 packet are not supported.");
        result = data[header..(int)length];
        if (result.IsEmpty)
          throw new InvalidDataException("Empty IPJ2 codestream box.");
      }
      data = data[(int)length..];
    }

    if (result.IsEmpty)
      throw new InvalidDataException("IPJ2 JP2 packet has no codestream.");
    return result;
  }

  // Bound geometry before the shared decoder allocates coefficient planes.
  private static void _ValidateSize(ReadOnlySpan<byte> data) {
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
    for (var c = 0; c < count; ++c)
      if (!data.Slice(42 + 3 * c, 3).SequenceEqual(new byte[] { 7, 1, 1 }))
        throw new NotSupportedException("IPJ2 supports unsigned eight-bit full-resolution components only.");
  }
}
