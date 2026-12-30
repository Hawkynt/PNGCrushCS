using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.IO.Hashing;

namespace FileFormat.Png;

/// <summary>Reads and parses PNG files</summary>
public static class PngReader {

  /// <summary>Read a PNG file from disk</summary>
  public static PngFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PNG file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Read a PNG from a stream</summary>
  public static PngFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  /// <summary>Read a PNG from a span of bytes</summary>
  public static PngFile FromSpan(ReadOnlySpan<byte> data) {

    if (data.Length < 8 + 25)
      throw new InvalidDataException("Data too short to be a valid PNG file.");

    var sig = PngSignatureHeader.ReadFrom(data);
    if (!sig.IsValid)
      throw new InvalidDataException("Invalid PNG signature.");

    var offset = PngSignatureHeader.StructSize;
    int width = 0, height = 0, bitDepth = 0;
    var colorType = PngColorType.RGB;
    var interlaceMethod = PngInterlaceMethod.None;
    byte[]? palette = null;
    var paletteCount = 0;
    byte[]? tRNS = null;
    var idatChunks = new List<byte[]>();
    var chunksBeforePlte = new List<PngChunk>();
    var chunksBetweenPlteAndIdat = new List<PngChunk>();
    var chunksAfterIdat = new List<PngChunk>();
    var seenPlte = false;
    var seenIdat = false;

    var seenIhdr = false;
    while (offset + PngChunkHeader.StructSize <= data.Length) {
      var chunkHeader = PngChunkHeader.ReadFrom(data[offset..]);
      var chunkLength = chunkHeader.Length;
      var chunkType = chunkHeader.Type;
      offset += PngChunkHeader.StructSize;

      if (chunkLength < 0 || offset + chunkLength + 4 > data.Length)
        break;

      var chunkData = data.Slice(offset, chunkLength);
      var isCritical = (chunkHeader.TypeByte0 & 0x20) == 0;

      // A damaged critical chunk makes the picture unreadable; a damaged ancillary one is only
      // dropped, which is what libpng does with its default CRC handling.
      if (!_CrcMatches(data.Slice(offset - 4, chunkLength + 4), data.Slice(offset + chunkLength, 4))) {
        if (isCritical)
          throw new InvalidDataException($"PNG {chunkType} chunk fails its CRC check.");

        offset += chunkLength + 4;
        continue;
      }

      if (!seenIhdr && chunkType != "IHDR")
        throw new InvalidDataException($"PNG {chunkType} chunk appears before IHDR.");

      switch (chunkType) {
        case "IHDR":
          if (seenIhdr)
            throw new InvalidDataException("PNG has more than one IHDR chunk.");
          if (chunkLength != PngIhdr.StructSize)
            throw new InvalidDataException($"PNG IHDR chunk is {chunkLength} bytes long instead of {PngIhdr.StructSize}.");

          var ihdr = PngIhdr.ReadFrom(chunkData);
          _ValidateHeader(ihdr);
          seenIhdr = true;
          width = ihdr.Width;
          height = ihdr.Height;
          bitDepth = ihdr.BitDepth;
          colorType = (PngColorType)ihdr.ColorType;
          interlaceMethod = (PngInterlaceMethod)ihdr.InterlaceMethod;
          break;
        case "PLTE":
          // Ordered and judged as libpng does: a second PLTE, or a malformed one in a palette
          // picture, is fatal; a PLTE after the image data, or any PLTE in a greyscale picture
          // (where the spec forbids it), is ignored.
          if (seenPlte)
            throw new InvalidDataException("PNG has more than one PLTE chunk.");
          if (seenIdat || (colorType & _ColorMask) == 0)
            break;

          var entries = chunkLength / 3;
          if (chunkLength % 3 != 0 || entries is 0 or > 256) {
            if (colorType == PngColorType.Palette)
              throw new InvalidDataException($"PNG PLTE chunk of {chunkLength} bytes is not 1 to 256 RGB entries.");

            break;
          }

          seenPlte = true;
          paletteCount = entries;
          palette = chunkData.ToArray();
          break;
        case "tRNS":
          tRNS = chunkData.ToArray();
          break;
        case "IDAT":
          if (colorType == PngColorType.Palette && !seenPlte)
            throw new InvalidDataException("PNG palette picture has no PLTE chunk before its IDAT.");

          seenIdat = true;
          idatChunks.Add(chunkData.ToArray());
          break;
        case "IEND":
          break;
        default:
          if (char.IsLower(chunkType[0])) {
            var chunk = new PngChunk(chunkType, chunkData.ToArray());
            if (!seenPlte && !seenIdat)
              chunksBeforePlte.Add(chunk);
            else if (!seenIdat)
              chunksBetweenPlteAndIdat.Add(chunk);
            else
              chunksAfterIdat.Add(chunk);
          }

          break;
      }

      offset += chunkLength;
      offset += 4;

      if (chunkType == "IEND")
        break;
    }

    if (!seenIhdr)
      throw new InvalidDataException("PNG has no IHDR chunk.");
    if (idatChunks.Count == 0)
      throw new InvalidDataException("PNG has no IDAT chunk.");

    var compressedData = _ConcatenateIdatChunks(idatChunks);
    var pixelData = _DecompressAndDefilter(compressedData, width, height, bitDepth, colorType, interlaceMethod);

    return new PngFile {
      Width = width,
      Height = height,
      BitDepth = bitDepth,
      ColorType = colorType,
      InterlaceMethod = interlaceMethod,
      PixelData = pixelData,
      Palette = palette,
      PaletteCount = paletteCount,
      Transparency = tRNS,
      ChunksBeforePlte = chunksBeforePlte.Count > 0 ? chunksBeforePlte : null,
      ChunksBetweenPlteAndIdat = chunksBetweenPlteAndIdat.Count > 0 ? chunksBetweenPlteAndIdat : null,
      ChunksAfterIdat = chunksAfterIdat.Count > 0 ? chunksAfterIdat : null
    };
    }

