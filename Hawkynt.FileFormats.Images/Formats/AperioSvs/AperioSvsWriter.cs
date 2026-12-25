using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using FileFormat.Core;
using FileFormat.Jpeg;
using FileFormat.Jpeg2000;
using FileFormat.Tiff;

namespace FileFormat.AperioSvs;

/// <summary>Writes Aperio SVS slides: a tiled baseline, a thumbnail, reduced pyramid levels, and optionally a label and macro.</summary>
/// <remarks>
/// The directory order is Aperio's own (baseline, thumbnail, levels, label, macro) and each directory
/// carries the description Aperio writes for its role, so OpenSlide classifies the file as Aperio and
/// finds every part of it. Levels are tiled; the thumbnail, label and macro are LZW-coded strips.
/// The file is classic little-endian TIFF, so it is limited to 4 GiB.
/// </remarks>
public static class AperioSvsWriter {

  /// <summary>The library line the writer puts first in every description; it must start with "Aperio".</summary>
  public const string Library = "Aperio Image Library (Hawkynt.FileFormats.Images)";

  private const int _THUMBNAIL_SIZE = 768;
  private const int _LEVEL_FACTOR = 4;
  private const int _STRIP_BYTES = 1 << 16;

  /// <summary>Returns the file's bytes as read: a slide read and written back is the same slide, every level and codec kept.</summary>
  public static byte[] ToBytes(AperioSvsFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.RawBytes.ToArray();
  }

  /// <summary>Re-encodes a slide that was read, keeping its description properties, label and macro.</summary>
  /// <exception cref="InvalidOperationException">The baseline is larger than <see cref="AperioSvsFile.MaxRasterBytes"/>.</exception>
  public static byte[] Reencode(AperioSvsFile file, AperioSvsCompression compression = AperioSvsCompression.Jpeg2000Rgb, int quality = 90, int tileSize = 256) {
    ArgumentNullException.ThrowIfNull(file);
    return ToBytes(file.Decode(file.Levels[0]), compression, quality, tileSize,
      file.Label is { } label ? file.Decode(label) : null,
      file.Macro is { } macro ? file.Decode(macro) : null,
      file.Properties);
  }

