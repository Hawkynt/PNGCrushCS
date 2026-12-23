using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.CameraRaw;
using FileFormat.Core;
using FileFormat.Jpeg;
using FileFormat.Gpr;
using FileFormat.JpegXl;

namespace FileFormat.Dng;

/// <summary>What a DNG says about its raw image beyond the samples: the stages the opcodes act on and the crop.</summary>
internal sealed record DngRawInfo(
  CameraRawSensor Sensor,
  int Compression,
  int ActiveLeft, int ActiveTop, int ActiveWidth, int ActiveHeight,
  double CropLeft, double CropTop, double CropWidth, double CropHeight,
  byte[] OpcodeList1, byte[] OpcodeList2, byte[] OpcodeList3,
  string ProfileName);

/// <summary>Finds a DNG's raw image and decodes it to the level LibRaw's <c>raw_image</c> holds.</summary>
/// <remarks>
/// <para>
/// The samples come out as the file stores them, passed through the LinearizationTable where one is
/// given — which is what the DNG specification calls stage 1 linearised and what LibRaw keeps in
/// <c>raw_image</c> — with no black level taken off. Every compression DNG defines is undone:
/// uncompressed at any bit depth, lossless JPEG (7) in strips or tiles with one to four interleaved
/// components, Deflate (8) with the integer horizontal predictors (2, 34892, 34893) and the
/// floating-point ones (3, 34894, 34895) at 16, 24 and 32 bits, lossy JPEG (34892, DNG 1.4) and
/// JPEG XL (52546, DNG 1.7).
/// </para>
/// <para>
/// Floating-point data (HDR merges) has no integer raw level, so it is brought onto 16 bits against
/// its white level: the white level becomes 65535 and the black level is scaled with it. Values
/// brighter than the white level, which an HDR merge may hold, clip there.
/// </para>
/// <para>
/// Sourcing: rung 3, the Adobe DNG Specification 1.7.1.0 (tag semantics, predictors, stage order);
/// the integer and floating-point predictors follow TIFF Technical Note 3 as the DNG specification
/// cites it. Verified sample for sample against LibRaw on Adobe DNG Converter, Pentax, Google and
/// Apple files.
/// </para>
/// </remarks>
internal static class DngRawDecoder {

  private const int _PhotometricCfa = 32803;
  private const int _PhotometricLinearRaw = 34892;

  internal const int CompressionNone = 1;
  internal const int CompressionLosslessJpeg = 7;
  internal const int CompressionDeflate = 8;
  internal const int CompressionVc5 = 9;
  internal const int CompressionAdobeDeflate = 32946;
  internal const int CompressionLossyJpeg = 34892;
  internal const int CompressionJpegXl = 52546;

  /// <summary>More samples than any sensor holds; a header claiming more is refused before allocating.</summary>
  private const long _MaxSamples = 1L << 30;

  /// <summary>The directory holding the main raw image, or null where the DNG holds none.</summary>
  internal static DngDirectory? FindRaw(System.Collections.Generic.List<DngDirectory> directories)
    => directories
      .Where(static d => d.UInt(DngDirectory.TagNewSubFileType) == 0
                         && d.UInt(DngDirectory.TagPhotometric) is _PhotometricCfa or _PhotometricLinearRaw
                         && d.UInt(DngDirectory.TagImageWidth) > 0 && d.UInt(DngDirectory.TagImageLength) > 0)
      .OrderByDescending(static d => (long)d.UInt(DngDirectory.TagImageWidth) * d.UInt(DngDirectory.TagImageLength))
      .FirstOrDefault();

