using System;
using System.IO;
using FileFormat.Jpeg;

namespace FileFormat.Tiff;

/// <summary>Turns one directory's strips or tiles into contiguous rows of samples.</summary>
/// <remarks>
/// The result is what libtiff's scanline interface hands back, which is what this reader was built
/// on before it had its own decoder: rows of <c>ceil(width × samples × bits / 8)</c> bytes, samples
/// interleaved, multi-byte samples in little-endian order whatever the file's own, predictors undone.
/// Two things go further than that interface did, because what it returned there was of no use to
/// anything downstream: separate planes are interleaved, and YCbCr comes back as RGB.
/// <para/>
/// Sources: TIFF 6.0 (sections 3–8 for the baseline, 9 PackBits, 10 Modified Huffman, 13 LZW,
/// 14 differencing predictor, 15 tiles, 21 YCbCr, 22 JPEG as revised by TIFF Technical Note 2);
/// Adobe Photoshop TIFF Technical Notes (Deflate, compression 8 / 32946); Adobe TIFF Technical Note 3
/// (the floating-point predictor, value 3).
/// </remarks>
internal static class TiffImageDecoder {

  internal const ushort TagNewSubfileType = 254, TagFillOrder = 266, TagT4Options = 292, TagT6Options = 293,
    TagInkSet = 332, TagSampleFormat = 339, TagJpegTables = 347, TagYCbCrCoefficients = 529,
    TagYCbCrSubSampling = 530, TagReferenceBlackWhite = 532;

  internal const ushort CompressionCcittRle = 2, CompressionCcittT4 = 3, CompressionCcittT6 = 4,
    CompressionOldJpeg = 6, CompressionJpeg = 7, CompressionAdobeDeflate = 8, CompressionCcittRleWord = 32771,
    CompressionPixarDeflate = 32946, CompressionLzma = 34925, CompressionZstd = 50000;

  internal const ushort PhotometricSeparated = 5, PhotometricYCbCr = 6;

  private const ushort _PredictorFloatingPoint = 3;

  /// <summary>A directory's picture, decoded.</summary>
  /// <remarks><paramref name="SampleFormat"/> is the SampleFormat tag's value: 1 unsigned, 2 signed, 3 floating point.</remarks>
  internal readonly record struct Picture(
    int Width, int Height, int SamplesPerPixel, int BitsPerSample, ushort Photometric, byte[]? ColorMap,
    byte[] PixelData, int InkSet, int SampleFormat = 1);

  /// <summary>Decodes the picture a directory describes.</summary>
  /// <exception cref="InvalidDataException">The directory is incomplete, states more than the file holds, or uses a coding this does not read.</exception>
  public static Picture Decode(byte[] data, TiffDirectory directory) => Decode(data, directory, null);