  public static PngFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>The colour-type bit that says a picture is in colour (types 2, 3 and 6).</summary>
  private const PngColorType _ColorMask = (PngColorType)2;

  private static bool _CrcMatches(ReadOnlySpan<byte> typeAndData, ReadOnlySpan<byte> storedCrc)
    => Crc32.HashToUInt32(typeAndData) == System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(storedCrc);

  /// <summary>Refuses an IHDR the PNG specification (section 11.2.2) does not allow.</summary>
  private static void _ValidateHeader(PngIhdr ihdr) {
    if (ihdr.Width <= 0 || ihdr.Height <= 0)
      throw new InvalidDataException($"PNG dimensions {ihdr.Width}x{ihdr.Height} are invalid.");

    var depthAllowed = ihdr.ColorType switch {
      0 => ihdr.BitDepth is 1 or 2 or 4 or 8 or 16,
      3 => ihdr.BitDepth is 1 or 2 or 4 or 8,
      2 or 4 or 6 => ihdr.BitDepth is 8 or 16,
      _ => throw new InvalidDataException($"PNG colour type {ihdr.ColorType} is invalid.")
    };
    if (!depthAllowed)
      throw new InvalidDataException($"PNG bit depth {ihdr.BitDepth} is invalid for colour type {ihdr.ColorType}.");
    if (ihdr.CompressionMethod != 0)
      throw new InvalidDataException($"PNG compression method {ihdr.CompressionMethod} is unknown.");
    if (ihdr.FilterMethod != 0)
      throw new InvalidDataException($"PNG filter method {ihdr.FilterMethod} is unknown.");
    if (ihdr.InterlaceMethod > 1)
      throw new InvalidDataException($"PNG interlace method {ihdr.InterlaceMethod} is unknown.");
  }

  private static byte[] _ConcatenateIdatChunks(List<byte[]> chunks) {
    var totalLength = 0;
    foreach (var chunk in chunks)
      totalLength += chunk.Length;

    var result = new byte[totalLength];
    var offset = 0;
    foreach (var chunk in chunks) {
      Buffer.BlockCopy(chunk, 0, result, offset, chunk.Length);
      offset += chunk.Length;
    }

    return result;
  }