  /// <summary>Reads the raw image's description and, unless <paramref name="headerOnly"/>, its samples.</summary>
  /// <exception cref="InvalidDataException">Truncated, corrupt, or an impossible geometry.</exception>
  /// <exception cref="NotSupportedException">A layout or compression the specification defines but this reader refuses by name.</exception>
  internal static DngRawInfo Decode(byte[] data, System.Collections.Generic.List<DngDirectory> directories, DngDirectory raw, bool headerOnly) {
    var root = directories[0];
    var width = (int)raw.UInt(DngDirectory.TagImageWidth);
    var height = (int)raw.UInt(DngDirectory.TagImageLength);
    var spp = (int)raw.UInt(DngDirectory.TagSamplesPerPixel, 1);
    var bps = (int)raw.UInt(DngDirectory.TagBitsPerSample, 1);
    var compression = (int)raw.UInt(DngDirectory.TagCompression, 1);
    var photometric = (int)raw.UInt(DngDirectory.TagPhotometric);
    var sampleFormat = (int)raw.UInt(DngDirectory.TagSampleFormat, 1);

    if (spp is < 1 or > 4)
      throw new InvalidDataException($"DNG raw image states {spp} samples per pixel.");
    if (bps is < 1 or > 32)
      throw new InvalidDataException($"DNG raw image states {bps} bits per sample.");
    if (width <= 0 || height <= 0 || (long)width * height * spp > _MaxSamples)
      throw new InvalidDataException($"DNG raw image of {width}x{height}x{spp} is larger than any sensor.");
    if (photometric == _PhotometricCfa && spp != 1)
      throw new NotSupportedException($"A colour-filter DNG with {spp} samples per pixel is not supported.");

    var isFloat = sampleFormat == 3;

    // --- Colour filter ----------------------------------------------------------------------
    byte[] cfa = [];
    int cfaWidth = 0, cfaHeight = 0;
    if (photometric == _PhotometricCfa) {
      if (raw.UInt(DngDirectory.TagCfaLayout, 1) != 1)
        throw new NotSupportedException($"DNG CFALayout {raw.UInt(DngDirectory.TagCfaLayout)} (staggered photosites) is not supported; only the rectangular layout is.");

      var dims = raw.UInts(DngDirectory.TagCfaRepeatPatternDim);
      cfaHeight = dims.Length >= 2 ? (int)dims[0] : 2;
      cfaWidth = dims.Length >= 2 ? (int)dims[1] : 2;
      var pattern = raw.Bytes(DngDirectory.TagCfaPattern);
      if (cfaWidth is < 1 or > 16 || cfaHeight is < 1 or > 16 || pattern.Length < cfaWidth * cfaHeight)
        throw new InvalidDataException("DNG colour filter pattern is missing or does not match its repeat dimensions.");

      var planes = raw.Bytes(DngDirectory.TagCfaPlaneColor);
      if (planes.Length == 0)
        planes = [0, 1, 2];

      cfa = new byte[cfaWidth * cfaHeight];
      for (var i = 0; i < cfa.Length; ++i) {
        var plane = pattern[i];
        var color = plane < planes.Length ? planes[plane] : plane;
        if (color > 2)
          throw new NotSupportedException($"DNG colour filter colour {color} (cyan/magenta/yellow/white) is not supported; only red, green and blue filters are.");
        cfa[i] = color;
      }
    }

    // --- Levels -------------------------------------------------------------------------------
    var linearization = raw.UInts(DngDirectory.TagLinearizationTable);
    var whiteLevels = raw.Doubles(DngDirectory.TagWhiteLevel);
    var white = whiteLevels.Length > 0
      ? whiteLevels.Max()
      : isFloat ? 1.0 : linearization.Length > 0 ? linearization.Max() : (1L << Math.Min(bps, 16)) - 1;

    var repeat = raw.UInts(DngDirectory.TagBlackLevelRepeatDim);
    var blackRows = repeat.Length >= 2 ? Math.Max(1, (int)repeat[0]) : 1;
    var blackCols = repeat.Length >= 2 ? Math.Max(1, (int)repeat[1]) : 1;
    var blackValues = raw.Doubles(DngDirectory.TagBlackLevel);
    var deltaH = raw.Doubles(DngDirectory.TagBlackLevelDeltaH);
    var deltaV = raw.Doubles(DngDirectory.TagBlackLevelDeltaV);

    // Floating-point data is brought onto 16 bits against its white level, and every level with it.
    var scale = isFloat ? 65535.0 / (white > 0 ? white : 1.0) : 1.0;
    int[] black;
    if (blackValues.Length == 0)
      black = [0];
    else if (spp > 1)
      black = Enumerable.Range(0, spp).Select(i => (int)Math.Round(blackValues[Math.Min(i, blackValues.Length - 1)] * scale)).ToArray();
    else
      black = blackValues.Take(blackRows * blackCols).Select(v => (int)Math.Round(v * scale)).ToArray();

    // --- Geometry -------------------------------------------------------------------------------
    var active = raw.UInts(DngDirectory.TagActiveArea);
    int activeTop = 0, activeLeft = 0, activeWidth = width, activeHeight = height;
    if (active.Length >= 4 && active[2] > active[0] && active[3] > active[1] && active[2] <= height && active[3] <= width) {
      activeTop = (int)active[0];
      activeLeft = (int)active[1];
      activeHeight = (int)(active[2] - active[0]);
      activeWidth = (int)(active[3] - active[1]);
    }

    var cropOrigin = raw.Doubles(DngDirectory.TagDefaultCropOrigin);
    var cropSize = raw.Doubles(DngDirectory.TagDefaultCropSize);
    double cropLeft = 0, cropTop = 0, cropWidth = activeWidth, cropHeight = activeHeight;
    if (cropOrigin.Length >= 2 && cropSize.Length >= 2 && cropSize[0] > 0 && cropSize[1] > 0
        && cropOrigin[0] + cropSize[0] <= activeWidth + 0.5 && cropOrigin[1] + cropSize[1] <= activeHeight + 0.5) {
      (cropLeft, cropTop, cropWidth, cropHeight) = (cropOrigin[0], cropOrigin[1], cropSize[0], cropSize[1]);
    }

    // --- Colour ---------------------------------------------------------------------------------
    var neutral = raw.Has(DngDirectory.TagAsShotNeutral) ? raw.Doubles(DngDirectory.TagAsShotNeutral) : root.Doubles(DngDirectory.TagAsShotNeutral);
    float[]? whiteBalance = neutral.Length >= 3 && neutral.Take(3).All(static n => n > 0)
      ? [(float)(1 / neutral[0]), (float)(1 / neutral[1]), (float)(1 / neutral[2])]
      : null;

    var matrix = _ColorMatrix(raw, root);

    if (compression == CompressionVc5 && (photometric != _PhotometricCfa || spp != 1 || sampleFormat != 1 ||
        cfaWidth != 2 || cfaHeight != 2 || !GprVc5.SupportsPattern(cfa) || bps != 16))
      throw new NotSupportedException("GPR requires an unsigned 16-bit RGGB or GBRG DNG CFA.");
    if (compression == CompressionVc5 && ((long)width * height > 64L * 1024 * 1024 || white is < 1 or > 65535))
      throw new InvalidDataException("GPR sensor geometry or white level exceeds the supported range.");

    // --- Samples ----------------------------------------------------------------------------------
    ushort[] samples = [];
    if (!headerOnly) {
      samples = new ushort[(long)width * height * spp];
      _DecodeSamples(data, raw, width, height, spp, bps, compression, sampleFormat, scale, samples, cfa, (int)Math.Clamp(Math.Round(white), 1, 65535));
      if (linearization.Length > 0 && !isFloat) {
        var last = linearization.Length - 1;
        for (var i = 0; i < samples.Length; ++i)
          samples[i] = (ushort)Math.Min(65535u, linearization[Math.Min(samples[i], last)]);
      }
    }

    var sensor = new CameraRawSensor {
      Width = width,
      Height = height,
      Channels = spp,
      Samples = samples,
      BitsPerSample = isFloat ? 16 : bps,
      CfaWidth = cfaWidth,
      CfaHeight = cfaHeight,
      CfaPattern = cfa,
      BlackLevels = black,
      BlackRepeatWidth = spp == 1 ? blackCols : 0,
      BlackRepeatHeight = spp == 1 ? blackRows : 0,
      BlackDeltaColumns = deltaH.Length == 0 ? null : _Placed(deltaH.Select(v => (float)(v * scale)).ToArray(), activeLeft, width),
      BlackDeltaRows = deltaV.Length == 0 ? null : _Placed(deltaV.Select(v => (float)(v * scale)).ToArray(), activeTop, height),
      WhiteLevel = (int)Math.Clamp(Math.Round(white * scale), 1, 65535),
      WhiteBalance = whiteBalance,
      ColorMatrix = matrix,
      CropLeft = activeLeft + (int)Math.Round(cropLeft),
      CropTop = activeTop + (int)Math.Round(cropTop),
      CropWidth = (int)Math.Round(cropWidth),
      CropHeight = (int)Math.Round(cropHeight),
      Codec = _CodecName(compression, photometric, isFloat),
    };

    return new(sensor, compression,
      activeLeft, activeTop, activeWidth, activeHeight,
      cropLeft, cropTop, cropWidth, cropHeight,
      raw.Bytes(DngDirectory.TagOpcodeList1), raw.Bytes(DngDirectory.TagOpcodeList2), raw.Bytes(DngDirectory.TagOpcodeList3),
      root.Ascii(DngDirectory.TagProfileName));
  }