  /// <summary>Decodes a rectangle of the picture a directory describes, reading only the strips or tiles it touches.</summary>
  /// <param name="data">The whole file.</param>
  /// <param name="directory">The directory to decode.</param>
  /// <param name="region">The rectangle to decode, in the directory's own pixels; <c>null</c> for all of it. It must lie inside the picture.</param>
  /// <exception cref="InvalidDataException">The directory is incomplete, states more than the file holds, or uses a coding this does not read.</exception>
  /// <exception cref="ArgumentOutOfRangeException">The region does not lie inside the picture, or does not start on a byte for pixels narrower than one.</exception>
  internal static Picture Decode(byte[] data, TiffDirectory directory, (int X, int Y, int Width, int Height)? region) {
    var width = directory.Get(TiffConstants.TagImageWidth, 0);
    var height = directory.Get(TiffConstants.TagImageLength, 0);
    if (!directory.Has(TiffConstants.TagImageWidth) || !directory.Has(TiffConstants.TagImageLength))
      throw new InvalidDataException("TIFF missing required width/height tags.");

    var samplesPerPixel = (int)directory.Get(TiffConstants.TagSamplesPerPixel, 1);
    var bitsPerSample = (int)directory.Get(TiffConstants.TagBitsPerSample, 1);
    var compression = (ushort)directory.Get(TiffConstants.TagCompression, TiffConstants.CompressionNone);
    var photometric = (ushort)directory.Get(TiffConstants.TagPhotometric, TiffConstants.PhotometricRgb);
    var planar = directory.Get(TiffConstants.TagPlanarConfig, TiffConstants.PlanarConfigContig);
    var predictor = directory.Get(TiffConstants.TagPredictor, TiffConstants.PredictorNone);
    var reverseBits = directory.Get(TagFillOrder, 1) == 2;
    var sampleFormat = (int)directory.Get(TagSampleFormat, 1);

    // The LogLuv encodings decode to floating point whatever the file states its samples to be, as
    // libtiff does when asked for SGILOGDATAFMT_FLOAT: luminance alone, or XYZ.
    var sgiLog = compression is TiffSgiLog.CompressionSgiLog or TiffSgiLog.CompressionSgiLog24;
    if (sgiLog) {
      if (photometric == TiffSgiLog.PhotometricLogL && samplesPerPixel == 1
          || photometric == TiffSgiLog.PhotometricLogLuv && samplesPerPixel == 3 && planar != 2) {
        bitsPerSample = 32;
        sampleFormat = 3;
      } else
        throw new InvalidDataException($"SGILOG needs photometric LogL with one sample or LogLuv with three, not photometric {photometric} with {samplesPerPixel}.");
    }

    if (samplesPerPixel is < 1 or > 16 || bitsPerSample is not (1 or 2 or 4 or 8 or 16 or 32 or 64))
      throw new InvalidDataException($"This TIFF states {samplesPerPixel} samples of {bitsPerSample} bits a pixel, which this does not read.");

    // No compression TIFF carries shrinks a picture two thousand times over, save a blank page, and
    // that is what the floor is for. A header stating more than that is a broken one, and believing
    // it allocated gigabytes for a file of a few hundred bytes.
    var stated = (width * samplesPerPixel * bitsPerSample + 7) / 8 * height;
    if (width <= 0 || height <= 0 || width > int.MaxValue / 8 || stated > Math.Max(data.Length * 2048L, 1L << 28))
      throw new InvalidDataException($"This TIFF states {width} x {height} pixels, more than its {data.Length} bytes can hold.");

    var w = (int)width;
    var h = (int)height;
    var (rx, ry, ow, oh) = region ?? (0, 0, w, h);
    if (rx < 0 || ry < 0 || ow <= 0 || oh <= 0 || rx > w - ow || ry > h - oh)
      throw new ArgumentOutOfRangeException(nameof(region), $"The region {rx},{ry} {ow} x {oh} does not lie inside the {w} x {h} picture.");
    var separate = planar == 2 && samplesPerPixel > 1;
    var planes = separate ? samplesPerPixel : 1;
    var chunkSamples = separate ? 1 : samplesPerPixel;

    // YCbCr stored without JPEG is packed in subsampled blocks and comes back as RGB; under JPEG the
    // decoder upsamples, so only the colour conversion is left. Either way it leaves here as RGB.
    var ycbcr = photometric == PhotometricYCbCr && samplesPerPixel == 3 && bitsPerSample == 8 && !separate;
    var subsampling = directory.GetAll(TagYCbCrSubSampling);
    var subH = ycbcr && compression != CompressionJpeg && subsampling is { Length: 2 } ? (int)subsampling[0] : 1;
    var subV = ycbcr && compression != CompressionJpeg && subsampling is { Length: 2 } ? (int)subsampling[1] : 1;
    if (subsampling == null && ycbcr && compression != CompressionJpeg)
      subH = subV = 2;
    if (subH is not (1 or 2 or 4) || subV is not (1 or 2 or 4))
      throw new InvalidDataException($"This TIFF states YCbCr subsampling {subH} x {subV}, which TIFF does not allow.");

    var tiled = directory.Has(TiffConstants.TagTileWidth) && directory.Has(TiffConstants.TagTileLength);
    long[]? offsets, counts;
    int chunkWidth, chunkHeight;
    if (tiled) {
      chunkWidth = (int)Math.Min(directory.Get(TiffConstants.TagTileWidth, 0), int.MaxValue);
      chunkHeight = (int)Math.Min(directory.Get(TiffConstants.TagTileLength, 0), int.MaxValue);
      offsets = directory.GetAll(TiffConstants.TagTileOffsets);
      counts = directory.GetAll(TiffConstants.TagTileByteCounts);
      if (chunkWidth <= 0 || chunkHeight <= 0 || (long)chunkWidth * chunkHeight > Math.Max(data.Length * 2048L, 1L << 28))
        throw new InvalidDataException("This TIFF's tile size is not one it can hold.");
    } else {
      chunkWidth = w;
      chunkHeight = (int)Math.Min(directory.Get(TiffConstants.TagRowsPerStrip, uint.MaxValue), h);
      if (chunkHeight <= 0)
        chunkHeight = h;
      offsets = directory.GetAll(TiffConstants.TagStripOffsets);
      counts = directory.GetAll(TiffConstants.TagStripByteCounts);
    }

    if (offsets == null || offsets.Length == 0)
      throw new InvalidDataException("This TIFF has no strip or tile offsets.");

    if (region != null && (long)rx * samplesPerPixel * bitsPerSample % 8 != 0)
      throw new ArgumentOutOfRangeException(nameof(region), "A region of pixels narrower than a byte must start on a byte.");

    var rowBytes = ((long)ow * samplesPerPixel * bitsPerSample + 7) / 8;
    var planeRowBytes = ((long)ow * bitsPerSample + 7) / 8;
    var pixels = new byte[rowBytes * oh];
    var planeBuffers = separate ? new byte[planes][] : null;
    if (planeBuffers != null)
      for (var p = 0; p < planes; ++p)
        planeBuffers[p] = new byte[planeRowBytes * oh];

    var across = (w + chunkWidth - 1) / chunkWidth;
    var down = (h + chunkHeight - 1) / chunkHeight;
    var chunkRowBytes = ((long)chunkWidth * chunkSamples * bitsPerSample + 7) / 8;
    var jpegTables = compression == CompressionJpeg ? directory.GetBytes(TagJpegTables) : null;

    // Only the strips or tiles the region touches are read.
    var firstDown = ry / chunkHeight;
    var lastDown = Math.Min(down - 1, (ry + oh - 1) / chunkHeight);
    var firstAcross = rx / chunkWidth;
    var lastAcross = Math.Min(across - 1, (rx + ow - 1) / chunkWidth);

    for (var plane = 0; plane < planes; ++plane)
    for (var cy = firstDown; cy <= lastDown; ++cy)
    for (var cx = firstAcross; cx <= lastAcross; ++cx) {
      var index = (plane * down + cy) * across + cx;
      if (index >= offsets.Length)
        throw new InvalidDataException($"This TIFF has {offsets.Length} strips or tiles where it needs {planes * down * across}.");

      var top = cy * chunkHeight;
      // A strip at the bottom holds only the rows that are left; a tile is always whole.
      var rows = tiled ? chunkHeight : Math.Min(chunkHeight, h - top);
      var raw = _Raw(data, offsets[index], counts != null && index < counts.Length ? counts[index] : -1);
      // libtiff's JBIG codec reverses the entity's bits exactly when FillOrder is 1, the default, so
      // that is how every JBIG TIFF it writes is stored: the opposite of every other compression.
      if (reverseBits != (compression == TiffImageCodecs.CompressionJbig))
        raw = _ReverseBits(raw);

      var expected = (int)(chunkRowBytes * rows);
      byte[] chunk;
      if (compression == CompressionJpeg)
        chunk = _DecodeJpeg(raw, jpegTables, chunkWidth, rows, chunkSamples, photometric, ycbcr);
      else if (sgiLog)
        chunk = TiffSgiLog.Decode(raw, chunkWidth, rows, photometric == TiffSgiLog.PhotometricLogL, compression == TiffSgiLog.CompressionSgiLog24);
      else if (compression == TiffPixarLog.Compression)
        chunk = TiffPixarLog.Decode(raw, chunkWidth, rows, chunkSamples, bitsPerSample, directory.IsBigEndian);
      else if (TiffImageCodecs.Handles(compression))
        // A picture codec hands back samples as they are, in the machine's order: no byte order or predictor to undo.
        chunk = TiffImageCodecs.Decode(compression, raw, chunkWidth, rows, chunkSamples, bitsPerSample, directory);
      else {
        // Subsampled YCbCr is stored in blocks, a different size from plain rows.
        var stored = ycbcr && (subH > 1 || subV > 1)
          ? (int)(((long)chunkWidth + subH - 1) / subH * ((rows + subV - 1) / subV) * (subH * subV + 2))
          : expected;
        chunk = _Decompress(raw, stored, compression, chunkWidth, rows, chunkSamples * bitsPerSample, directory);
        if (directory.IsBigEndian && bitsPerSample >= 16 && predictor != _PredictorFloatingPoint)
          _Swap(chunk, bitsPerSample / 8);

        if (predictor == TiffConstants.PredictorHorizontal)
          _UndoDifferencing(chunk, (int)chunkRowBytes, rows, chunkSamples, bitsPerSample);
        else if (predictor == _PredictorFloatingPoint)
          _UndoFloatingPoint(chunk, (int)chunkRowBytes, rows, chunkSamples, bitsPerSample);

        if (ycbcr)
          chunk = _YCbCrToRgb(chunk, chunkWidth, rows, subH, subV, directory);
      }

      var target = separate ? planeBuffers![plane] : pixels;
      var targetRowBytes = separate ? planeRowBytes : rowBytes;
      var bitsPerPixel = chunkSamples * bitsPerSample;
      // The part of the chunk inside both the picture and the region.
      var left = Math.Max(cx * chunkWidth, rx);
      var right = Math.Min(Math.Min(cx * chunkWidth + chunkWidth, w), rx + ow);
      var upper = Math.Max(top, ry);
      var lower = Math.Min(Math.Min(top + rows, h), ry + oh);
      if (right > left && lower > upper)
        _Place(chunk, (int)chunkRowBytes, left - cx * chunkWidth, upper - top, target, (int)targetRowBytes, left - rx, upper - ry,
          right - left, lower - upper, bitsPerPixel);
    }

    if (planeBuffers != null)
      _Interleave(planeBuffers, pixels, ow, oh, bitsPerSample);

    byte[]? colorMap = null;
    if (photometric == TiffConstants.PhotometricPalette && directory.GetAll(TiffConstants.TagColorMap) is { } map
        && bitsPerSample <= 16) {
      var entries = 1 << bitsPerSample;
      if (map.Length >= entries * 3) {
        ushort[] Channel(int at) {
          var channel = new ushort[entries];
          for (var i = 0; i < entries; ++i)
            channel[i] = (ushort)map[at + i];
          return channel;
        }

        colorMap = TiffReader.NarrowColorMap(Channel(0), Channel(entries), Channel(entries * 2), entries);
      }
    }

    // LogLuv decoded, or stored as floats outright (as tiffcp leaves it when it takes the compression
    // off), is XYZ; LogL is luminance.
    if (sgiLog || sampleFormat == 3 && bitsPerSample == 32 && photometric is TiffSgiLog.PhotometricLogL or TiffSgiLog.PhotometricLogLuv) {
      if (photometric == TiffSgiLog.PhotometricLogLuv && samplesPerPixel == 3) {
        TiffSgiLog.XyzToRgb(pixels);
        photometric = TiffConstants.PhotometricRgb;
      } else
        photometric = TiffConstants.PhotometricMinIsBlack;
    }

    return new(ow, oh, samplesPerPixel, bitsPerSample, ycbcr ? TiffConstants.PhotometricRgb : photometric, colorMap,
      pixels, (int)directory.Get(TagInkSet, 1), sampleFormat);
  }