  private static byte[][] _DecompressAndDefilter(byte[] compressedData, int width, int height, int bitDepth,
    PngColorType colorType, PngInterlaceMethod interlaceMethod) {
    // What the header says the rows take once inflated: a filter byte and the samples per row, and
    // for an interlaced picture a little more, since each pass rounds its rows up. More than that is
    // not read, so a small file whose data inflates to gigabytes stops where the picture does.
    var bytesPerScanline = ((long)width * bitDepth * _GetSamplesPerPixel(colorType) + 7) / 8;
    var expected = height * (bytesPerScanline + 1) + (interlaceMethod == PngInterlaceMethod.Adam7 ? 7L * (height + 1) * 2 + 64 : 0);

    byte[] rawData;
    using (var input = new MemoryStream(compressedData))
    using (var zlib = new ZLibStream(input, CompressionMode.Decompress))
    using (var output = new MemoryStream()) {
      var buffer = new byte[81920];
      int read;
      while (output.Length < expected && (read = zlib.Read(buffer, 0, (int)Math.Min(buffer.Length, expected - output.Length))) > 0)
        output.Write(buffer, 0, read);

      rawData = output.ToArray();
    }

    // A header that states far more rows than the data holds is not a picture cut short but a size
    // made up: allocating for it took gigabytes for a file of a few bytes.
    var available = rawData.Length / (bytesPerScanline + 1) + 1;
    // A cut-short file still shows its top: only sizes far beyond the data are refused, and the
    // interlaced layout, which allocates every row up front, is held to the data it has.
    var room = Math.Max(2L * rawData.Length, 1L << 26);
    if (height > Math.Max(2 * available, 1 << 20) || bytesPerScanline > room
        || interlaceMethod == PngInterlaceMethod.Adam7 && height * bytesPerScanline > room)
      throw new InvalidDataException($"The PNG states {width} x {height} pixels; its data holds {rawData.Length} bytes of rows.");

    if (interlaceMethod == PngInterlaceMethod.Adam7)
      return _DefilterAdam7(rawData, width, height, bitDepth, colorType);

    return _DefilterNonInterlaced(rawData, width, height, bitDepth, colorType);
  }

  private static byte[][] _DefilterNonInterlaced(byte[] rawData, int width, int height, int bitDepth,
    PngColorType colorType) {
    var samplesPerPixel = _GetSamplesPerPixel(colorType);
    var bitsPerPixel = bitDepth * samplesPerPixel;
    var bytesPerScanline = (width * bitsPerPixel + 7) / 8;
    var filterStride = Math.Max(1, samplesPerPixel * bitDepth / 8);

    var result = new byte[height][];
    var offset = 0;

    byte[]? previousRow = null;
    for (var y = 0; y < height; ++y) {
      if (offset >= rawData.Length) {
        // The rows a cut-short file lacks are empty ones, as they are in the interlaced layout.
        if ((long)height * bytesPerScanline > Math.Max(2L * rawData.Length, 1L << 26))
          throw new InvalidDataException($"The PNG states {width} x {height} pixels; its data holds {rawData.Length} bytes of rows.");
        Array.Fill(result, new byte[bytesPerScanline], y, height - y);
        break;
      }

      var filterByte = rawData[offset++];
      var filteredRow = new byte[bytesPerScanline];
      var available = Math.Min(bytesPerScanline, rawData.Length - offset);
      Buffer.BlockCopy(rawData, offset, filteredRow, 0, available);
      offset += bytesPerScanline;

      result[y] = _ReverseFilter((PngFilterType)filterByte, filteredRow, previousRow, filterStride);
      previousRow = result[y];
    }

    return result;
  }