  /// <summary>BlackLevelDeltaH/V are stated over the active area; spread them over the whole sensor.</summary>
  private static float[] _Placed(float[] deltas, int offset, int length) {
    var result = new float[length];
    for (var i = 0; i < deltas.Length && offset + i < length; ++i)
      result[offset + i] = deltas[i];
    return result;
  }

  /// <summary>ColorMatrix2 where it is the D65 one (the usual pairing is A and D65), else ColorMatrix1.</summary>
  private static float[]? _ColorMatrix(DngDirectory raw, DngDirectory root) {
    DngDirectory Source(ushort tag) => raw.Has(tag) ? raw : root;
    var m1 = Source(DngDirectory.TagColorMatrix1).Doubles(DngDirectory.TagColorMatrix1);
    var m2 = Source(DngDirectory.TagColorMatrix2).Doubles(DngDirectory.TagColorMatrix2);
    var illuminant2 = Source(DngDirectory.TagCalibrationIlluminant2).UInt(DngDirectory.TagCalibrationIlluminant2);
    var chosen = m2.Length >= 9 && illuminant2 == 21 ? m2 : m1;
    return chosen.Length >= 9 ? chosen.Take(9).Select(static v => (float)v).ToArray() : null;
  }

  private static string _CodecName(int compression, int photometric, bool isFloat) {
    var kind = photometric == _PhotometricLinearRaw ? "LinearRaw" : "CFA";
    var codec = compression switch {
      CompressionNone => "uncompressed",
      CompressionVc5 => "VC-5",
      CompressionLosslessJpeg => "lossless JPEG",
      CompressionDeflate or CompressionAdobeDeflate => isFloat ? "Deflate floating point" : "Deflate",
      CompressionLossyJpeg => "lossy JPEG",
      CompressionJpegXl => "JPEG XL",
      _ => $"compression {compression}",
    };
    return $"DNG {kind} {codec}";
  }

