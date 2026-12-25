using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Tiff;

/// <summary>Assembles TIFF file bytes from pixel data.</summary>
public static class TiffWriter {

  public static byte[] ToBytes(TiffFile file, TiffCompression compression = TiffCompression.None,
    TiffPredictor predictor = TiffPredictor.None, int stripRowCount = 1, int zopfliIterations = 15,
    int tileWidth = 0, int tileHeight = 0) {
    var pages = new List<TiffEncoder.Page> {
      _Page(file.PixelData, file.Width, file.Height, file.Metadata, file.SamplesPerPixel, file.BitsPerSample,
        compression, predictor, stripRowCount, zopfliIterations, _DeterminePhotometric(file.ColorMap, file.SamplesPerPixel),
        file.ColorMap, tileWidth, tileHeight, file.SampleFormat),
    };

    foreach (var page in file.Pages)
      pages.Add(_Page(page.PixelData, page.Width, page.Height, null, page.SamplesPerPixel, page.BitsPerSample,
        compression, predictor, stripRowCount, zopfliIterations, _DeterminePhotometric(page.ColorMap, page.SamplesPerPixel),
        page.ColorMap, tileWidth, tileHeight, page.SampleFormat));

    return TiffEncoder.Write(pages);
  }

  internal static byte[] Assemble(
    byte[] pixelData,
    int width,
    int height,
    ImageMetadata? metadata,
    int samplesPerPixel,
    int bitsPerSample,
    TiffCompression compression,
    TiffPredictor predictor,
    int stripRowCount,
    int zopfliIterations,
    ushort photometric,
    byte[]? colorMap = null,
    int tileWidth = 0,
    int tileHeight = 0
  ) => TiffEncoder.Write([
    _Page(pixelData, width, height, metadata, samplesPerPixel, bitsPerSample, compression, predictor, stripRowCount,
      zopfliIterations, photometric, colorMap, tileWidth, tileHeight),
  ]);

  private static TiffEncoder.Page _Page(byte[] pixelData, int width, int height, ImageMetadata? metadata,
    int samplesPerPixel, int bitsPerSample, TiffCompression compression, TiffPredictor predictor,
    int stripRowCount, int zopfliIterations, ushort photometric, byte[]? colorMap, int tileWidth, int tileHeight, int sampleFormat = 1) {
    if (width <= 0 || height <= 0)
      throw new ArgumentException($"A TIFF page needs a positive size, not {width} x {height}.");

    // SGILOG stores floats: luminance alone or, for colour, XYZ, which is what the samples become first.
    var logLuv = false;
    if (compression == TiffCompression.SgiLog) {
      if (samplesPerPixel is not (1 or 3) || colorMap != null)
        throw new ArgumentException($"SGILOG codes one sample (LogL) or three (LogLuv), not {samplesPerPixel}{(colorMap != null ? " with a colour map" : "")}.");

      pixelData = _ToFloat(pixelData, (long)width * height * samplesPerPixel, bitsPerSample, sampleFormat);
      bitsPerSample = 32;
      sampleFormat = 3;
      logLuv = samplesPerPixel == 3;
      if (logLuv)
        TiffSgiLog.RgbToXyz(pixelData);
    }

    if (compression == TiffCompression.PixarLog && !(bitsPerSample is 8 or 16 && sampleFormat != 3 || bitsPerSample == 32 && sampleFormat == 3))
      throw new ArgumentException($"PixarLog codes eight-bit, sixteen-bit or 32-bit float samples, not {bitsPerSample}-bit ones.");

    var tiled = tileWidth > 0 && tileHeight > 0;
    if (!tiled && stripRowCount <= 0)
      stripRowCount = height;

    // Differencing is defined for whole-byte samples; libtiff refuses it for narrower ones, and this
    // leaves it off for them rather than writing a tag that promises it.
    var differencing = predictor == TiffPredictor.HorizontalDifferencing
                       && compression is TiffCompression.Lzw or TiffCompression.Deflate or TiffCompression.DeflateUltra
                         or TiffCompression.DeflateHyper or TiffCompression.Zstd or TiffCompression.Lzma
                       && bitsPerSample is 8 or 16 && sampleFormat != 3;

    var fields = TiffEncoder.BaseFields(width, height, samplesPerPixel, bitsPerSample, _MapCompression(compression),
      photometric, differencing, tileWidth, tileHeight, stripRowCount, colorMap);
    if (compression == TiffCompression.SgiLog) {
      fields.RemoveAll(f => f.Tag is TiffConstants.TagPhotometric or TiffConstants.TagExtraSamples);
      fields.Add(TiffEncoder.Field.Short(TiffConstants.TagPhotometric, logLuv ? TiffSgiLog.PhotometricLogLuv : TiffSgiLog.PhotometricLogL));
    }

    if (compression == TiffCompression.Lerc)
      fields.Add(TiffEncoder.Field.Long(TiffImageCodecs.TagLercParameters, samplesPerPixel > 1 ? 4 : 3, 0));

    if (sampleFormat != 1) {
      var formats = new int[samplesPerPixel];
      Array.Fill(formats, sampleFormat);
      fields.Add(TiffEncoder.Field.Short(TiffImageDecoder.TagSampleFormat, formats));
    }

    if (metadata != null)
      fields.AddRange(TiffMetadataCodec.Fields(metadata));

    var chunks = tiled
      ? _Tiles(pixelData, width, height, samplesPerPixel, bitsPerSample, tileWidth, tileHeight, compression, differencing, zopfliIterations, sampleFormat)
      : _Strips(pixelData, width, height, samplesPerPixel, bitsPerSample, stripRowCount, compression, differencing, zopfliIterations, sampleFormat);

    return new(fields, chunks, tiled);
  }