  /// <summary>A strip's or tile's coded bytes, clamped to the file; a missing count runs to its end.</summary>
  private static byte[] _Raw(byte[] data, long offset, long count) {
    if (offset < 0 || offset >= data.Length)
      throw new InvalidDataException($"A strip or tile starts at {offset}, outside the file's {data.Length} bytes.");

    var available = data.Length - offset;
    var length = count < 0 ? available : Math.Min(count, available);
    return data.AsSpan((int)offset, (int)length).ToArray();
  }

  /// <summary>FillOrder 2 stores each byte's bits least significant first.</summary>
  private static byte[] _ReverseBits(byte[] data) {
    for (var i = 0; i < data.Length; ++i) {
      var b = data[i];
      b = (byte)((b >> 4) | (b << 4));
      b = (byte)(((b & 0xCC) >> 2) | ((b & 0x33) << 2));
      b = (byte)(((b & 0xAA) >> 1) | ((b & 0x55) << 1));
      data[i] = b;
    }

    return data;
  }

  private static byte[] _Decompress(byte[] raw, int expected, ushort compression, int width, int rows, int bitsPerPixel, TiffDirectory directory) {
    switch (compression) {
      case TiffConstants.CompressionNone:
        // Uncompressed data shorter than the strip is a truncated file, which libtiff refuses too.
        if (raw.Length < expected)
          throw new InvalidDataException($"This TIFF's strip or tile holds {raw.Length} bytes where {expected} are needed.");
        return raw.Length == expected ? raw : raw.AsSpan(0, expected).ToArray();

      case TiffConstants.CompressionPackBits:
        return PackBitsCompressor.Decompress(raw, expected);

      case TiffConstants.CompressionLzw:
        return TiffLzwCompressor.Decompress(raw, expected);

      case CompressionAdobeDeflate:
      case CompressionPixarDeflate:
        return TiffDeflateHelper.Decompress(raw, expected);

      // libtiff's LZMA is an .xz stream per strip; ZSTD a Zstandard frame per strip.
      case CompressionLzma:
        return FileFormat.Codecs.Lzma.XzCodec.Decompress(raw, expected);

      case CompressionZstd:
        return FileFormat.Codecs.Zstd.ZstdCodec.Decompress(raw, expected);

      case CompressionCcittRle:
      case CompressionCcittRleWord:
      case CompressionCcittT4:
      case CompressionCcittT6: {
        if (bitsPerPixel != 1)
          throw new InvalidDataException($"This TIFF codes {bitsPerPixel}-bit pixels with a bilevel fax coding.");

        var coding = compression switch {
          CompressionCcittRle => TiffFaxDecoder.Coding.Rle,
          CompressionCcittRleWord => TiffFaxDecoder.Coding.RleWord,
          CompressionCcittT4 => TiffFaxDecoder.Coding.T4,
          _ => TiffFaxDecoder.Coding.T6,
        };
        var twoDimensional = compression == CompressionCcittT4 && (directory.Get(TagT4Options, 0) & 1) != 0;
        if (compression == CompressionCcittT4 && (directory.Get(TagT4Options, 0) & 2) != 0
            || compression == CompressionCcittT6 && (directory.Get(TagT6Options, 0) & 2) != 0)
          throw new InvalidDataException("This TIFF uses the uncompressed mode of the fax coding, which this does not read.");

        return TiffFaxDecoder.Decode(raw, width, rows, coding, twoDimensional);
      }

      default:
        throw new InvalidDataException($"This TIFF's compression is {compression}, which is not one this reads.");
    }
  }