  // ===========================================================================================
  // Tiles and strips
  // ===========================================================================================

  private static void _DecodeSamples(byte[] data, DngDirectory raw, int width, int height, int spp, int bps, int compression, int sampleFormat, double scale, ushort[] samples, byte[] cfa, int whiteLevel) {
    int tileWidth, tileHeight;
    uint[] offsets, counts;
    if (raw.Has(DngDirectory.TagTileOffsets)) {
      tileWidth = (int)raw.UInt(DngDirectory.TagTileWidth);
      tileHeight = (int)raw.UInt(DngDirectory.TagTileLength);
      offsets = raw.UInts(DngDirectory.TagTileOffsets);
      counts = raw.UInts(DngDirectory.TagTileByteCounts);
    } else {
      tileWidth = width;
      tileHeight = (int)Math.Min(raw.UInt(DngDirectory.TagRowsPerStrip, (uint)height), (uint)height);
      offsets = raw.UInts(DngDirectory.TagStripOffsets);
      counts = raw.UInts(DngDirectory.TagStripByteCounts);
    }

    if (tileWidth <= 0 || tileHeight <= 0 || (long)tileWidth * tileHeight * spp > _MaxSamples)
      throw new InvalidDataException($"DNG tile size {tileWidth}x{tileHeight} is impossible.");

    if (compression == CompressionVc5 && ((tileWidth & 1) != 0 || (tileHeight & 1) != 0 || (long)tileWidth * tileHeight > 64L * 1024 * 1024))
      throw new InvalidDataException("GPR VC-5 tile dimensions must be even and within the supported allocation limit.");

    var across = (width + tileWidth - 1) / tileWidth;
    var down = (height + tileHeight - 1) / tileHeight;
    if (offsets.Length < (long)across * down || counts.Length < offsets.Length)
      throw new InvalidDataException($"DNG raw image needs {across * down} tiles or strips but names {offsets.Length}.");

    var predictor = (int)raw.UInt(DngDirectory.TagPredictor, 1);
    var littleEndian = raw.LittleEndian;

    for (var t = 0; t < across * down; ++t) {
      var offset = offsets[t];
      var count = counts[t];
      if (offset + (long)count > data.Length)
        throw new InvalidDataException($"DNG tile {t} at {offset} of {count} bytes runs past the end of the file ({data.Length} bytes).");

      var source = data.AsSpan((int)offset, (int)count);
      var tile = compression switch {
        CompressionNone => _Uncompressed(source, tileWidth, tileHeight, spp, bps, sampleFormat, littleEndian, scale),
        CompressionLosslessJpeg => _LosslessJpeg(source, tileWidth, tileHeight, spp),
        CompressionVc5 => GprVc5.Decode(data.AsMemory((int)offset, (int)count), tileWidth, tileHeight, whiteLevel, cfa),
        CompressionDeflate or CompressionAdobeDeflate => _Deflate(source, tileWidth, tileHeight, spp, bps, sampleFormat, predictor, littleEndian, scale),
        CompressionLossyJpeg => _LossyJpeg(source, tileWidth, tileHeight, spp),
        CompressionJpegXl => _JpegXl(source, tileWidth, tileHeight, spp, sampleFormat == 3, scale),
        _ => throw new NotSupportedException($"DNG compression {compression} is not one the DNG specification defines for raw data."),
      };

      // Edge tiles are stored whole; only the part inside the image is kept.
      var tileX = t % across * tileWidth;
      var tileY = t / across * tileHeight;
      var rows = Math.Min(tileHeight, height - tileY);
      var cols = Math.Min(tileWidth, width - tileX);
      for (var y = 0; y < rows; ++y)
        Array.Copy(tile, y * tileWidth * spp, samples, ((long)(tileY + y) * width + tileX) * spp, cols * spp);
    }
  }

