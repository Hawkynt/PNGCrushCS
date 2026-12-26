using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace FileFormat.Fits;

/// <summary>Writes an image as a FITS tile-compressed BINTABLE behind an empty primary HDU, the layout fpack produces.</summary>
/// <remarks>
/// The table keywords and the per-codec choices follow CFITSIO's <c>imcomp_init_table</c> and
/// <c>imcomp_compress_tile</c> (NASA licence, see THIRD-PARTY-NOTICE.Cfitsio.txt): RICE_1 codes
/// at the image's own sample width (BYTEPIX), GZIP_2 shuffles the bytes of the big-endian samples
/// by significance, PLIO_1 stores unsigned 16-bit images (BZERO = 32768) offset by 32768, and
/// HCOMPRESS_1 codes 8- and 16-bit tiles in 32-bit and 32-bit tiles in 64-bit arithmetic.
/// </remarks>
internal static class FitsTileCompressor {

  private const int _CARD = 80;
  private const int _BLOCK = 2880;

  /// <summary>Writes the file.</summary>
  /// <param name="bitpix">The data type of the samples.</param>
  /// <param name="axes">The image axes, fastest first.</param>
  /// <param name="keywords">The image header; structural keywords are replaced, the rest are carried over.</param>
  /// <param name="data">The samples, big-endian, in FITS order.</param>
  /// <param name="compression">How to compress.</param>
  internal static byte[] ToBytes(FitsBitpix bitpix, long[] axes, IReadOnlyList<FitsKeyword> keywords, byte[] data, FitsCompression compression) {
    ArgumentNullException.ThrowIfNull(compression);
    var algorithm = compression.Algorithm;
    var isFloat = bitpix is FitsBitpix.Float32 or FitsBitpix.Float64;
    if (isFloat && algorithm is not (FitsCompressionAlgorithm.Gzip1 or FitsCompressionAlgorithm.Gzip2))
      throw new NotSupportedException($"Floating-point FITS images are written losslessly with GZIP only, not {algorithm}; quantisation is not implemented.");
    if (algorithm == FitsCompressionAlgorithm.NoCompress)
      throw new NotSupportedException("NOCOMPRESS is read only: CFITSIO cannot read such tiles back.");
    if (algorithm == FitsCompressionAlgorithm.Hcompress && compression.HcompressScale != 0)
      throw new NotSupportedException("Only lossless HCOMPRESS_1 (scale 0) is written.");
    if (axes.Length is < 1 or > 6)
      throw new NotSupportedException("Compressed FITS images have one to six axes.");

    var bytesPerSample = FitsFile.BytesPerSample(bitpix);
    long pixelCount = 1;
    foreach (var axis in axes) {
      if (axis < 1)
        throw new InvalidDataException("Compressed FITS image axes must be positive.");
      pixelCount = checked(pixelCount * axis);
    }
    if (data.LongLength < pixelCount * bytesPerSample)
      throw new InvalidDataException("FITS image data is shorter than its axes require.");

    var tile = new long[axes.Length];
    for (var d = 0; d < axes.Length; ++d)
      tile[d] = 1;
    tile[0] = compression.TileWidth > 0 ? Math.Min(compression.TileWidth, axes[0]) : axes[0];
    if (axes.Length > 1)
      tile[1] = Math.Min(axes[1], compression.TileHeight > 0 ? compression.TileHeight : algorithm == FitsCompressionAlgorithm.Hcompress ? 16 : 1);
    if (algorithm == FitsCompressionAlgorithm.Hcompress && (axes.Length < 2 || tile[0] < 4 || tile[1] < 4))
      throw new NotSupportedException("HCOMPRESS_1 needs two-dimensional tiles of at least 4x4 pixels.");

    var plioOffset = algorithm == FitsCompressionAlgorithm.Plio && bitpix == FitsBitpix.Int16
                     && FitsKeywords.GetDouble(keywords, "BZERO") == 32768.0;

    var tilesPerAxis = new long[axes.Length];
    long tileCount = 1;
    for (var d = 0; d < axes.Length; ++d) {
      tilesPerAxis[d] = (axes[d] - 1) / tile[d] + 1;
      tileCount = checked(tileCount * tilesPerAxis[d]);
    }

    var heap = new MemoryStream();
    var descriptors = new (long Count, long Offset)[tileCount];
    var origin = new long[axes.Length];
    var shape = new int[axes.Length];
    long longest = 0;
    for (var row = 0L; row < tileCount; ++row) {
      var index = row;
      long length = 1;
      for (var d = 0; d < axes.Length; ++d) {
        origin[d] = index % tilesPerAxis[d] * tile[d];
        index /= tilesPerAxis[d];
        shape[d] = (int)Math.Min(tile[d], axes[d] - origin[d]);
        length *= shape[d];
      }

      var samples = _Gather(data, axes, origin, shape, bytesPerSample, checked((int)length));
      var (bytes, count) = _CompressTile(samples, (int)length, bitpix, compression, plioOffset, shape);
      descriptors[row] = (count, heap.Length);
      heap.Write(bytes);
      longest = Math.Max(longest, count);
    }

    var useQ = heap.Length > int.MaxValue;
    var elementType = algorithm == FitsCompressionAlgorithm.Plio ? 'I' : 'B';
    var descriptorBytes = useQ ? 16 : 8;

    var cards = new List<string> {
      _Card("XTENSION", "'BINTABLE'", "binary table extension"),
      _Card("BITPIX", "8", "8-bit bytes"),
      _Card("NAXIS", "2", "2-dimensional binary table"),
      _Card("NAXIS1", descriptorBytes.ToString(CultureInfo.InvariantCulture), "width of table in bytes"),
      _Card("NAXIS2", tileCount.ToString(CultureInfo.InvariantCulture), "number of rows in table"),
      _Card("PCOUNT", heap.Length.ToString(CultureInfo.InvariantCulture), "size of special data area"),
      _Card("GCOUNT", "1", "one data group (required keyword)"),
      _Card("TFIELDS", "1", "number of fields in each row"),
      _Card("TTYPE1", "'COMPRESSED_DATA'", "label for field   1"),
      _Card("TFORM1", $"'1{(useQ ? 'Q' : 'P')}{elementType}({longest})'", "data format of field: variable length array"),
      _Card("ZIMAGE", "T", "extension contains compressed image"),
    };
    for (var d = 0; d < axes.Length; ++d)
      cards.Add(_Card($"ZTILE{d + 1}", tile[d].ToString(CultureInfo.InvariantCulture), "size of tiles to be compressed"));
    cards.Add(_Card("ZCMPTYPE", $"'{_AlgorithmName(algorithm)}'", "compression algorithm"));
    switch (algorithm) {
      case FitsCompressionAlgorithm.Rice:
        cards.Add(_Card("ZNAME1", "'BLOCKSIZE'", "compression block size"));
        cards.Add(_Card("ZVAL1", compression.RiceBlockSize.ToString(CultureInfo.InvariantCulture), "pixels per block"));
        cards.Add(_Card("ZNAME2", "'BYTEPIX'", "bytes per pixel (1, 2, 4, or 8)"));
        cards.Add(_Card("ZVAL2", bytesPerSample.ToString(CultureInfo.InvariantCulture), "bytes per pixel (1, 2, 4, or 8)"));
        break;
      case FitsCompressionAlgorithm.Hcompress:
        cards.Add(_Card("ZNAME1", "'SCALE'", "HCOMPRESS scale factor"));
        cards.Add(_Card("ZVAL1", "0", "HCOMPRESS scale factor"));
        cards.Add(_Card("ZNAME2", "'SMOOTH'", "HCOMPRESS smooth option"));
        cards.Add(_Card("ZVAL2", compression.HcompressSmoothing ? "1" : "0", "HCOMPRESS smooth option"));
        break;
    }
    if (isFloat)
      cards.Add(_Card("ZQUANTIZ", "'NONE'", "Lossless compression without quantization"));
    if (FitsKeywords.Find(keywords, "EXTNAME") == null)
      cards.Add(_Card("EXTNAME", "'COMPRESSED_IMAGE'", null));
    cards.Add(_Card("ZSIMPLE", "T", "file does conform to FITS standard"));
    cards.Add(_Card("ZBITPIX", ((int)bitpix).ToString(CultureInfo.InvariantCulture), "number of bits per data pixel"));
    cards.Add(_Card("ZNAXIS", axes.Length.ToString(CultureInfo.InvariantCulture), "number of data axes"));
    for (var d = 0; d < axes.Length; ++d)
      cards.Add(_Card($"ZNAXIS{d + 1}", axes[d].ToString(CultureInfo.InvariantCulture), "length of data axis"));
    cards.Add(_Card("ZEXTEND", "T", "FITS dataset may contain extensions"));

    foreach (var keyword in keywords)
      if (!_IsReplaced(keyword.Name))
        cards.Add(_Card(keyword.Name, _Quote(keyword.Value), keyword.Comment));

    using var output = new MemoryStream();
    _WriteHeader(output, [
      _Card("SIMPLE", "T", "file does conform to FITS standard"),
      _Card("BITPIX", "8", "number of bits per data pixel"),
      _Card("NAXIS", "0", "number of data axes"),
      _Card("EXTEND", "T", "FITS dataset may contain extensions"),
    ]);
    _WriteHeader(output, cards);

    var table = new byte[checked(tileCount * descriptorBytes)];
    for (var row = 0; row < tileCount; ++row) {
      var cell = table.AsSpan(row * descriptorBytes);
      if (useQ) {
        BinaryPrimitives.WriteInt64BigEndian(cell, descriptors[row].Count);
        BinaryPrimitives.WriteInt64BigEndian(cell[8..], descriptors[row].Offset);
      } else {
        BinaryPrimitives.WriteInt32BigEndian(cell, (int)descriptors[row].Count);
        BinaryPrimitives.WriteInt32BigEndian(cell[4..], (int)descriptors[row].Offset);
      }
    }

    output.Write(table);
    heap.Position = 0;
    heap.CopyTo(output);
    var dataLength = table.LongLength + heap.Length;
    var padding = (int)((_BLOCK - dataLength % _BLOCK) % _BLOCK);
    output.Write(new byte[padding]);
    return output.ToArray();
  }