  /// <summary>Writes a picture as an Aperio slide.</summary>
  /// <param name="image">The full-resolution picture; converted to RGB.</param>
  /// <param name="compression">How the levels' tiles are coded.</param>
  /// <param name="quality">JPEG quality, 1 to 100, for <see cref="AperioSvsCompression.Jpeg"/>.</param>
  /// <param name="tileSize">Tile width and height, a multiple of 16.</param>
  /// <param name="label">An optional label picture.</param>
  /// <param name="macro">An optional macro picture.</param>
  /// <param name="properties">Description properties such as <c>MPP</c> and <c>AppMag</c>; neither key nor value may hold '|'.</param>
  public static byte[] ToBytes(RawImage image, AperioSvsCompression compression = AperioSvsCompression.Jpeg2000Rgb, int quality = 90,
    int tileSize = 256, RawImage? label = null, RawImage? macro = null, IEnumerable<KeyValuePair<string, string>>? properties = null) {
    ArgumentNullException.ThrowIfNull(image);
    if (tileSize < 16 || tileSize > 4096 || tileSize % 16 != 0)
      throw new ArgumentOutOfRangeException(nameof(tileSize), "TIFF tiles are a multiple of 16 pixels; this writes 16 to 4096.");
    if (quality is < 1 or > 100)
      throw new ArgumentOutOfRangeException(nameof(quality));
    if (image.Width <= 0 || image.Height <= 0)
      throw new ArgumentException("The picture has no pixels.", nameof(image));

    var tail = new StringBuilder();
    foreach (var (key, value) in properties ?? []) {
      if (key.Contains('|') || value.Contains('|') || key.Contains('=') || key.Trim().Length == 0)
        throw new ArgumentException($"The property \"{key}\" cannot be written into an Aperio description.", nameof(properties));
      tail.Append('|').Append(key.Trim()).Append(" = ").Append(value.Trim());
    }

    var rgb = image.ToRgb24();
    int width = image.Width, height = image.Height;
    var codec = compression switch {
      AperioSvsCompression.Jpeg2000Rgb => "J2K/RGB lossless",
      AperioSvsCompression.Jpeg => string.Create(CultureInfo.InvariantCulture, $"JPEG/YCC Q={quality}"),
      AperioSvsCompression.Lzw => "LZW/RGB",
      AperioSvsCompression.None => "RAW/RGB",
      _ => throw new ArgumentOutOfRangeException(nameof(compression)),
    };

    var scan = $"{width}x{height} [0,0 {width}x{height}] ({tileSize}x{tileSize})";
    var pages = new List<TiffEncoder.Page> {
      _Tiled(rgb, width, height, tileSize, compression, quality, $"{Library}\r\n{scan} {codec}{tail}", 0),
    };

    var scale = Math.Min(1.0, (double)_THUMBNAIL_SIZE / Math.Max(width, height));
    int thumbWidth = Math.Max(1, (int)Math.Round(width * scale)), thumbHeight = Math.Max(1, (int)Math.Round(height * scale));
    pages.Add(_Stripped(_Shrink(rgb, width, height, thumbWidth, thumbHeight), thumbWidth, thumbHeight,
      $"{Library}\r\n{width}x{height} -> {thumbWidth}x{thumbHeight} - {tail}", 0));

    // Each further level is a quarter of the one before on each side, while it still spans a tile.
    var level = rgb;
    int levelWidth = width, levelHeight = height;
    while (Math.Min(levelWidth, levelHeight) / _LEVEL_FACTOR >= tileSize) {
      int nextWidth = levelWidth / _LEVEL_FACTOR, nextHeight = levelHeight / _LEVEL_FACTOR;
      level = _Shrink(level, levelWidth, levelHeight, nextWidth, nextHeight);
      (levelWidth, levelHeight) = (nextWidth, nextHeight);
      pages.Add(_Tiled(level, levelWidth, levelHeight, tileSize, compression, quality,
        $"{Library}\r\n{scan} -> {levelWidth}x{levelHeight} {codec}", 0));
    }

    if (label != null)
      pages.Add(_Stripped(label.ToRgb24(), label.Width, label.Height, $"{Library}\r\nlabel {label.Width}x{label.Height}", 1));
    if (macro != null)
      pages.Add(_Stripped(macro.ToRgb24(), macro.Width, macro.Height, $"{Library}\r\nmacro {macro.Width}x{macro.Height}", 9));

    return TiffEncoder.Write(pages);
  }

