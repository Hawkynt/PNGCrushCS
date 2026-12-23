using System;
using System.Buffers.Binary;
using FileFormat.Codecs.Zstd;

namespace FileFormat.Zpng;

/// <summary>Assembles Zpng bytes: the header, then the filtered pixels as one Zstandard frame.</summary>
public static class ZpngWriter {

  public static byte[] ToBytes(ZpngFile file) {
    if (file.Width is <= 0 or > 0xFFFF || file.Height is <= 0 or > 0xFFFF)
      throw new ArgumentException($"A Zpng image of {file.Width}x{file.Height} cannot be stored: each side is a 16-bit field.", nameof(file));
    if (file.Channels is < 1 or > 4 || file.BytesPerChannel is < 1 or > 2)
      throw new ArgumentException($"Zpng stores one to four channels of one or two bytes, not {file.Channels} of {file.BytesPerChannel}.", nameof(file));

    var pixelBytes = file.Channels * file.BytesPerChannel;
    var byteCount = file.Width * file.Height * pixelBytes;
    if (file.PixelData is not { } pixels || pixels.Length != byteCount)
      throw new ArgumentException($"A {file.Width}x{file.Height} Zpng image takes {byteCount} bytes of pixels; {file.PixelData?.Length ?? 0} were given.", nameof(file));

    var packed = new byte[byteCount];
    ZpngFilter.Filter(pixels, packed, file.Width, file.Height, pixelBytes);
    var frame = ZstdCodec.Compress(packed, 1);

    var result = new byte[ZpngReader.HeaderSize + frame.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(result, ZpngReader.Magic);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2), (ushort)file.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(4), (ushort)file.Height);
    result[6] = (byte)file.Channels;
    result[7] = (byte)file.BytesPerChannel;
    frame.CopyTo(result, ZpngReader.HeaderSize);
    return result;
  }
}