  private static (byte[] Bytes, long Count) _CompressTile(byte[] samples, int length, FitsBitpix bitpix, FitsCompression compression, bool plioOffset, int[] shape) {
    var bytesPerSample = FitsFile.BytesPerSample(bitpix);
    switch (compression.Algorithm) {
      case FitsCompressionAlgorithm.Gzip1 or FitsCompressionAlgorithm.Gzip2: {
        var bytes = compression.Algorithm == FitsCompressionAlgorithm.Gzip2 && bytesPerSample > 1
          ? _Shuffle(samples, bytesPerSample)
          : samples;
        var packed = _Gzip(bytes);
        return (packed, packed.Length);
      }

      case FitsCompressionAlgorithm.Rice: {
        var packed = FitsRiceCodec.Encode(_Integers(samples, length, bitpix), compression.RiceBlockSize, bytesPerSample);
        return (packed, packed.Length);
      }

      case FitsCompressionAlgorithm.Plio: {
        var values = _Integers(samples, length, bitpix);
        if (plioOffset)
          for (var i = 0; i < values.Length; ++i)
            values[i] += 32768;
        var words = FitsPlioCodec.Encode(values);
        var packed = new byte[words.Length * 2];
        for (var i = 0; i < words.Length; ++i)
          BinaryPrimitives.WriteInt16BigEndian(packed.AsSpan(i * 2), words[i]);
        return (packed, words.Length);
      }

      case FitsCompressionAlgorithm.Hcompress: {
        var values = _Integers(samples, length, bitpix);
        var packed = bitpix == FitsBitpix.Int32
          ? FitsHcompressEncoder.Encode<long>(values, shape[1], shape[0])
          : FitsHcompressEncoder.Encode<int>(values, shape[1], shape[0]);
        return (packed, packed.Length);
      }

      default:
        throw new NotSupportedException($"FITS tile compression {compression.Algorithm} cannot be written.");
    }
  }