  private static TiffEncoder.Page _Tiled(byte[] rgb, int width, int height, int tileSize, AperioSvsCompression compression, int quality,
    string description, int subfileType) {
    var (code, photometric) = compression switch {
      AperioSvsCompression.Jpeg2000Rgb => (TiffImageCodecs.CompressionAperioJpeg2000Rgb, TiffConstants.PhotometricRgb),
      AperioSvsCompression.Jpeg => (TiffImageDecoder.CompressionJpeg, TiffImageDecoder.PhotometricYCbCr),
      AperioSvsCompression.Lzw => (TiffConstants.CompressionLzw, TiffConstants.PhotometricRgb),
      _ => (TiffConstants.CompressionNone, TiffConstants.PhotometricRgb),
    };

    var fields = TiffEncoder.BaseFields(width, height, 3, 8, code, photometric, false, tileSize, tileSize, 0, null);
    _Common(fields, description, subfileType);
    if (compression == AperioSvsCompression.Jpeg)
      // The JPEG streams code 4:2:0; TIFF 6.0 section 21 wants the tag to agree with them.
      fields.Add(TiffEncoder.Field.Short(TiffImageDecoder.TagYCbCrSubSampling, 2, 2));

    var chunks = new List<byte[]>();
    var tile = new byte[tileSize * tileSize * 3];
    for (var top = 0; top < height; top += tileSize)
    for (var left = 0; left < width; left += tileSize) {
      // Tiles are always whole; the part beyond the picture repeats its last column and row, which
      // codes more cheaply than black and is what nobody reads.
      for (var y = 0; y < tileSize; ++y) {
        var sourceRow = Math.Min(top + y, height - 1);
        for (var x = 0; x < tileSize; ++x) {
          var source = ((long)sourceRow * width + Math.Min(left + x, width - 1)) * 3;
          var target = (y * tileSize + x) * 3;
          tile[target] = rgb[source];
          tile[target + 1] = rgb[source + 1];
          tile[target + 2] = rgb[source + 2];
        }
      }

      chunks.Add(compression switch {
        AperioSvsCompression.Jpeg2000Rgb => Jpeg2000Writer.ToCodestreamBytes(new() {
          Width = tileSize, Height = tileSize, ComponentCount = 3, BitsPerComponent = 8, PixelData = tile,
        }),
        AperioSvsCompression.Jpeg => JpegManagedEncoder.Encode(tile, tileSize, tileSize, quality, JpegMode.Baseline, JpegSubsampling.Chroma420,
          true, false),
        AperioSvsCompression.Lzw => TiffLzwCompressor.Compress(tile),
        _ => tile[..],
      });
    }

    return new(fields, chunks, true);
  }

  private static TiffEncoder.Page _Stripped(byte[] rgb, int width, int height, string description, int subfileType) {
    var rowBytes = width * 3;
    var rowsPerStrip = Math.Max(1, _STRIP_BYTES / rowBytes);
    var fields = TiffEncoder.BaseFields(width, height, 3, 8, TiffConstants.CompressionLzw, TiffConstants.PhotometricRgb, false, 0, 0, rowsPerStrip, null);
    _Common(fields, description, subfileType);

    var chunks = new List<byte[]>();
    for (var top = 0; top < height; top += rowsPerStrip) {
      var rows = Math.Min(rowsPerStrip, height - top);
      chunks.Add(TiffLzwCompressor.Compress(rgb.AsSpan(top * rowBytes, rows * rowBytes)));
    }

    return new(fields, chunks, false);
  }

  private static void _Common(List<TiffEncoder.Field> fields, string description, int subfileType) {
    fields.Add(TiffEncoder.Field.Ascii(AperioSvsReader.TagImageDescription, description));
    if (subfileType != 0)
      fields.Add(TiffEncoder.Field.Long(TiffImageDecoder.TagNewSubfileType, subfileType));
  }

  /// <summary>Area-averages an RGB picture down to a smaller size; each target pixel averages the source pixels it covers.</summary>
  private static byte[] _Shrink(byte[] rgb, int width, int height, int targetWidth, int targetHeight) {
    if (targetWidth == width && targetHeight == height)
      return rgb;

    var result = new byte[(long)targetWidth * targetHeight * 3];
    Span<long> sums = stackalloc long[3];
    for (var ty = 0; ty < targetHeight; ++ty) {
      var y0 = (int)((long)ty * height / targetHeight);
      var y1 = Math.Max(y0 + 1, (int)((long)(ty + 1) * height / targetHeight));
      for (var tx = 0; tx < targetWidth; ++tx) {
        var x0 = (int)((long)tx * width / targetWidth);
        var x1 = Math.Max(x0 + 1, (int)((long)(tx + 1) * width / targetWidth));
        sums.Clear();
        for (var y = y0; y < y1; ++y)
        for (var x = x0; x < x1; ++x) {
          var at = ((long)y * width + x) * 3;
          sums[0] += rgb[at];
          sums[1] += rgb[at + 1];
          sums[2] += rgb[at + 2];
        }

        var count = (long)(y1 - y0) * (x1 - x0);
        var target = ((long)ty * targetWidth + tx) * 3;
        for (var c = 0; c < 3; ++c)
          result[target + c] = (byte)((sums[c] + count / 2) / count);
      }
    }

    return result;
  }
}
