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
        file.ColorMap, tileWidth, tileHeight),
    };

    foreach (var page in file.Pages)
      pages.Add(_Page(page.PixelData, page.Width, page.Height, null, page.SamplesPerPixel, page.BitsPerSample,
        compression, predictor, stripRowCount, zopfliIterations, _DeterminePhotometric(page.ColorMap, page.SamplesPerPixel),
        page.ColorMap, tileWidth, tileHeight));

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
    int stripRowCount, int zopfliIterations, ushort photometric, byte[]? colorMap, int tileWidth, int tileHeight) {
    if (width <= 0 || height <= 0)
      throw new ArgumentException($"A TIFF page needs a positive size, not {width} x {height}.");

    var tiled = tileWidth > 0 && tileHeight > 0;
    if (!tiled && stripRowCount <= 0)
      stripRowCount = height;

    // Differencing is defined for whole-byte samples; libtiff refuses it for narrower ones, and this
    // leaves it off for them rather than writing a tag that promises it.
    var differencing = predictor == TiffPredictor.HorizontalDifferencing
                       && compression is not (TiffCompression.None or TiffCompression.PackBits)
                       && bitsPerSample is 8 or 16;

    var fields = TiffEncoder.BaseFields(width, height, samplesPerPixel, bitsPerSample, _MapCompression(compression),
      photometric, differencing, tileWidth, tileHeight, stripRowCount, colorMap);
    if (metadata != null)
      fields.AddRange(TiffMetadataCodec.Fields(metadata));

    var chunks = tiled
      ? _Tiles(pixelData, width, height, samplesPerPixel, bitsPerSample, tileWidth, tileHeight, compression, differencing, zopfliIterations)
      : _Strips(pixelData, width, height, samplesPerPixel, bitsPerSample, stripRowCount, compression, differencing, zopfliIterations);

    return new(fields, chunks, tiled);
  }

  private static List<byte[]> _Strips(byte[] pixelData, int width, int height, int samplesPerPixel, int bitsPerSample,
    int stripRowCount, TiffCompression compression, bool differencing, int zopfliIterations) {
    var bytesPerRow = (width * samplesPerPixel * bitsPerSample + 7) / 8;
    var chunks = new List<byte[]>();
    for (var row = 0; row < height; row += stripRowCount) {
      var rows = Math.Min(stripRowCount, height - row);
      var strip = new byte[bytesPerRow * rows];
      var from = row * bytesPerRow;
      var length = Math.Min(strip.Length, pixelData.Length - from);
      if (length > 0)
        pixelData.AsSpan(from, length).CopyTo(strip);

      chunks.Add(_Code(strip, bytesPerRow, rows, samplesPerPixel, bitsPerSample, compression, differencing, zopfliIterations));
    }

    return chunks;
  }

  private static List<byte[]> _Tiles(byte[] pixelData, int width, int height, int samplesPerPixel, int bitsPerSample,
    int tileWidth, int tileHeight, TiffCompression compression, bool differencing, int zopfliIterations) {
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

      chunks.Add(_Code(tile, tileBytesPerRow, tileHeight, samplesPerPixel, bitsPerSample, compression, differencing, zopfliIterations));
    }

    return chunks;
  }

  private static byte[] _Code(byte[] data, int bytesPerRow, int rows, int samplesPerPixel, int bitsPerSample,
    TiffCompression compression, bool differencing, int zopfliIterations) {
    if (differencing)
      _ApplyDifferencing(data, bytesPerRow, rows, samplesPerPixel, bitsPerSample);

    return compression switch {
      TiffCompression.PackBits => _PackRows(data, bytesPerRow, rows),
      TiffCompression.Lzw => TiffLzwCompressor.Compress(data),
      TiffCompression.Deflate => TiffDeflateHelper.Compress(data),
      TiffCompression.DeflateUltra => TiffDeflateHelper.CompressZopfli(data, false, zopfliIterations),
      TiffCompression.DeflateHyper => TiffDeflateHelper.CompressZopfli(data, true, zopfliIterations),
      _ => data,
    };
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
    if (samplesPerPixel == 1)
      return TiffConstants.PhotometricMinIsBlack;
    return TiffConstants.PhotometricRgb;
  }

  private static ushort _MapCompression(TiffCompression compression) => compression switch {
    TiffCompression.PackBits => TiffConstants.CompressionPackBits,
    TiffCompression.Lzw => TiffConstants.CompressionLzw,
    TiffCompression.Deflate or TiffCompression.DeflateUltra or TiffCompression.DeflateHyper => TiffConstants.CompressionDeflate,
    _ => TiffConstants.CompressionNone,
  };
}