  /// <summary>Decodes a JPEG strip or tile (TIFF Technical Note 2) to interleaved samples.</summary>
  /// <remarks>
  /// The tables may live once in the JPEGTables tag rather than in every strip; that tag is a JPEG
  /// stream of its own holding only tables, so its body goes in front of the strip's. Samples are
  /// taken as the components stand, which is what TIFF means: the photometric tag, not a JFIF or
  /// Adobe marker, says what they are, and only YCbCr is converted.
  /// </remarks>
  private static byte[] _DecodeJpeg(byte[] raw, byte[]? tables, int width, int rows, int samples, ushort photometric, bool ycbcr) {
    if (raw.Length < 4 || raw[0] != 0xFF || raw[1] != 0xD8)
      throw new InvalidDataException("A JPEG-compressed TIFF strip does not start with a JPEG stream.");

    var stream = raw;
    if (tables is { Length: > 4 } && tables[0] == 0xFF && tables[1] == 0xD8) {
      // Tables without their EOI, then the strip without its SOI.
      var tableBody = tables.Length >= 2 && tables[^2] == 0xFF && tables[^1] == 0xD9 ? tables.Length - 2 : tables.Length;
      stream = new byte[tableBody + raw.Length - 2];
      tables.AsSpan(0, tableBody).CopyTo(stream);
      raw.AsSpan(2).CopyTo(stream.AsSpan(tableBody));
    }

    var decoded = JpegManagedDecoder.DecodeToPlanes(stream);
    if (decoded.Planes.Length != samples)
      throw new InvalidDataException($"A JPEG strip holds {decoded.Planes.Length} components where the TIFF states {samples}.");

    var output = new byte[(long)width * rows * samples];
    var copyWidth = Math.Min(width, decoded.Width);
    var copyRows = Math.Min(rows, decoded.Height);

    if (ycbcr) {
      var rgb = JpegColorConverter.YCbCrToRgb(decoded.Planes[0], decoded.Planes[1], decoded.Planes[2], decoded.Width, decoded.Height);
      for (var y = 0; y < copyRows; ++y)
        rgb.AsSpan(y * decoded.Width * 3, copyWidth * 3).CopyTo(output.AsSpan(y * width * 3));
      return output;
    }

    for (var y = 0; y < copyRows; ++y)
    for (var x = 0; x < copyWidth; ++x)
    for (var s = 0; s < samples; ++s)
      output[((long)y * width + x) * samples + s] = decoded.Planes[s][y * decoded.Width + x];

    return output;
  }