  private static long[] _Integers(byte[] samples, int length, FitsBitpix bitpix) {
    var values = new long[length];
    for (var i = 0; i < length; ++i)
      values[i] = bitpix switch {
        FitsBitpix.UInt8 => samples[i],
        FitsBitpix.Int16 => BinaryPrimitives.ReadInt16BigEndian(samples.AsSpan(i * 2)),
        _ => BinaryPrimitives.ReadInt32BigEndian(samples.AsSpan(i * 4)),
      };
    return values;
  }

  /// <summary>Copies one tile out of the image, rows of axis 1 in order.</summary>
  private static byte[] _Gather(byte[] data, long[] axes, long[] origin, int[] shape, int bytesPerSample, int length) {
    var result = new byte[length * bytesPerSample];
    var rowBytes = shape[0] * bytesPerSample;
    var rows = length / shape[0];
    for (var r = 0; r < rows; ++r) {
      var rest = (long)r;
      long source = 0;
      var position = new long[axes.Length];
      for (var d = 1; d < axes.Length; ++d) {
        position[d] = rest % shape[d];
        rest /= shape[d];
      }
      for (var d = axes.Length - 1; d >= 0; --d)
        source = source * axes[d] + origin[d] + (d == 0 ? 0 : position[d]);
      Buffer.BlockCopy(data, checked((int)(source * bytesPerSample)), result, r * rowBytes, rowBytes);
    }
    return result;
  }

