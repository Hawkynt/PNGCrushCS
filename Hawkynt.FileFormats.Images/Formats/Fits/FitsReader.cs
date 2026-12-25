using System;
using System.IO;
using System.Text;

namespace FileFormat.Fits;

/// <summary>Reads FITS files from bytes, streams, or file paths.</summary>
public static class FitsReader {

  private const int _BLOCK_SIZE = 2880;

  public static FitsFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("FITS file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static FitsFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static FitsFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < _BLOCK_SIZE)
      throw new InvalidDataException("Data too small for a valid FITS file.");

    // Validate SIMPLE keyword
    var firstCard = Encoding.ASCII.GetString(data[..Math.Min(80, data.Length)]);
    if (!firstCard.StartsWith("SIMPLE"))
      throw new InvalidDataException("Invalid FITS file: missing SIMPLE keyword.");

    var equalsPos = firstCard.IndexOf('=');
    if (equalsPos < 0)
      throw new InvalidDataException("Invalid FITS file: SIMPLE keyword has no value.");

    var simpleValue = firstCard[(equalsPos + 1)..].Trim();
    if (!simpleValue.StartsWith('T') && !simpleValue.StartsWith("T"))
      throw new InvalidDataException("Invalid FITS file: SIMPLE is not T.");

    // Parse header
    var (keywords, headerLength) = FitsHeaderParser.Parse(data.ToArray());

    var bitpix = FitsHeaderParser.GetBitpix(keywords);
    var naxis = FitsHeaderParser.GetIntValue(keywords, "NAXIS");

    // An empty primary array is what fpack writes in front of a tile-compressed image.
    if (naxis == 0 && _FindCompressedImage(data) is { } compressed)
      return compressed;

    var width = 0;
    var height = 0;
    var channels = 1;
    if (naxis >= 1)
      width = FitsHeaderParser.GetIntValue(keywords, "NAXIS1");
    if (naxis >= 2)
      height = FitsHeaderParser.GetIntValue(keywords, "NAXIS2");
    if (naxis >= 3)
      channels = FitsHeaderParser.GetIntValue(keywords, "NAXIS3");

    if (width < 0 || height < 0 || channels < 1)
      throw new InvalidDataException("Invalid FITS axis size.");

    // This image API maps a conventional NAXIS3=3/4 colour cube onto RGB(A). Higher-dimensional
    // scientific arrays are still represented by their first image plane rather than silently
    // multiplying arbitrary axes into a bogus colour count.
    if (naxis > 3)
      channels = 1;

    // Read pixel data
    var bytesPerSample = Math.Abs((int)bitpix) / 8;
    var sampleCount = checked((long)width * height * channels);
    var dataSize64 = checked(sampleCount * bytesPerSample);
    if (dataSize64 > int.MaxValue)
      throw new InvalidDataException("FITS image data exceeds the supported in-memory size.");

    var dataSize = (int)dataSize64;
    var availableData = Math.Min(dataSize, data.Length - headerLength);

    var pixelData = new byte[availableData > 0 ? availableData : 0];
    if (availableData > 0)
      data.Slice(headerLength, availableData).CopyTo(pixelData);

    return new FitsFile {
      Width = width,
      Height = height,
      Channels = channels,
      Bitpix = bitpix,
      Keywords = keywords,
      PixelData = pixelData
    };
  }

  /// <summary>Decompresses the first tile-compressed image extension, or returns <c>null</c> when there is none.</summary>
  /// <remarks>
  /// The walk stops quietly at the first block that does not start an extension, so trailing
  /// padding or junk after the image does not make an otherwise good file unreadable.
  /// </remarks>
  private static FitsFile? _FindCompressedImage(ReadOnlySpan<byte> data) {
    var offset = 0L;
    var primary = true;
    while (offset + 8 <= data.Length) {
      var start = (int)offset;
      if (!primary && !data.Slice(start, 8).SequenceEqual("XTENSION"u8))
        return null;

      // Past the primary HDU only an extension header gets here, so a short one is a cut file.
      if (data.Length - start < _BLOCK_SIZE)
        throw new InvalidDataException("FITS extension header is truncated.");
      var (keywords, headerLength) = FitsHeaderParser.Parse(data[start..].ToArray());
      if (headerLength > data.Length - start)
        throw new InvalidDataException("FITS extension header is truncated.");

      var naxis = FitsKeywords.GetLong(keywords, "NAXIS") ?? 0;
      if (naxis is < 0 or > 999)
        throw new InvalidDataException($"Invalid FITS NAXIS value {naxis}.");
      var axes = new long[naxis];
      long elements = naxis == 0 ? 0 : 1;
      for (var d = 0; d < naxis; ++d) {
        axes[d] = FitsKeywords.GetLong(keywords, $"NAXIS{d + 1}") ?? throw new InvalidDataException($"FITS NAXIS{d + 1} is missing.");
        if (axes[d] < 0)
          throw new InvalidDataException($"FITS NAXIS{d + 1} cannot be negative.");
        elements = checked(elements * axes[d]);
      }

      var bitpix = FitsHeaderParser.GetBitpix(keywords);
      var pcount = FitsKeywords.GetLong(keywords, "PCOUNT") ?? 0;
      var gcount = FitsKeywords.GetLong(keywords, "GCOUNT") ?? 1;
      if (pcount < 0 || gcount < 1)
        throw new InvalidDataException("FITS PCOUNT/GCOUNT values are invalid.");
      var dataBytes = checked(FitsFile.BytesPerSample(bitpix) * gcount * (pcount + elements));
      var dataStart = offset + headerLength;
      if (dataStart + dataBytes > data.Length)
        throw new InvalidDataException("FITS HDU payload is truncated.");

      if (FitsTileDecompressor.IsCompressedImage(keywords, primary)) {
        var payload = data.Slice((int)dataStart, (int)dataBytes).ToArray();
        var image = FitsTileDecompressor.Decompress(keywords, axes, pcount, payload);
        var size = image.Axes;
        return new FitsFile {
          Width = (int)size[0],
          Height = size.Length >= 2 ? (int)size[1] : 1,
          Channels = size.Length == 3 ? (int)size[2] : 1,
          Bitpix = image.Bitpix,
          Keywords = image.Keywords,
          PixelData = image.Data,
          Compression = image.Compression,
        };
      }

      offset = dataStart + (dataBytes + _BLOCK_SIZE - 1) / _BLOCK_SIZE * _BLOCK_SIZE;
      primary = false;
    }

    return null;
  }

  public static FitsFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }
}
