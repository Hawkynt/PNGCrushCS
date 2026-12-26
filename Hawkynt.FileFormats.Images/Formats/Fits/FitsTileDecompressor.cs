using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;

namespace FileFormat.Fits;

/// <summary>An image recovered from a tile-compressed BINTABLE.</summary>
/// <param name="Bitpix">The image's data type (ZBITPIX).</param>
/// <param name="Axes">The image axes (ZNAXISn).</param>
/// <param name="Keywords">The image header as an uncompressed file has it, structural keywords first.</param>
/// <param name="Data">The samples, big-endian, in FITS order.</param>
/// <param name="Compression">How the image was compressed.</param>
internal sealed record FitsDecompressedImage(FitsBitpix Bitpix, long[] Axes, List<FitsKeyword> Keywords, byte[] Data, FitsCompression Compression);

/// <summary>Reads the FITS tiled image compression convention: an image stored tile by tile in the rows of a BINTABLE.</summary>
/// <remarks>
/// Follows the tile compression convention (FITS registry, "Tiled Image Compression", Pence et al.)
/// and CFITSIO's <c>imcompress.c</c> (NASA licence, see THIRD-PARTY-NOTICE.Cfitsio.txt), from which
/// the decisions CFITSIO makes beyond the text are converted: which integer width each codec hands
/// back, the PLIO offset for unsigned 16-bit images, clipping of lossy HCOMPRESS output, the
/// fallback columns for tiles that could not be compressed, and the subtractive dither.
/// </remarks>
internal static class FitsTileDecompressor {

  /// <summary>The integer that marks an undefined pixel in a quantised floating-point tile.</summary>
  internal const int NullValue = -2147483647;

  /// <summary>The integer that marks an exact zero in a SUBTRACTIVE_DITHER_2 tile.</summary>
  internal const int ZeroValue = -2147483646;

  /// <summary>Whether an HDU is a tile-compressed image.</summary>
  internal static bool IsCompressedImage(IReadOnlyList<FitsKeyword> keywords, bool isPrimary)
    => !isPrimary
       && string.Equals(FitsKeywords.GetString(keywords, "XTENSION")?.Trim(), "BINTABLE", StringComparison.OrdinalIgnoreCase)
       && FitsKeywords.GetBool(keywords, "ZIMAGE");

