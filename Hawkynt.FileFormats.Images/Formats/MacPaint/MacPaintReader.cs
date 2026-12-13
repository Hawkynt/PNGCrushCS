using System;
using System.IO;

namespace FileFormat.MacPaint;

/// <summary>Reads MacPaint files from bytes, streams, or file paths.</summary>
public static class MacPaintReader {

  private const int _EXPECTED_PIXEL_DATA_SIZE = 72 * 720; // 51840 bytes

  public static MacPaintFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("MacPaint file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static MacPaintFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static MacPaintFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < MacPaintHeader.StructSize)
      throw new InvalidDataException("Data too small for a valid MacPaint file.");

    var offset = _DetectMacBinaryOffset(data);
    if (data.Length - offset < MacPaintHeader.StructSize)
      throw new InvalidDataException("Data too small for a valid MacPaint file.");

    var span = data[offset..];
    var header = MacPaintHeader.ReadFrom(span);

    var compressedData = data[(offset + MacPaintHeader.StructSize)..];
    var pixelData = PackBitsCompressor.Decompress(compressedData, _EXPECTED_PIXEL_DATA_SIZE);

    return new MacPaintFile {
      Width = 576,
      Height = 720,
      Version = header.Version,
      BrushPatterns = header.Patterns,
      PixelData = pixelData
    };
  
  }

  /// <summary>Whether the bytes are laid out as a MacPaint document, without decoding them.</summary>
  /// <remarks>
  /// MacPaint has no signature: a 512-byte header of version and brush patterns, optionally behind a
  /// MacBinary header, then PackBits that expands to exactly 720 rows of 72 bytes. Walking the
  /// PackBits counts, without writing a pixel, is what tells it from the other formats sharing
  /// <c>.pnt</c> and <c>.mac</c>: the stream has to land on the 51840th byte exactly, never run past
  /// the end of the file, and leave no more than block padding (or, behind MacBinary, the rest of the
  /// data fork) after it.
  /// </remarks>
  public static bool HasPaintStructure(ReadOnlySpan<byte> data) {
    if (_LandsExactly(data, 0, data.Length))
      return true;

    if (data.Length <= 128 + MacPaintHeader.StructSize || data[0] != 0 || data[1] is < 1 or > 63)
      return false;

    var dataFork = (long)((data[83] << 24) | (data[84] << 16) | (data[85] << 8) | data[86]);
    var end = dataFork > 0 && 128 + dataFork <= data.Length ? (int)(128 + dataFork) : data.Length;
    return _LandsExactly(data, 128, end);
  }

  private const int _MAX_PADDING = 4096;

  private static bool _LandsExactly(ReadOnlySpan<byte> data, int offset, int end) {
    var index = offset + MacPaintHeader.StructSize;
    if (index >= end)
      return false;

    var produced = 0;
    while (produced < _EXPECTED_PIXEL_DATA_SIZE) {
      if (index >= end)
        return false;

      int control = data[index++];
      if (control == 128)
        continue;

      int count;
      if (control < 128) {
        count = control + 1;
        index += count;
      } else {
        count = 257 - control;
        ++index;
      }

      if (index > end)
        return false;

      produced += count;
    }

    return produced == _EXPECTED_PIXEL_DATA_SIZE && end - index <= _MAX_PADDING;
  }

  public static MacPaintFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  private static int _DetectMacBinaryOffset(ReadOnlySpan<byte> data) {
    if (data.Length <= 128 + MacPaintHeader.StructSize)
      return 0;

    // MacBinary header detection:
    // byte 0 must be 0 (old version field)
    // byte 74 must be 0 (zero fill)
    // byte 82 must be 0 (zero fill)
    // filename length (byte 1) must be 1..63
    if (data[0] == 0 && data[74] == 0 && data[82] == 0) {
      var nameLen = data[1];
      if (nameLen >= 1 && nameLen <= 63)
        return 128;
    }

    return 0;
  }
}