  private static List<byte[]> _Strips(byte[] pixelData, int width, int height, int samplesPerPixel, int bitsPerSample,
    int stripRowCount, TiffCompression compression, bool differencing, int zopfliIterations, int sampleFormat) {
    var bytesPerRow = (width * samplesPerPixel * bitsPerSample + 7) / 8;
    var chunks = new List<byte[]>();
    for (var row = 0; row < height; row += stripRowCount) {
      var rows = Math.Min(stripRowCount, height - row);
      var strip = new byte[bytesPerRow * rows];
      var from = row * bytesPerRow;
      var length = Math.Min(strip.Length, pixelData.Length - from);
      if (length > 0)
        pixelData.AsSpan(from, length).CopyTo(strip);

      chunks.Add(_Code(strip, width, bytesPerRow, rows, samplesPerPixel, bitsPerSample, compression, differencing, zopfliIterations, sampleFormat));
    }

    return chunks;
  }

  private static List<byte[]> _Tiles(byte[] pixelData, int width, int height, int samplesPerPixel, int bitsPerSample,
    int tileWidth, int tileHeight, TiffCompression compression, bool differencing, int zopfliIterations, int sampleFormat) {
    var bitsPerPixel = samplesPerPixel * bitsPerSample;
    var bytesPerRow = (width * bitsPerPixel + 7) / 8;
    var tileBytesPerRow = (tileWidth * bitsPerPixel + 7) / 8;
    var chunks = new List<byte[]>();

    for (var ty = 0; ty < height; ty += tileHeight)
    for (var tx = 0; tx < width; tx += tileWidth) {
      var tile = new byte[tileBytesPerRow * tileHeight];
      var rows = Math.Min(tileHeight, height - ty);
      var columns = Math.Min(tileWidth, width - tx);
      for (var r = 0; r < rows; ++r) {
        var rowStart = (ty + r) * bytesPerRow;
        if (bitsPerPixel % 8 == 0) {
          var from = rowStart + tx * bitsPerPixel / 8;
          var length = Math.Min(columns * bitsPerPixel / 8, pixelData.Length - from);
          if (length > 0)
            pixelData.AsSpan(from, length).CopyTo(tile.AsSpan(r * tileBytesPerRow));
          continue;
        }

        for (var i = 0; i < columns * bitsPerPixel; ++i) {
          var s = (long)rowStart * 8 + (long)tx * bitsPerPixel + i;
          if ((s >> 3) >= pixelData.Length)
            break;
          if (((pixelData[s >> 3] >> (7 - (int)(s & 7))) & 1) != 0) {
            var t = (long)r * tileBytesPerRow * 8 + i;
            tile[t >> 3] |= (byte)(0x80 >> (int)(t & 7));
          }
        }
      }

      chunks.Add(_Code(tile, tileWidth, tileBytesPerRow, tileHeight, samplesPerPixel, bitsPerSample, compression, differencing, zopfliIterations, sampleFormat));
    }

    return chunks;
  }

  private static byte[] _Code(byte[] data, int width, int bytesPerRow, int rows, int samplesPerPixel, int bitsPerSample,
    TiffCompression compression, bool differencing, int zopfliIterations, int sampleFormat) {
    if (differencing)
      _ApplyDifferencing(data, bytesPerRow, rows, samplesPerPixel, bitsPerSample);

    return compression switch {
      TiffCompression.PackBits => _PackRows(data, bytesPerRow, rows),
      TiffCompression.Lzw => TiffLzwCompressor.Compress(data),
      TiffCompression.Deflate => TiffDeflateHelper.Compress(data),
      TiffCompression.DeflateUltra => TiffDeflateHelper.CompressZopfli(data, false, zopfliIterations),
      TiffCompression.DeflateHyper => TiffDeflateHelper.CompressZopfli(data, true, zopfliIterations),
      TiffCompression.Zstd => FileFormat.Codecs.Zstd.ZstdCodec.Compress(data, 9),
      TiffCompression.Lzma => FileFormat.Codecs.Lzma.XzCodec.Compress(data),
      TiffCompression.Jbig => TiffImageCodecs.Encode(TiffImageCodecs.CompressionJbig, data, width, rows, samplesPerPixel, bitsPerSample),
      TiffCompression.WebP => TiffImageCodecs.Encode(TiffImageCodecs.CompressionWebP, data, width, rows, samplesPerPixel, bitsPerSample),
      TiffCompression.JpegXl => TiffImageCodecs.Encode(TiffImageCodecs.CompressionJpegXl, data, width, rows, samplesPerPixel, bitsPerSample),
      TiffCompression.Jpeg2000 => TiffImageCodecs.Encode(TiffImageCodecs.CompressionJpeg2000, data, width, rows, samplesPerPixel, bitsPerSample),
      TiffCompression.SgiLog => TiffSgiLog.Encode(data, width, rows, samplesPerPixel == 1),
      TiffCompression.Lerc => TiffImageCodecs.EncodeLerc(data, width, rows, samplesPerPixel, bitsPerSample, sampleFormat),
      TiffCompression.PixarLog => TiffPixarLog.Encode(data, width, rows, samplesPerPixel, bitsPerSample),
      _ => data,
    };
  }