  /// <summary>Decompresses the image of a tile-compressed BINTABLE HDU.</summary>
  internal static FitsDecompressedImage Decompress(IReadOnlyList<FitsKeyword> keywords, long[] axes, long parameterCount, byte[] data) {
    var table = FitsBinaryTable.Open(keywords, axes, parameterCount, data);
    var algorithm = _ParseAlgorithm(FitsKeywords.GetString(keywords, "ZCMPTYPE")
                                    ?? throw new InvalidDataException("Compressed FITS image has no ZCMPTYPE."));
    var bitpix = (FitsKeywords.GetLong(keywords, "ZBITPIX") ?? throw new InvalidDataException("Compressed FITS image has no ZBITPIX.")) switch {
      8 => FitsBitpix.UInt8,
      16 => FitsBitpix.Int16,
      32 => FitsBitpix.Int32,
      -32 => FitsBitpix.Float32,
      -64 => FitsBitpix.Float64,
      var other => throw new NotSupportedException($"Compressed FITS ZBITPIX {other} is not supported."),
    };
    var isFloat = bitpix is FitsBitpix.Float32 or FitsBitpix.Float64;

    var dimensions = FitsKeywords.GetLong(keywords, "ZNAXIS") ?? throw new InvalidDataException("Compressed FITS image has no ZNAXIS.");
    if (dimensions is < 1 or > 6)
      throw new InvalidDataException($"Compressed FITS ZNAXIS {dimensions} is out of range.");

    var size = new long[dimensions];
    var tile = new long[dimensions];
    var tilesPerAxis = new long[dimensions];
    long tileCount = 1, pixelCount = 1, tileCapacity = 1;
    for (var d = 0; d < dimensions; ++d) {
      size[d] = FitsKeywords.GetLong(keywords, $"ZNAXIS{d + 1}") ?? throw new InvalidDataException($"Compressed FITS image has no ZNAXIS{d + 1}.");
      tile[d] = FitsKeywords.GetLong(keywords, $"ZTILE{d + 1}") ?? (d == 0 ? size[0] : 1);
      if (size[d] < 1 || size[d] > int.MaxValue || tile[d] < 1)
        throw new InvalidDataException($"Compressed FITS ZNAXIS{d + 1} or ZTILE{d + 1} is out of range.");
      tile[d] = Math.Min(tile[d], size[d]);
      tilesPerAxis[d] = (size[d] - 1) / tile[d] + 1;
      tileCount = checked(tileCount * tilesPerAxis[d]);
      pixelCount = checked(pixelCount * size[d]);
      tileCapacity = checked(tileCapacity * tile[d]);
    }

    // The table must have exactly one row per tile, which also ties the image size to the payload
    // that was actually read before anything image-sized is allocated.
    if (tileCount != table.RowCount)
      throw new InvalidDataException($"Compressed FITS image needs {tileCount} tiles but the table has {table.RowCount} rows.");

    var bytesPerSample = FitsFile.BytesPerSample(bitpix);
    var outputBytes = checked(pixelCount * bytesPerSample);
    if (outputBytes > int.MaxValue || tileCapacity > int.MaxValue / 8)
      throw new NotSupportedException("Compressed FITS image exceeds the supported in-memory size.");

    var options = _ReadOptions(keywords, table, algorithm, bitpix, isFloat);
    var output = new byte[outputBytes];
    var tileValues = new long[tileCapacity];
    var tileShape = new int[dimensions];
    var origin = new long[dimensions];

    for (var row = 0; row < table.RowCount; ++row) {
      // The tile's origin and its size, clipped at the image's far edges.
      var index = (long)row;
      long length = 1;
      for (var d = 0; d < dimensions; ++d) {
        origin[d] = index % tilesPerAxis[d] * tile[d];
        index /= tilesPerAxis[d];
        tileShape[d] = (int)Math.Min(tile[d], size[d] - origin[d]);
        length *= tileShape[d];
      }

      var samples = _DecodeTile(table, row, (int)length, options, tileValues, bytesPerSample);
      _Place(output, samples, size, origin, tileShape, bytesPerSample);
    }

    var compression = new FitsCompression(algorithm) {
      TileWidth = (int)tile[0],
      TileHeight = dimensions > 1 ? (int)tile[1] : 1,
      RiceBlockSize = options.BlockSize,
      HcompressScale = options.HcompressScale,
      HcompressSmoothing = options.Smooth,
    };
    return new FitsDecompressedImage(bitpix, size, _RestoreHeader(keywords, bitpix, size, isFloat), output, compression);
  }

  private sealed record Options(
    FitsCompressionAlgorithm Algorithm,
    FitsBitpix Bitpix,
    bool IsFloat,
    bool Quantized,
    string QuantizeMethod,
    long DitherSeed,
    int BlockSize,
    int BytePix,
    float HcompressScale,
    bool Smooth,
    FitsBinaryTable.Column Compressed,
    FitsBinaryTable.Column? Uncompressed,
    FitsBinaryTable.Column? GzipCompressed,
    FitsBinaryTable.Column? ScaleColumn,
    FitsBinaryTable.Column? ZeroColumn,
    FitsBinaryTable.Column? BlankColumn,
    double Scale,
    double Zero,
    long? Blank,
    bool PlioUnsignedOffset);