  private static byte[][] _DefilterAdam7(byte[] rawData, int width, int height, int bitDepth,
    PngColorType colorType) {
    var samplesPerPixel = _GetSamplesPerPixel(colorType);
    var bitsPerPixel = bitDepth * samplesPerPixel;
    var filterStride = Math.Max(1, samplesPerPixel * bitDepth / 8);

    var bytesPerFullScanline = (width * bitsPerPixel + 7) / 8;
    var result = new byte[height][];
    for (var y = 0; y < height; ++y)
      result[y] = new byte[bytesPerFullScanline];

    var offset = 0;
    for (var pass = 0; pass < Adam7.PassCount; ++pass) {
      var (subW, subH) = Adam7.GetPassDimensions(pass, width, height);
      if (subW == 0 || subH == 0)
        continue;

      var subBytesPerScanline = (subW * bitsPerPixel + 7) / 8;
      byte[]? previousRow = null;

      for (var sy = 0; sy < subH; ++sy) {
        if (offset >= rawData.Length)
          break;

        var filterByte = rawData[offset++];
        var filteredRow = new byte[subBytesPerScanline];
        var available = Math.Min(subBytesPerScanline, rawData.Length - offset);
        Buffer.BlockCopy(rawData, offset, filteredRow, 0, available);
        offset += subBytesPerScanline;

        var defiltered = _ReverseFilter((PngFilterType)filterByte, filteredRow, previousRow, filterStride);
        previousRow = defiltered;

        var destY = Adam7.YStart(pass) + sy * Adam7.YStep(pass);
        if (bitDepth >= 8) {
          var bytesPerPixel = samplesPerPixel * (bitDepth / 8);
          for (var sx = 0; sx < subW; ++sx) {
            var destX = Adam7.XStart(pass) + sx * Adam7.XStep(pass);
            Buffer.BlockCopy(defiltered, sx * bytesPerPixel, result[destY], destX * bytesPerPixel, bytesPerPixel);
          }
        } else {
          var pixelsPerByte = 8 / bitDepth;
          var mask = (1 << bitDepth) - 1;
          for (var sx = 0; sx < subW; ++sx) {
            var destX = Adam7.XStart(pass) + sx * Adam7.XStep(pass);
            var srcByteIdx = sx / pixelsPerByte;
            var srcBitPos = sx % pixelsPerByte;
            var srcShift = 8 - bitDepth * (srcBitPos + 1);
            var value = (defiltered[srcByteIdx] >> srcShift) & mask;

            var destByteIdx = destX / pixelsPerByte;
            var destBitPos = destX % pixelsPerByte;
            var destShift = 8 - bitDepth * (destBitPos + 1);
            result[destY][destByteIdx] = (byte)((result[destY][destByteIdx] & ~(mask << destShift)) | ((value & mask) << destShift));
          }
        }
      }
    }

    return result;
  }

  private static byte[] _ReverseFilter(PngFilterType filterType, byte[] filtered, byte[]? previousRow, int stride) {
    var result = new byte[filtered.Length];

    switch (filterType) {
      case PngFilterType.None:
        Buffer.BlockCopy(filtered, 0, result, 0, filtered.Length);
        break;
      case PngFilterType.Sub:
        for (var i = 0; i < filtered.Length; ++i)
          result[i] = (byte)(filtered[i] + (i >= stride ? result[i - stride] : 0));
        break;
      case PngFilterType.Up:
        for (var i = 0; i < filtered.Length; ++i)
          result[i] = (byte)(filtered[i] + (previousRow != null ? previousRow[i] : 0));
        break;
      case PngFilterType.Average:
        for (var i = 0; i < filtered.Length; ++i) {
          var left = i >= stride ? result[i - stride] : 0;
          var above = previousRow != null ? previousRow[i] : 0;
          result[i] = (byte)(filtered[i] + ((left + above) >> 1));
        }
        break;
      case PngFilterType.Paeth:
        for (var i = 0; i < filtered.Length; ++i) {
          var a = i >= stride ? result[i - stride] : 0;
          var b = previousRow != null ? previousRow[i] : 0;
          var c = i >= stride && previousRow != null ? previousRow[i - stride] : 0;
          var p = a + b - c;
          var pa = Math.Abs(p - a);
          var pb = Math.Abs(p - b);
          var pc = Math.Abs(p - c);
          result[i] = (byte)(filtered[i] + (pa <= pb && pa <= pc ? a : pb <= pc ? b : c));
        }
        break;
    }

    return result;
  }

  private static int _GetSamplesPerPixel(PngColorType colorType) => colorType switch {
    PngColorType.Grayscale => 1,
    PngColorType.GrayscaleAlpha => 2,
    PngColorType.RGB => 3,
    PngColorType.RGBA => 4,
    PngColorType.Palette => 1,
    _ => throw new ArgumentException($"Invalid color type: {colorType}")
  };
}