  private static byte[] _Shuffle(byte[] samples, int width) {
    var count = samples.Length / width;
    var result = new byte[samples.Length];
    for (var i = 0; i < count; ++i)
      for (var b = 0; b < width; ++b)
        result[b * count + i] = samples[i * width + b];
    return result;
  }

  private static byte[] _Gzip(byte[] bytes) {
    using var output = new MemoryStream();
    using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
      gzip.Write(bytes);
    return output.ToArray();
  }

  private static string _AlgorithmName(FitsCompressionAlgorithm algorithm) => algorithm switch {
    FitsCompressionAlgorithm.Rice => "RICE_1",
    FitsCompressionAlgorithm.Gzip1 => "GZIP_1",
    FitsCompressionAlgorithm.Gzip2 => "GZIP_2",
    FitsCompressionAlgorithm.Hcompress => "HCOMPRESS_1",
    FitsCompressionAlgorithm.Plio => "PLIO_1",
    _ => "NOCOMPRESS",
  };

  /// <summary>Keywords the compressed table writes itself, or that would be wrong after compression.</summary>
  private static bool _IsReplaced(string name) {
    var upper = name.ToUpperInvariant();
    if (upper is "" or "END" or "SIMPLE" or "XTENSION" or "BITPIX" or "NAXIS" or "EXTEND" or "PCOUNT" or "GCOUNT"
        or "CHECKSUM" or "DATASUM" or "ZIMAGE" or "ZCMPTYPE" or "ZBITPIX" or "ZNAXIS" or "ZSIMPLE" or "ZEXTEND"
        or "ZQUANTIZ" or "ZDITHER0" or "TFIELDS" or "THEAP")
      return true;
    foreach (var prefix in (ReadOnlySpan<string>)["NAXIS", "ZNAXIS", "ZTILE", "ZNAME", "ZVAL", "TTYPE", "TFORM"])
      if (upper.Length > prefix.Length && upper.StartsWith(prefix, StringComparison.Ordinal) && char.IsAsciiDigit(upper[prefix.Length]))
        return true;
    return false;
  }

  /// <summary>
  /// Puts a keyword value back in the form a header needs. The header parser hands strings over
  /// without their quotes, so anything that is not a number or a logical is quoted again.
  /// </summary>
  private static string? _Quote(string? value) {
    if (value == null)
      return null;
    var trimmed = value.Trim();
    if (trimmed is "T" or "F" || trimmed.StartsWith('(')
        || double.TryParse(trimmed.Replace('D', 'E'), NumberStyles.Float, CultureInfo.InvariantCulture, out _))
      return trimmed;
    return "'" + value.Replace("'", "''") + "'";
  }

  private static string _Card(string name, string? value, string? comment) {
    var text = (name.Length > 8 ? name[..8] : name).PadRight(8);
    if (value != null) {
      text += "= " + (value.StartsWith('\'') ? value.PadRight(20) : value.PadLeft(20));
      if (!string.IsNullOrEmpty(comment))
        text += " / " + comment;
    }
    return text.Length < _CARD ? text.PadRight(_CARD) : text[.._CARD];
  }

  private static void _WriteHeader(Stream output, List<string> cards) {
    cards.Add("END".PadRight(_CARD));
    var length = (cards.Count * _CARD + _BLOCK - 1) / _BLOCK * _BLOCK;
    var header = new byte[length];
    Array.Fill(header, (byte)' ');
    for (var i = 0; i < cards.Count; ++i)
      Encoding.ASCII.GetBytes(cards[i], header.AsSpan(i * _CARD, _CARD));
    output.Write(header);
  }
}