  private static Options _ReadOptions(IReadOnlyList<FitsKeyword> keywords, FitsBinaryTable table, FitsCompressionAlgorithm algorithm, FitsBitpix bitpix, bool isFloat) {
    var compressed = table.Find("COMPRESSED_DATA") ?? throw new InvalidDataException("Compressed FITS image has no COMPRESSED_DATA column.");
    if (compressed.Descriptor == '\0')
      throw new InvalidDataException("COMPRESSED_DATA is not a variable-length array column.");

    var scaleColumn = table.Find("ZSCALE");
    var zeroColumn = table.Find("ZZERO");
    var blankColumn = table.Find("ZBLANK");

    // A floating-point image without ZSCALE and ZZERO columns was compressed losslessly whatever
    // ZQUANTIZ says; otherwise ZQUANTIZ picks the method, NO_DITHER when it is missing.
    var quantizeMethod = (FitsKeywords.GetString(keywords, "ZQUANTIZ") ?? "NO_DITHER").Trim().ToUpperInvariant();
    var quantized = isFloat && !(scaleColumn == null && zeroColumn == null) && quantizeMethod != "NONE";
    if (quantized && quantizeMethod is not ("NO_DITHER" or "SUBTRACTIVE_DITHER_1" or "SUBTRACTIVE_DITHER_2"))
      throw new NotSupportedException($"Compressed FITS quantisation method {quantizeMethod} is not supported.");

    var ditherSeed = FitsKeywords.GetLong(keywords, "ZDITHER0") ?? 1;
    if (quantized && quantizeMethod != "NO_DITHER" && ditherSeed is < 1 or > FitsDither.Count)
      throw new InvalidDataException($"Compressed FITS ZDITHER0 {ditherSeed} is outside 1 to {FitsDither.Count}.");

    var blockSize = 32;
    var bytePix = 4;
    var hcompressScale = 0f;
    var smooth = false;
    if (algorithm == FitsCompressionAlgorithm.Rice) {
      blockSize = (int)(_ParameterValue(keywords, "BLOCKSIZE", 1) ?? throw new InvalidDataException("RICE_1 image has no ZVAL1 block size."));
      // Very old files used ZVAL2 for NOISEBIT; there the pixel width is the default four bytes.
      var oldFormat = string.Equals(FitsKeywords.GetString(keywords, "ZNAME2")?.Trim(), "NOISEBIT", StringComparison.OrdinalIgnoreCase);
      bytePix = oldFormat ? 4 : (int)(_ParameterValue(keywords, "BYTEPIX", 2) ?? 4);
      if (blockSize < 16 && bytePix > 8)
        (blockSize, bytePix) = (bytePix, blockSize);
      if (blockSize < 1 || bytePix is not (1 or 2 or 4))
        throw new InvalidDataException($"RICE_1 block size {blockSize} or pixel width {bytePix} is invalid.");
    } else if (algorithm == FitsCompressionAlgorithm.Hcompress) {
      hcompressScale = (float)(FitsKeywords.GetDouble(keywords, "ZVAL1") ?? throw new InvalidDataException("HCOMPRESS_1 image has no ZVAL1 scale."));
      smooth = (FitsKeywords.GetLong(keywords, "ZVAL2") ?? 0) != 0;
    }

    var blankKeyword = FitsKeywords.GetLong(keywords, "ZBLANK") ?? (blankColumn == null ? FitsKeywords.GetLong(keywords, "BLANK") : null);
    var actualZero = FitsKeywords.GetDouble(keywords, "BZERO") ?? 0;

    return new Options(
      algorithm, bitpix, isFloat, quantized, quantizeMethod, ditherSeed, blockSize, bytePix, hcompressScale, smooth,
      compressed, table.Find("UNCOMPRESSED_DATA"), table.Find("GZIP_COMPRESSED_DATA"),
      scaleColumn, zeroColumn, blankColumn,
      FitsKeywords.GetDouble(keywords, "ZSCALE") ?? 1, FitsKeywords.GetDouble(keywords, "ZZERO") ?? 0,
      blankKeyword,
      algorithm == FitsCompressionAlgorithm.Plio && actualZero == 32768.0);
  }