  /// <summary>Samples packed at any bit depth, most significant bit first, each row starting on a byte.</summary>
  private static ushort[] _Uncompressed(ReadOnlySpan<byte> source, int tileWidth, int tileHeight, int spp, int bps, int sampleFormat, bool littleEndian, double scale) {
    var perRow = tileWidth * spp;
    var rowBytes = (perRow * (long)bps + 7) / 8;
    if (source.Length < rowBytes * tileHeight)
      throw new InvalidDataException($"DNG uncompressed tile holds {source.Length} bytes where {rowBytes * tileHeight} are needed.");

    if (sampleFormat == 3)
      return _FloatsToSamples(source, tileWidth, tileHeight, spp, bps, littleEndian, shuffled: false, scale);

    var result = new ushort[perRow * tileHeight];
    for (var y = 0; y < tileHeight; ++y) {
      var row = source.Slice((int)(y * rowBytes), (int)rowBytes);
      if (bps == 8) {
        for (var i = 0; i < perRow; ++i)
          result[y * perRow + i] = row[i];
        continue;
      }

      if (bps == 16) {
        for (var i = 0; i < perRow; ++i)
          result[y * perRow + i] = littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(row[(i * 2)..]) : BinaryPrimitives.ReadUInt16BigEndian(row[(i * 2)..]);
        continue;
      }

      if (bps == 32) {
        for (var i = 0; i < perRow; ++i) {
          var value = littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(row[(i * 4)..]) : BinaryPrimitives.ReadUInt32BigEndian(row[(i * 4)..]);
          result[y * perRow + i] = (ushort)Math.Min(65535u, value);
        }
        continue;
      }

      ulong buffer = 0;
      var bits = 0;
      var at = 0;
      for (var i = 0; i < perRow; ++i) {
        while (bits < bps) {
          buffer = (buffer << 8) | row[at++];
          bits += 8;
        }

        bits -= bps;
        result[y * perRow + i] = (ushort)((buffer >> bits) & ((1UL << bps) - 1));
      }
    }

    return result;
  }

  /// <summary>One lossless JPEG stream per tile; its samples fill the tile row by row whatever its frame shape.</summary>
  /// <remarks>
  /// Writers pick the frame freely: Adobe's converter codes a Bayer tile as two components of half
  /// the width, phones as one component of the full width, LinearRaw as three. In every case the
  /// decoded samples, read in order, are the tile's samples in order.
  /// </remarks>
  private static ushort[] _LosslessJpeg(ReadOnlySpan<byte> source, int tileWidth, int tileHeight, int spp) {
    var decoded = LosslessJpegDecoder.Decode(source.ToArray());
    var needed = tileWidth * tileHeight * spp;
    var available = decoded.Width * decoded.Height * decoded.ComponentCount;
    if (available < needed && decoded.Samples.Length < needed) {
      // Some writers leave the final edge tile short; the missing rows are outside the image anyway
      // only when the frame still covers every row the image needs, which the caller's crop decides.
      var padded = new ushort[needed];
      Array.Copy(decoded.Samples, padded, Math.Min(decoded.Samples.Length, needed));
      return padded;
    }

    if (decoded.Samples.Length == needed)
      return decoded.Samples;

    var result = new ushort[needed];
    Array.Copy(decoded.Samples, result, Math.Min(decoded.Samples.Length, needed));
    return result;
  }