  /// <summary>Samples as little-endian 32-bit floats: integers scaled to 0–1, floats narrowed or kept.</summary>
  private static byte[] _ToFloat(byte[] data, long count, int bitsPerSample, int sampleFormat) {
    if (bitsPerSample == 32 && sampleFormat == 3)
      return data[..];

    var output = new byte[count * 4];
    for (var i = 0; i < count; ++i) {
      float value = (bitsPerSample, sampleFormat) switch {
        (8, _) => data[i] / 255f,
        (16, 3) => (float)System.Buffers.Binary.BinaryPrimitives.ReadHalfLittleEndian(data.AsSpan((int)i * 2)),
        (16, _) => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)i * 2)) / 65535f,
        (64, 3) => (float)System.Buffers.Binary.BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan((int)i * 8)),
        _ => throw new ArgumentException($"SGILOG is written here from eight-bit, sixteen-bit or floating-point samples, not {bitsPerSample}-bit ones."),
      };
      System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(output.AsSpan((int)i * 4), value);
    }

    return output;
  }

  /// <summary>PackBits one row at a time: TIFF 6.0 (section 9) forbids a run that crosses rows, and readers decode row by row.</summary>
  private static byte[] _PackRows(byte[] data, int bytesPerRow, int rows) {
    using var ms = new System.IO.MemoryStream(data.Length + rows);
    for (var row = 0; row < rows; ++row)
      ms.Write(PackBitsCompressor.Compress(data.AsSpan(row * bytesPerRow, bytesPerRow)));
    return ms.ToArray();
  }

  /// <summary>Horizontal differencing (TIFF 6.0, section 14) on 8- or 16-bit little-endian samples, right to left.</summary>
  private static void _ApplyDifferencing(byte[] data, int bytesPerRow, int rows, int samplesPerPixel, int bitsPerSample) {
    for (var row = 0; row < rows; ++row) {
      var span = data.AsSpan(row * bytesPerRow, bytesPerRow);
      if (bitsPerSample == 8) {
        for (var x = span.Length - 1; x >= samplesPerPixel; --x)
          span[x] -= span[x - samplesPerPixel];
        continue;
      }

      var stride = samplesPerPixel * 2;
      for (var x = (span.Length & ~1) - 2; x >= stride; x -= 2) {
        var value = (ushort)((span[x] | span[x + 1] << 8) - (span[x - stride] | span[x - stride + 1] << 8));
        span[x] = (byte)value;
        span[x + 1] = (byte)(value >> 8);
      }
    }
  }

  private static ushort _DeterminePhotometric(byte[]? colorMap, int samplesPerPixel) {
    if (colorMap != null)
      return TiffConstants.PhotometricPalette;
    if (samplesPerPixel <= 2)
      return TiffConstants.PhotometricMinIsBlack;
    return TiffConstants.PhotometricRgb;
  }

  private static ushort _MapCompression(TiffCompression compression) => compression switch {
    TiffCompression.PackBits => TiffConstants.CompressionPackBits,
    TiffCompression.Lzw => TiffConstants.CompressionLzw,
    TiffCompression.Deflate or TiffCompression.DeflateUltra or TiffCompression.DeflateHyper => TiffConstants.CompressionDeflate,
    TiffCompression.Zstd => TiffImageDecoder.CompressionZstd,
    TiffCompression.Lzma => TiffImageDecoder.CompressionLzma,
    TiffCompression.Jbig => TiffImageCodecs.CompressionJbig,
    TiffCompression.WebP => TiffImageCodecs.CompressionWebP,
    TiffCompression.JpegXl => TiffImageCodecs.CompressionJpegXl,
    TiffCompression.Jpeg2000 => TiffImageCodecs.CompressionJpeg2000,
    TiffCompression.SgiLog => TiffSgiLog.CompressionSgiLog,
    TiffCompression.PixarLog => TiffPixarLog.Compression,
    TiffCompression.Lerc => TiffImageCodecs.CompressionLerc,
    _ => TiffConstants.CompressionNone,
  };
}