  /// <summary>The value of the ZVALn whose ZNAMEn is <paramref name="name"/>, falling back to ZVAL<paramref name="position"/>.</summary>
  private static long? _ParameterValue(IReadOnlyList<FitsKeyword> keywords, string name, int position) {
    for (var i = 1; i <= 9; ++i)
      if (string.Equals(FitsKeywords.GetString(keywords, $"ZNAME{i}")?.Trim(), name, StringComparison.OrdinalIgnoreCase))
        return FitsKeywords.GetLong(keywords, $"ZVAL{i}");
    return FitsKeywords.GetLong(keywords, $"ZVAL{position}");
  }

  /// <summary>Decodes one tile to big-endian samples of the image's data type.</summary>
  private static byte[] _DecodeTile(FitsBinaryTable table, int row, int length, Options options, long[] values, int bytesPerSample) {
    var result = new byte[length * bytesPerSample];
    var compressed = table.ReadArray(options.Compressed, row, out var count);

    if (count == 0) {
      _DecodeFallback(table, row, length, options, result);
      return result;
    }

    var ints = values.AsSpan(0, length);
    var tileWidth = 4;
    byte[]? raw = null;
    switch (options.Algorithm) {
      case FitsCompressionAlgorithm.Rice:
        FitsRiceCodec.Decode(compressed, ints, options.BlockSize, options.BytePix);
        tileWidth = options.BytePix;
        break;

      case FitsCompressionAlgorithm.Hcompress: {
        if (options.Bitpix is FitsBitpix.UInt8 or FitsBitpix.Int16) {
          var decoded = FitsHcompressDecoder.Decode<int>(compressed, options.Smooth, length);
          for (var i = 0; i < length; ++i)
            ints[i] = decoded[i];
        } else {
          var decoded = FitsHcompressDecoder.Decode<long>(compressed, options.Smooth, length);
          for (var i = 0; i < length; ++i)
            ints[i] = (int)decoded[i];
        }
        break;
      }

      case FitsCompressionAlgorithm.Plio: {
        if (compressed.Length % 2 != 0)
          throw new InvalidDataException("PLIO_1 tile is not a whole number of 16-bit words.");
        var words = new short[compressed.Length / 2];
        for (var i = 0; i < words.Length; ++i)
          words[i] = BinaryPrimitives.ReadInt16BigEndian(compressed[(i * 2)..]);
        FitsPlioCodec.Decode(words, ints);
        if (options.PlioUnsignedOffset)
          for (var i = 0; i < length; ++i)
            ints[i] -= 32768;
        break;
      }

      case FitsCompressionAlgorithm.Gzip1 or FitsCompressionAlgorithm.Gzip2: {
        var bytes = _Gunzip(compressed, length * 8);
        var width = bytes.Length / Math.Max(length, 1);
        if (width * length != bytes.Length || width is not (1 or 2 or 4 or 8))
          throw new InvalidDataException("GZIP tile does not decompress to a whole number of pixels.");
        if (options.Algorithm == FitsCompressionAlgorithm.Gzip2 && width > 1)
          bytes = _Unshuffle(bytes, width);

        if (options.IsFloat && !options.Quantized) {
          if (width != bytesPerSample)
            throw new InvalidDataException("Lossless GZIP tile does not match the image's floating-point width.");
          raw = bytes;
          break;
        }

        tileWidth = width;
        for (var i = 0; i < length; ++i)
          ints[i] = width switch {
            1 => bytes[i],
            2 => BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(i * 2)),
            4 => BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(i * 4)),
            _ => throw new InvalidDataException("GZIP tile of an integer image holds eight-byte pixels."),
          };
        break;
      }

      case FitsCompressionAlgorithm.NoCompress: {
        if (compressed.Length != length * bytesPerSample)
          throw new InvalidDataException("NOCOMPRESS tile does not hold one sample per pixel.");
        compressed.CopyTo(result);
        return result;
      }