  /// <summary>zlib-compressed samples with an optional horizontal predictor, integer or floating point.</summary>
  private static ushort[] _Deflate(ReadOnlySpan<byte> source, int tileWidth, int tileHeight, int spp, int bps, int sampleFormat, int predictor, bool littleEndian, double scale) {
    var perRow = tileWidth * spp;
    var bytesPerSample = (bps + 7) / 8;
    var expected = (long)perRow * bytesPerSample * tileHeight;
    var inflated = new byte[expected];
    try {
      using var input = new MemoryStream(source.ToArray());
      using var zlib = new ZLibStream(input, CompressionMode.Decompress);
      var read = 0;
      while (read < inflated.Length) {
        var n = zlib.Read(inflated, read, inflated.Length - read);
        if (n == 0)
          break;
        read += n;
      }

      if (read < inflated.Length)
        throw new InvalidDataException($"DNG Deflate tile inflates to {read} bytes where {inflated.Length} are needed.");
    } catch (InvalidDataException ex) when (ex.Message.StartsWith("DNG", StringComparison.Ordinal) == false) {
      throw new InvalidDataException("DNG Deflate tile is not a valid zlib stream: " + ex.Message, ex);
    }

    var rowBytes = perRow * bytesPerSample;
    if (sampleFormat == 3) {
      var factor = predictor switch { 3 => 1, 34894 => 2, 34895 => 4, 1 => 0, _ => throw new NotSupportedException($"DNG predictor {predictor} does not apply to floating-point data.") };
      if (factor > 0)
        for (var y = 0; y < tileHeight; ++y) {
          var row = inflated.AsSpan(y * rowBytes, rowBytes);
          var stride = spp * factor;
          for (var i = stride; i < row.Length; ++i)
            row[i] = (byte)(row[i] + row[i - stride]);
        }

      return _FloatsToSamples(inflated, tileWidth, tileHeight, spp, bps, littleEndian, shuffled: factor > 0, scale);
    }

    var result = new ushort[perRow * tileHeight];
    for (var y = 0; y < tileHeight; ++y) {
      var row = inflated.AsSpan(y * rowBytes, rowBytes);
      for (var i = 0; i < perRow; ++i)
        result[y * perRow + i] = bytesPerSample switch {
          1 => row[i],
          2 => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(row[(i * 2)..]) : BinaryPrimitives.ReadUInt16BigEndian(row[(i * 2)..]),
          _ => (ushort)Math.Min(65535u, littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(row[(i * 4)..]) : BinaryPrimitives.ReadUInt32BigEndian(row[(i * 4)..])),
        };
    }

    var differencing = predictor switch { 1 => 0, 2 => 1, 34892 => 2, 34893 => 4, _ => throw new NotSupportedException($"DNG predictor {predictor} is not one the specification defines for integer data.") };
    if (differencing > 0) {
      var stride = spp * differencing;
      var mask = bytesPerSample == 1 ? 0xFF : 0xFFFF;
      for (var y = 0; y < tileHeight; ++y)
        for (var i = stride; i < perRow; ++i) {
          var at = y * perRow + i;
          result[at] = (ushort)((result[at] + result[at - stride]) & mask);
        }
    }

    return result;
  }

