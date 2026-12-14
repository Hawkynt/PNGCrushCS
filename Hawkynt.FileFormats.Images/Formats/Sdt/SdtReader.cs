using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Sdt;

/// <summary>Reads SmartDraw thumbnail files from bytes, streams, or file paths.</summary>
public static class SdtReader {

  public static SdtFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Sdt file not found.", file.FullName);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static SdtFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static SdtFile FromSpan(ReadOnlySpan<byte> data) {

    if (data.Length < SdtFile.HeaderSize)
      throw new InvalidDataException("Data too small for a valid Sdt file.");

    // Width and height are 32-bit little-endian at 0 and 4. A size of zero or beyond 65535 was
    // replaced with an invented default and the rest of the file read as that picture; such a
    // file is refused now, as a short one is.
    var width = BinaryPrimitives.ReadInt32LittleEndian(data);
    var height = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
    if (width is < 1 or > ushort.MaxValue || height is < 1 or > ushort.MaxValue)
      throw new InvalidDataException($"Sdt: {width}x{height} pixels is not a valid size.");

    var pixelBytes = (long)width * height * 3;
    // Padding what the file does not contain turns a misread size into a picture: a header taken
    // from the wrong offset asked for millions of pixels, the few hundred bytes present were
    // copied in, and the rest was zeros reported as a successful read.
    var available = data.Length - SdtFile.HeaderSize;
    if (available < pixelBytes)
      throw new InvalidDataException($"Expected {pixelBytes} bytes of pixel data, got {available}.");

    var pixelData = data.Slice(SdtFile.HeaderSize, (int)pixelBytes).ToArray();

    return new() {
      Width = width,
      Height = height,
      PixelData = pixelData,
    };
    }

  public static SdtFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }
}