      default:
        throw new NotSupportedException($"Compressed FITS algorithm {options.Algorithm} is not supported.");
    }

    if (raw != null) {
      raw.CopyTo(result, 0);
      return result;
    }

    if (options.IsFloat && options.Quantized)
      _Unquantize(table, row, ints, options, tileWidth, result);
    else if (options.IsFloat)
      throw new InvalidDataException("A losslessly compressed floating-point image must use GZIP.");
    else
      _StoreIntegers(ints, options.Bitpix, result);

    return result;
  }

  /// <summary>Reads a tile that was stored uncompressed or gzipped beside the normal column.</summary>
  private static void _DecodeFallback(FitsBinaryTable table, int row, int length, Options options, byte[] result) {
    if (options.Uncompressed != null) {
      var cells = table.ReadArray(options.Uncompressed, row, out var count);
      if (count != length)
        throw new InvalidDataException("UNCOMPRESSED_DATA tile does not hold one value per pixel.");
      for (var i = 0; i < length; ++i) {
        var value = options.Uncompressed.Type switch {
          'B' => cells[i],
          'I' => BinaryPrimitives.ReadInt16BigEndian(cells[(i * 2)..]),
          'J' => BinaryPrimitives.ReadInt32BigEndian(cells[(i * 4)..]),
          'K' => BinaryPrimitives.ReadInt64BigEndian(cells[(i * 8)..]),
          'E' => BinaryPrimitives.ReadSingleBigEndian(cells[(i * 4)..]),
          'D' => BinaryPrimitives.ReadDoubleBigEndian(cells[(i * 8)..]),
          _ => throw new InvalidDataException($"UNCOMPRESSED_DATA has the unsupported type {options.Uncompressed.Type}."),
        };
        _StoreSample(result, i, options.Bitpix, value);
      }
      return;
    }

    if (options.GzipCompressed != null) {
      var compressed = table.ReadArray(options.GzipCompressed, row, out var count);
      if (count == 0)
        throw new InvalidDataException("Compressed FITS tile is empty in every data column.");
      if (!options.IsFloat)
        throw new InvalidDataException("GZIP_COMPRESSED_DATA tiles belong to floating-point images only.");
      var bytes = _Gunzip(compressed, result.Length);
      if (bytes.Length != result.Length)
        throw new InvalidDataException("GZIP_COMPRESSED_DATA tile does not hold one sample per pixel.");
      bytes.CopyTo(result, 0);
      return;
    }

    throw new InvalidDataException("Compressed FITS tile is empty and the table has no fallback column.");
  }

  private static void _Unquantize(FitsBinaryTable table, int row, ReadOnlySpan<long> ints, Options options, int tileWidth, byte[] result) {
    var scale = options.ScaleColumn != null ? table.ReadDouble(options.ScaleColumn, row) : options.Scale;
    var zero = options.ZeroColumn != null ? table.ReadDouble(options.ZeroColumn, row) : options.Zero;
    long? blank = options.BlankColumn != null ? (long)table.ReadDouble(options.BlankColumn, row) : options.Blank;

    // A null is compared at the width the tile came out in, as CFITSIO casts ZBLANK to it.
    if (blank.HasValue)
      blank = tileWidth switch { 1 => (byte)blank.Value, 2 => (short)blank.Value, _ => (int)blank.Value };

    var dither = options.QuantizeMethod != "NO_DITHER";
    var zeroMarker = tileWidth == 4 && options.QuantizeMethod == "SUBTRACTIVE_DITHER_2";
    var cursor = new FitsDither.Cursor(row + 1 + options.DitherSeed - 1);
    var single = options.Bitpix == FitsBitpix.Float32;
    for (var i = 0; i < ints.Length; ++i) {
      var value = ints[i];
      double sample;
      if (blank.HasValue && value == blank.Value) {
        // CFITSIO's null for floating point has every bit set.
        result.AsSpan(i * (single ? 4 : 8), single ? 4 : 8).Fill(0xFF);
        if (dither)
          cursor.Skip();
        continue;
      }

      if (!dither)
        sample = single ? (float)(value * scale + zero) : value * scale + zero;
      else if (zeroMarker && value == ZeroValue) {
        sample = 0.0;
        cursor.Skip();
      } else {
        var offset = (double)cursor.Next();
        sample = (value - offset + 0.5) * scale + zero;
        if (single)
          sample = (float)sample;
      }

      if (single)
        BinaryPrimitives.WriteSingleBigEndian(result.AsSpan(i * 4), (float)sample);
      else
        BinaryPrimitives.WriteDoubleBigEndian(result.AsSpan(i * 8), sample);
    }
  }

  /// <summary>Stores integer pixels at the image's width, clipping as CFITSIO's conversions do.</summary>
  private static void _StoreIntegers(ReadOnlySpan<long> ints, FitsBitpix bitpix, byte[] result) {
    for (var i = 0; i < ints.Length; ++i)
      _StoreSample(result, i, bitpix, ints[i]);
  }

  private static void _StoreSample(byte[] result, int index, FitsBitpix bitpix, double value) {
    switch (bitpix) {
      case FitsBitpix.UInt8:
        result[index] = (byte)Math.Clamp(value, byte.MinValue, byte.MaxValue);
        break;
      case FitsBitpix.Int16:
        BinaryPrimitives.WriteInt16BigEndian(result.AsSpan(index * 2), (short)Math.Clamp(value, short.MinValue, short.MaxValue));
        break;
      case FitsBitpix.Int32:
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(index * 4), (int)Math.Clamp(value, int.MinValue, int.MaxValue));
        break;
      case FitsBitpix.Float32:
        BinaryPrimitives.WriteSingleBigEndian(result.AsSpan(index * 4), (float)value);
        break;
      default:
        BinaryPrimitives.WriteDoubleBigEndian(result.AsSpan(index * 8), value);
        break;
    }
  }

  /// <summary>Copies a decoded tile into the image at its origin.</summary>
  private static void _Place(byte[] output, byte[] samples, long[] size, long[] origin, int[] shape, int bytesPerSample) {
    var dimensions = size.Length;
    var rowBytes = shape[0] * bytesPerSample;
    var rows = samples.Length / Math.Max(rowBytes, 1);
    var position = new long[dimensions];
    for (var r = 0; r < rows; ++r) {
      // Position of this tile row within the tile, along axes 2 and up.
      var rest = (long)r;
      for (var d = 1; d < dimensions; ++d) {
        position[d] = rest % shape[d];
        rest /= shape[d];
      }

      long target = 0;
      for (var d = dimensions - 1; d >= 0; --d)
        target = target * size[d] + origin[d] + (d == 0 ? 0 : position[d]);

      Buffer.BlockCopy(samples, r * rowBytes, output, checked((int)(target * bytesPerSample)), rowBytes);
    }
  }

  private static byte[] _Gunzip(ReadOnlySpan<byte> compressed, int maximum) {
    using var input = new MemoryStream(compressed.ToArray(), writable: false);
    Stream decoder = compressed.Length >= 2 && compressed[0] == 0x1F && compressed[1] == 0x8B
      ? new GZipStream(input, CompressionMode.Decompress)
      : new ZLibStream(input, CompressionMode.Decompress);
    using (decoder) {
      var buffer = new byte[maximum + 1];
      var total = 0;
      try {
        int read;
        while (total < buffer.Length && (read = decoder.Read(buffer, total, buffer.Length - total)) > 0)
          total += read;
      } catch (InvalidDataException) {
        throw;
      } catch (Exception exception) when (exception is IOException or NotSupportedException) {
        throw new InvalidDataException("GZIP tile is corrupt.", exception);
      }

      if (total > maximum)
        throw new InvalidDataException("GZIP tile decompresses to more than the tile holds.");
      return buffer.AsSpan(0, total).ToArray();
    }
  }

  /// <summary>Undoes GZIP_2's byte shuffle: all most significant bytes came first, then the next ones, and so on.</summary>
  private static byte[] _Unshuffle(byte[] shuffled, int width) {
    var count = shuffled.Length / width;
    var result = new byte[shuffled.Length];
    for (var b = 0; b < width; ++b)
      for (var i = 0; i < count; ++i)
        result[i * width + b] = shuffled[b * count + i];
    return result;
  }

  private static FitsCompressionAlgorithm _ParseAlgorithm(string name) => name.Trim().ToUpperInvariant() switch {
    "RICE_1" or "RICE_ONE" => FitsCompressionAlgorithm.Rice,
    "GZIP_1" => FitsCompressionAlgorithm.Gzip1,
    "GZIP_2" => FitsCompressionAlgorithm.Gzip2,
    "HCOMPRESS_1" => FitsCompressionAlgorithm.Hcompress,
    "PLIO_1" => FitsCompressionAlgorithm.Plio,
    "NOCOMPRESS" => FitsCompressionAlgorithm.NoCompress,
    var other => throw new NotSupportedException($"FITS tile compression {other} is not supported."),
  };

  /// <summary>The header of the uncompressed image: Z-prefixed structural keywords restored, table and compression keywords dropped.</summary>
  private static List<FitsKeyword> _RestoreHeader(IReadOnlyList<FitsKeyword> keywords, FitsBitpix bitpix, long[] size, bool isFloat) {
    var result = new List<FitsKeyword> {
      new("SIMPLE", "T", "conforms to FITS standard"),
      new("BITPIX", ((int)bitpix).ToString(CultureInfo.InvariantCulture), "array data type"),
      new("NAXIS", size.Length.ToString(CultureInfo.InvariantCulture), "number of array dimensions"),
    };
    for (var d = 0; d < size.Length; ++d)
      result.Add(new($"NAXIS{d + 1}", size[d].ToString(CultureInfo.InvariantCulture), null));

    foreach (var keyword in keywords) {
      var name = keyword.Name.ToUpperInvariant();
      if (name == "ZBLANK" && !isFloat) {
        result.Add(new("BLANK", keyword.Value, keyword.Comment));
        continue;
      }

      if (name == "ZEXTEND") {
        result.Add(new("EXTEND", keyword.Value, keyword.Comment));
        continue;
      }

      if (name == "EXTNAME" && string.Equals(keyword.Value?.Trim(), "COMPRESSED_IMAGE", StringComparison.OrdinalIgnoreCase))
        continue;
      if (_IsTableOrCompressionKeyword(name))
        continue;
      result.Add(keyword);
    }

    return result;
  }

  private static bool _IsTableOrCompressionKeyword(string name) {
    switch (name) {
      case "" or "END" or "XTENSION" or "BITPIX" or "NAXIS" or "PCOUNT" or "GCOUNT" or "TFIELDS" or "THEAP"
        or "ZIMAGE" or "ZCMPTYPE" or "ZBITPIX" or "ZNAXIS" or "ZQUANTIZ" or "ZDITHER0" or "ZSIMPLE" or "ZTENSION"
        or "ZBLOCKED" or "ZPCOUNT" or "ZGCOUNT" or "ZHECKSUM" or "ZDATASUM" or "CHECKSUM" or "DATASUM"
        or "ZSCALE" or "ZZERO" or "ZBLANK" or "ZMASKCMP":
        return true;
    }

    foreach (var prefix in (ReadOnlySpan<string>)["NAXIS", "TTYPE", "TFORM", "TUNIT", "TDIM", "TNULL", "TSCAL", "TZERO", "TDISP", "ZNAXIS", "ZTILE", "ZNAME", "ZVAL"])
      if (name.Length > prefix.Length && name.StartsWith(prefix, StringComparison.Ordinal) && char.IsAsciiDigit(name[prefix.Length]))
        return true;
    return false;
  }
}