  /// <summary>16-, 24- or 32-bit floats, byte-shuffled per row (most significant bytes first) when a float predictor was used.</summary>
  private static ushort[] _FloatsToSamples(ReadOnlySpan<byte> source, int tileWidth, int tileHeight, int spp, int bps, bool littleEndian, bool shuffled, double scale) {
    if (bps is not (16 or 24 or 32))
      throw new NotSupportedException($"DNG floating-point samples of {bps} bits are not supported; 16, 24 and 32 are.");

    var perRow = tileWidth * spp;
    var bytesPerSample = bps / 8;
    var rowBytes = perRow * bytesPerSample;
    var result = new ushort[perRow * tileHeight];
    Span<byte> value = stackalloc byte[4];
    for (var y = 0; y < tileHeight; ++y) {
      var row = source.Slice(y * rowBytes, rowBytes);
      for (var i = 0; i < perRow; ++i) {
        // Gather the sample's bytes most significant first.
        for (var b = 0; b < bytesPerSample; ++b)
          value[b] = shuffled
            ? row[b * perRow + i]
            : littleEndian ? row[i * bytesPerSample + bytesPerSample - 1 - b] : row[i * bytesPerSample + b];

        var f = bytesPerSample switch {
          2 => (float)BitConverter.UInt16BitsToHalf((ushort)(value[0] << 8 | value[1])),
          3 => _Float24(value[0] << 16 | value[1] << 8 | value[2]),
          _ => BitConverter.Int32BitsToSingle(value[0] << 24 | value[1] << 16 | value[2] << 8 | value[3]),
        };

        result[y * perRow + i] = float.IsNaN(f) ? (ushort)0 : (ushort)Math.Clamp(Math.Round(f * scale), 0, 65535);
      }
    }

    return result;
  }

  /// <summary>DNG's 24-bit float: sign, 7-bit exponent biased by 64, 16-bit mantissa.</summary>
  private static float _Float24(int bits) {
    var sign = (bits >> 23) & 1;
    var exponent = (bits >> 16) & 0x7F;
    var mantissa = bits & 0xFFFF;
    if (exponent == 0 && mantissa == 0)
      return sign == 1 ? -0f : 0f;
    if (exponent == 0x7F)
      return mantissa == 0 ? (sign == 1 ? float.NegativeInfinity : float.PositiveInfinity) : float.NaN;

    // Rebias 64 to 127 and widen the mantissa from 16 to 23 bits. Denormals keep their value.
    if (exponent == 0) {
      var denormal = mantissa / 65536f * MathF.Pow(2, -62);
      return sign == 1 ? -denormal : denormal;
    }

    return BitConverter.Int32BitsToSingle(sign << 31 | (exponent - 64 + 127) << 23 | mantissa << 7);
  }

  /// <summary>A baseline JPEG per tile, 8 bits per sample, as DNG 1.4's lossy compression stores LinearRaw.</summary>
  private static ushort[] _LossyJpeg(ReadOnlySpan<byte> source, int tileWidth, int tileHeight, int spp) {
    var picture = JpegFile.ToRawImage(JpegReader.FromSpan(source));
    var target = spp == 1 ? PixelFormat.Gray8 : PixelFormat.Rgb24;
    picture = PixelConverter.Convert(picture, target);
    var channels = spp == 1 ? 1 : 3;
    var result = new ushort[tileWidth * tileHeight * spp];
    var rows = Math.Min(tileHeight, picture.Height);
    var cols = Math.Min(tileWidth, picture.Width);
    for (var y = 0; y < rows; ++y)
      for (var x = 0; x < cols; ++x)
        for (var c = 0; c < spp; ++c)
          result[(y * tileWidth + x) * spp + c] = picture.PixelData[(y * picture.Width + x) * channels + Math.Min(c, channels - 1)];

    return result;
  }

  /// <summary>A JPEG XL codestream per tile (DNG 1.7).</summary>
  private static ushort[] _JpegXl(ReadOnlySpan<byte> source, int tileWidth, int tileHeight, int spp, bool isFloat, double scale) {
    var picture = JpegXlFile.ToRawImage(JpegXlReader.FromSpan(source));
    var sixteen = spp == 1 ? PixelFormat.Gray16 : PixelFormat.Rgb48;
    picture = PixelConverter.Convert(picture, sixteen);
    var channels = spp == 1 ? 1 : 3;
    var result = new ushort[tileWidth * tileHeight * spp];
    var rows = Math.Min(tileHeight, picture.Height);
    var cols = Math.Min(tileWidth, picture.Width);

    // JPEG XL hands back a nominal 0..65535 range; floating-point DNG data maps 1.0 to the white level.
    for (var y = 0; y < rows; ++y)
      for (var x = 0; x < cols; ++x)
        for (var c = 0; c < spp; ++c) {
          var at = ((y * picture.Width + x) * channels + Math.Min(c, channels - 1)) * 2;
          var value = (ushort)(picture.PixelData[at] << 8 | picture.PixelData[at + 1]);
          result[(y * tileWidth + x) * spp + c] = isFloat ? (ushort)Math.Clamp(Math.Round(value / 65535.0 * scale), 0, 65535) : value;
        }

    return result;
  }
}
