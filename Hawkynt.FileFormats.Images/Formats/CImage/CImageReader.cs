using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Ccitt;

namespace FileFormat.CImage;

/// <summary>Reads CImage document images from bytes, streams, or file paths.</summary>
public static class CImageReader {

  public static CImageFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("DSI file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static CImageFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static CImageFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static CImageFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < CImageFile.MinFileSize)
      throw new InvalidDataException($"Data too small for a valid DSI file (need at least {CImageFile.MinFileSize} bytes, got {data.Length}).");

    if (data[0] != CImageFile.Magic[0] || data[1] != CImageFile.Magic[1])
      throw new InvalidDataException("Invalid DSI magic bytes.");

    var horizontalResolution = BinaryPrimitives.ReadUInt16LittleEndian(data[CImageFile.HorizontalResolutionOffset..]);
    var verticalResolution = BinaryPrimitives.ReadUInt16LittleEndian(data[CImageFile.VerticalResolutionOffset..]);
    var isGroup4 = data[CImageFile.CompressionOffset] != 0;
    var width = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[CImageFile.WidthOffset..]);
    var height = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[(CImageFile.WidthOffset + 4)..]);

    if (width <= 0 || height <= 0)
      throw new InvalidDataException($"Invalid DSI dimensions: {width}x{height}.");

    var payload = data[CImageFile.HeaderSize..].ToArray();
    if (isGroup4)
      _CheckGroup4Size(width, height, payload.Length);

    var pixelData = isGroup4
      ? CcittG4Decoder.Decode(payload, width, height)
      : _ReadUncompressed(payload, width, height)
      ;

    return new() {
      Width = width,
      Height = height,
      IsGroup4 = isGroup4,
      HorizontalResolution = horizontalResolution,
      VerticalResolution = verticalResolution,
      PixelData = pixelData,
    };
  }

  /// <summary>The longest line accepted: 65536 dots.</summary>
  internal const int MaxBytesPerRow = 8192;

  /// <summary>The largest bitmap accepted, in bytes: 32 million dots, several times an A3 page at the finest scan resolution.</summary>
  internal const long MaxBitmapBytes = 1L << 22;

  /// <summary>Refuses a Group 4 page whose bitmap the header sizes beyond what the coding or a document page can account for.</summary>
  private static void _CheckGroup4Size(int width, int height, int payloadLength) {
    // Group 4 spends at least one mode code, one bit, on every row, so the coding bounds the height.
    if (height > payloadLength * 8L)
      throw new InvalidDataException($"DSI header states {height} lines, more than {payloadLength} bytes of Group 4 coding can hold.");

    // A blank row of any width codes in one bit, so the coding does not bound the width; the
    // bitmap is checked against a document-page limit before it is allocated.
    var bytesPerRow = (width + 7L) / 8;
    if (bytesPerRow > MaxBytesPerRow)
      throw new InvalidDataException($"Invalid DSI width: {width} dots, more than the {MaxBytesPerRow * 8} accepted.");
    if (bytesPerRow * height > MaxBitmapBytes)
      throw new InvalidDataException($"DSI bitmap of {width}x{height} dots exceeds the {MaxBitmapBytes} bytes accepted.");
  }

  /// <summary>Reads packed scan lines, complementing them because a set bit is white on disk.</summary>
  private static byte[] _ReadUncompressed(byte[] payload, int width, int height) {
    var bytesPerRow = (width + 7) / 8;
    var needed = bytesPerRow * height;
    if (payload.Length < needed)
      throw new InvalidDataException("DSI file truncated: not enough pixel data.");

    var result = new byte[needed];
    for (var i = 0; i < needed; ++i)
      result[i] = (byte)~payload[i];

    return result;
  }

}