  /// <summary>Multi-byte samples into little-endian order.</summary>
  private static void _Swap(byte[] data, int bytes) {
    for (var i = 0; i + bytes <= data.Length; i += bytes)
      data.AsSpan(i, bytes).Reverse();
  }

  /// <summary>Undoes horizontal differencing (TIFF 6.0, section 14) on little-endian samples.</summary>
  private static void _UndoDifferencing(byte[] data, int rowBytes, int rows, int samples, int bitsPerSample) {
    if (bitsPerSample < 8)
      throw new InvalidDataException($"This TIFF applies the differencing predictor to {bitsPerSample}-bit samples, which it is not defined for.");

    var bytes = bitsPerSample / 8;
    for (var row = 0; row < rows; ++row) {
      var start = row * rowBytes;
      if (start + rowBytes > data.Length)
        return;

      var span = data.AsSpan(start, rowBytes);
      switch (bytes) {
        case 1:
          for (var i = samples; i < span.Length; ++i)
            span[i] += span[i - samples];
          break;
        case 2:
          for (var i = samples * 2; i + 1 < span.Length; i += 2) {
            var value = (ushort)((span[i] | span[i + 1] << 8) + (span[i - samples * 2] | span[i - samples * 2 + 1] << 8));
            span[i] = (byte)value;
            span[i + 1] = (byte)(value >> 8);
          }
          break;
        case 4:
          for (var i = samples * 4; i + 3 < span.Length; i += 4) {
            var value = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(span[i..])
                        + System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(span[(i - samples * 4)..]);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[i..], value);
          }
          break;
        default:
          for (var i = samples * 8; i + 7 < span.Length; i += 8) {
            var value = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(span[i..])
                        + System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(span[(i - samples * 8)..]);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(span[i..], value);
          }
          break;
      }
    }
  }

  /// <summary>Undoes the floating-point predictor (Adobe TIFF Technical Note 3).</summary>
  /// <remarks>
  /// The encoder splits each row into byte planes, most significant first, and differences the
  /// bytes of the whole row. Undoing that is accumulating the bytes, then gathering each value's
  /// bytes back from the planes, least significant first for the little-endian result.
  /// </remarks>
  private static void _UndoFloatingPoint(byte[] data, int rowBytes, int rows, int samples, int bitsPerSample) {
    var bytes = bitsPerSample / 8;
    if (bytes is not (2 or 4 or 8))
      throw new InvalidDataException($"This TIFF applies the floating-point predictor to {bitsPerSample}-bit samples.");

    var values = rowBytes / bytes;
    var scratch = new byte[rowBytes];
    for (var row = 0; row < rows; ++row) {
      var start = row * rowBytes;
      if (start + rowBytes > data.Length)
        return;

      var span = data.AsSpan(start, rowBytes);
      for (var i = samples; i < span.Length; ++i)
        span[i] += span[i - samples];

      span.CopyTo(scratch);
      for (var v = 0; v < values; ++v)
      for (var b = 0; b < bytes; ++b)
        span[v * bytes + b] = scratch[(bytes - b - 1) * values + v];
    }
  }

  /// <summary>Unpacks subsampled YCbCr blocks (TIFF 6.0, section 21) to RGB rows.</summary>
  /// <remarks>
  /// Each block is subH × subV luma samples, row by row, then one Cb and one Cr. The conversion uses
  /// the file's coefficients and reference black and white, defaulting to CCIR 601-1 and the full
  /// 0–255 range, which is equation 21's own default set.
  /// </remarks>
  private static byte[] _YCbCrToRgb(byte[] packed, int width, int rows, int subH, int subV, TiffDirectory directory) {
    var coefficients = directory.GetBytes(TagYCbCrCoefficients);
    double lr = 0.299, lg = 0.587, lb = 0.114;
    if (coefficients is { Length: 24 }) {
      lr = _Rational(coefficients, 0, directory.IsBigEndian);
      lg = _Rational(coefficients, 8, directory.IsBigEndian);
      lb = _Rational(coefficients, 16, directory.IsBigEndian);
    }

    var reference = directory.GetBytes(TagReferenceBlackWhite);
    double[] rbw = [0, 255, 128, 255, 128, 255];
    if (reference is { Length: 48 })
      for (var i = 0; i < 6; ++i)
        rbw[i] = _Rational(reference, i * 8, directory.IsBigEndian);

    var rgb = new byte[(long)width * rows * 3];
    var blocksAcross = (width + subH - 1) / subH;
    var blockBytes = subH * subV + 2;
    for (var by = 0; by * subV < rows; ++by)
    for (var bx = 0; bx < blocksAcross; ++bx) {
      var at = ((long)by * blocksAcross + bx) * blockBytes;
      if (at + blockBytes > packed.Length)
        return rgb;

      var cb = (packed[at + subH * subV] - rbw[2]) * 127 / (rbw[3] - rbw[2]);
      var cr = (packed[at + subH * subV + 1] - rbw[4]) * 127 / (rbw[5] - rbw[4]);
      for (var dy = 0; dy < subV; ++dy)
      for (var dx = 0; dx < subH; ++dx) {
        var x = bx * subH + dx;
        var y = by * subV + dy;
        if (x >= width || y >= rows)
          continue;

        var luma = (packed[at + dy * subH + dx] - rbw[0]) * 255 / (rbw[1] - rbw[0]);
        var red = cr * (2 - 2 * lr) + luma;
        var blue = cb * (2 - 2 * lb) + luma;
        var green = (luma - lb * blue - lr * red) / lg;
        var o = ((long)y * width + x) * 3;
        rgb[o] = _Clamp(red);
        rgb[o + 1] = _Clamp(green);
        rgb[o + 2] = _Clamp(blue);
      }
    }

    return rgb;
  }

  private static double _Rational(byte[] bytes, int at, bool be) {
    var span = bytes.AsSpan(at);
    var numerator = be ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(span) : System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(span);
    var denominator = be ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(span[4..]) : System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(span[4..]);
    return denominator == 0 ? 0 : (double)numerator / denominator;
  }

  private static byte _Clamp(double value) => (byte)Math.Min(Math.Max(Math.Round(value), 0), 255);

  /// <summary>Copies a decoded strip or tile into the picture, bit-exact for samples narrower than a byte.</summary>
  private static void _Place(byte[] chunk, int chunkRowBytes, int sourceLeft, int sourceTop, byte[] target, int targetRowBytes,
    int left, int top, int columns, int rows, int bitsPerPixel) {
    for (var r = 0; r < rows; ++r) {
      var source = (sourceTop + r) * chunkRowBytes;
      var destination = (top + r) * targetRowBytes;
      if (source >= chunk.Length)
        return;

      if (bitsPerPixel % 8 == 0) {
        var from = source + sourceLeft * bitsPerPixel / 8;
        if (from >= chunk.Length)
          return;
        var bytes = Math.Min(columns * bitsPerPixel / 8, chunk.Length - from);
        chunk.AsSpan(from, bytes).CopyTo(target.AsSpan(destination + left * bitsPerPixel / 8));
        continue;
      }

      var bits = columns * bitsPerPixel;
      var fromBit = (long)source * 8 + (long)sourceLeft * bitsPerPixel;
      var toBit = (long)destination * 8 + (long)left * bitsPerPixel;
      for (var i = 0; i < bits; ++i) {
        var s = fromBit + i;
        if ((s >> 3) >= chunk.Length)
          break;

        var bit = (chunk[s >> 3] >> (7 - (int)(s & 7))) & 1;
        var t = toBit + i;
        var mask = (byte)(0x80 >> (int)(t & 7));
        if (bit != 0)
          target[t >> 3] |= mask;
        else
          target[t >> 3] &= (byte)~mask;
      }
    }
  }

  /// <summary>Interleaves separately stored planes (PlanarConfiguration 2) into contiguous pixels.</summary>
  private static void _Interleave(byte[][] planes, byte[] pixels, int width, int height, int bitsPerSample) {
    var samples = planes.Length;
    if (bitsPerSample % 8 == 0) {
      var bytes = bitsPerSample / 8;
      for (long i = 0, count = (long)width * height; i < count; ++i)
      for (var s = 0; s < samples; ++s)
        planes[s].AsSpan((int)(i * bytes), bytes).CopyTo(pixels.AsSpan((int)((i * samples + s) * bytes)));
      return;
    }

    var planeRowBits = ((long)width * bitsPerSample + 7) / 8 * 8;
    var rowBits = ((long)width * samples * bitsPerSample + 7) / 8 * 8;
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
    for (var s = 0; s < samples; ++s)
    for (var b = 0; b < bitsPerSample; ++b) {
      var from = y * planeRowBits + (long)x * bitsPerSample + b;
      var to = y * rowBits + ((long)x * samples + s) * bitsPerSample + b;
      if (((planes[s][from >> 3] >> (7 - (int)(from & 7))) & 1) != 0)
        pixels[to >> 3] |= (byte)(0x80 >> (int)(to & 7));
    }
  }
}
