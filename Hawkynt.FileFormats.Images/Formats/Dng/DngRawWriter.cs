using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using FileFormat.CameraRaw;
using FileFormat.Gpr;

namespace FileFormat.Dng;

/// <summary>Writes a sensor's raw image as a DNG: uncompressed or lossless-JPEG tiled, colour filter or LinearRaw.</summary>
/// <remarks>
/// The raw image is the file's first directory, which the specification allows and every reader
/// handles; a reader that wants a preview develops the raw. Everything needed to develop it again is
/// written: the filter pattern, the black level over its repeat cell, the white level, the white
/// balance as AsShotNeutral, the colour matrix where the sensor states one, and the picture area as
/// ActiveArea. Lossless JPEG uses 256×256 tiles of one component, the shape phones write.
/// </remarks>
internal static class DngRawWriter {

  private const int _TileSize = 256;

  /// <summary>What the model field says when the caller names nothing.</summary>
  private const string _DefaultCameraModel = "Raw DNG";

  /// <summary>Used where the sensor states no matrix: XYZ (D65) to linear sRGB, so the primaries develop as sRGB.</summary>
  private static readonly double[] _XyzToSrgb = [
    3.2404542, -1.5371385, -0.4985314,
    -0.9692660, 1.8760108, 0.0415560,
    0.0556434, -0.2040259, 1.0572252,
  ];

  public static byte[] ToBytes(DngFile file, CameraRawSensor sensor) {
    var width = sensor.Width;
    var height = sensor.Height;
    var spp = sensor.Channels;
    if (spp is not (1 or 3))
      throw new NotSupportedException($"A DNG raw image of {spp} samples per pixel is not written; colour-filter (1) and LinearRaw (3) are.");
    if (spp == 1 && (sensor.CfaWidth <= 0 || sensor.CfaHeight <= 0 || sensor.CfaPattern.Length < sensor.CfaWidth * sensor.CfaHeight))
      throw new ArgumentException("A colour-filter sensor needs its filter pattern to be written as DNG.", nameof(sensor));
    if ((long)width * height * spp > sensor.Samples.Length)
      throw new ArgumentException("The sensor states more samples than it holds.", nameof(sensor));

    var lossless = file.Compression == DngCompression.LosslessJpeg;
    var vc5 = file.Compression == DngCompression.Vc5;
    var tiled = lossless || vc5;
    var bits = lossless ? Math.Clamp(sensor.BitsPerSample, 2, 16) : 16;
    if (lossless && sensor.Samples.Any(s => s >> bits != 0))
      bits = 16;

    // The image data, strip or tiles.
    var chunks = new List<byte[]>();
    int tileWidth = width, tileHeight = height;
    if (vc5) {
      if (spp != 1 || sensor.CfaWidth != 2 || sensor.CfaHeight != 2 || !GprVc5.SupportsPattern(sensor.CfaPattern))
        throw new NotSupportedException("GPR requires an RGGB or GBRG Bayer sensor.");
      if (width <= 0 || height <= 0 || width > 65520 || height > 65520 || (long)width * height > 64L * 1024 * 1024)
        throw new InvalidDataException("GPR sensor geometry exceeds the supported range.");
      tileWidth = Math.Max(48, (width + 15) & ~15);
      tileHeight = Math.Max(48, (height + 15) & ~15);
      if ((long)tileWidth * tileHeight > 64L * 1024 * 1024)
        throw new InvalidDataException("Padded GPR tile exceeds the supported range.");
      var tile = new ushort[tileWidth * tileHeight];
      for (var y = 0; y < tileHeight; ++y)
        for (var x = 0; x < tileWidth; ++x) {
          // Repeat the final CFA cell where possible, not a sensor sample of another colour.
          var sx = x < width ? x : width < 2 ? 0 : width - 1 - ((width - 1 - x) & 1);
          var sy = y < height ? y : height < 2 ? 0 : height - 1 - ((height - 1 - y) & 1);
          tile[y * tileWidth + x] = sensor.Samples[sy * width + sx];
        }
      chunks.Add(GprVc5.Encode(tile, tileWidth, tileHeight, sensor.WhiteLevel, sensor.CfaPattern));
    } else if (lossless) {
      tileWidth = tileHeight = _TileSize;
      for (var ty = 0; ty < height; ty += _TileSize)
        for (var tx = 0; tx < width; tx += _TileSize) {
          // Edge tiles are stored whole; the part outside the image repeats the last row and column.
          var tile = new ushort[_TileSize * _TileSize * spp];
          for (var y = 0; y < _TileSize; ++y)
            for (var x = 0; x < _TileSize; ++x)
              for (var c = 0; c < spp; ++c) {
                var sx = Math.Min(tx + x, width - 1);
                var sy = Math.Min(ty + y, height - 1);
                tile[(y * _TileSize + x) * spp + c] = sensor.Samples[((long)sy * width + sx) * spp + c];
              }

          chunks.Add(LosslessJpegEncoder.Encode(tile, _TileSize, _TileSize, spp, bits));
        }
    } else {
      var strip = new byte[(long)width * height * spp * 2];
      for (var i = 0; i < width * height * spp; ++i)
        BinaryPrimitives.WriteUInt16LittleEndian(strip.AsSpan(i * 2), sensor.Samples[i]);
      chunks.Add(strip);
    }

    var entries = new SortedDictionary<ushort, (ushort Type, uint Count, byte[] Value)>();
    void Shorts(ushort tag, params int[] values) => entries[tag] = (3, (uint)values.Length, values.SelectMany(v => BitConverter.GetBytes((ushort)v)).ToArray());
    void Longs(ushort tag, params long[] values) => entries[tag] = (4, (uint)values.Length, values.SelectMany(v => BitConverter.GetBytes((uint)v)).ToArray());
    void Bytes(ushort tag, ushort type, byte[] values) => entries[tag] = (type, (uint)values.Length, values);
    void Ascii(ushort tag, string text) => Bytes(tag, 2, Encoding.ASCII.GetBytes(text + "\0"));
    void SRationals(ushort tag, IEnumerable<double> values) {
      var list = values.ToArray();
      entries[tag] = (10, (uint)list.Length, list.SelectMany(v => BitConverter.GetBytes((int)Math.Round(v * 10000)).Concat(BitConverter.GetBytes(10000))).ToArray());
    }
    void Rationals(ushort tag, IEnumerable<double> values) {
      var list = values.ToArray();
      entries[tag] = (5, (uint)list.Length, list.SelectMany(v => BitConverter.GetBytes((uint)Math.Round(v * 1000000)).Concat(BitConverter.GetBytes(1000000u))).ToArray());
    }

    Longs(DngDirectory.TagNewSubFileType, 0);
    Longs(DngDirectory.TagImageWidth, width);
    Longs(DngDirectory.TagImageLength, height);
    Shorts(DngDirectory.TagBitsPerSample, Enumerable.Repeat(bits, spp).ToArray());
    Shorts(DngDirectory.TagCompression, vc5 ? DngRawDecoder.CompressionVc5 : lossless ? DngRawDecoder.CompressionLosslessJpeg : DngRawDecoder.CompressionNone);
    Shorts(DngDirectory.TagPhotometric, spp == 1 ? (int)DngPhotometric.Cfa : (int)DngPhotometric.LinearRaw);
    Shorts(DngDirectory.TagSamplesPerPixel, spp);
    Shorts(284, 1); // PlanarConfiguration: chunky

    if (tiled) {
      Longs(DngDirectory.TagTileWidth, tileWidth);
      Longs(DngDirectory.TagTileLength, tileHeight);
      Longs(DngDirectory.TagTileOffsets, new long[chunks.Count]);
      Longs(DngDirectory.TagTileByteCounts, chunks.Select(c => (long)c.Length).ToArray());
    } else {
      Longs(DngDirectory.TagStripOffsets, 0);
      Longs(DngDirectory.TagRowsPerStrip, height);
      Longs(DngDirectory.TagStripByteCounts, chunks[0].Length);
    }

    if (spp == 1) {
      Shorts(DngDirectory.TagCfaRepeatPatternDim, sensor.CfaHeight, sensor.CfaWidth);
      Bytes(DngDirectory.TagCfaPattern, 1, sensor.CfaPattern[..(sensor.CfaWidth * sensor.CfaHeight)]);
      Bytes(DngDirectory.TagCfaPlaneColor, 1, [0, 1, 2]);
      Shorts(DngDirectory.TagCfaLayout, 1);
    }

    Bytes(DngDirectory.TagDngVersion, 1, file.DngVersion is { Length: >= 4 } v ? v[..4] : [1, 4, 0, 0]);
    Bytes(50707, 1, vc5 ? [1, 3, 0, 0] : [1, 1, 0, 0]); // DNGBackwardVersion
    Ascii(DngDirectory.TagUniqueCameraModel, string.IsNullOrEmpty(file.CameraModel) ? _DefaultCameraModel : file.CameraModel);
    if (vc5) {
      // A GPR names its maker: RawSpeed identifies a DNG by Make and Model and decodes nothing without them.
      Ascii(DngDirectory.TagMake, "GoPro");
      Ascii(DngDirectory.TagModel, string.IsNullOrEmpty(file.CameraModel) ? _DefaultCameraModel : file.CameraModel);
    }

    // Black level over its repeat cell.
    var cellWidth = sensor.BlackRepeatWidth > 0 ? sensor.BlackRepeatWidth : Math.Max(1, sensor.CfaWidth);
    var cellHeight = sensor.BlackRepeatHeight > 0 ? sensor.BlackRepeatHeight : Math.Max(1, sensor.CfaHeight);
    if (spp == 3) {
      Longs(DngDirectory.TagBlackLevel, Enumerable.Range(0, 3).Select(c => (long)(sensor.BlackLevels.Length == 3 ? sensor.BlackLevels[c] : sensor.BlackLevels.FirstOrDefault())).ToArray());
    } else if (sensor.BlackLevels.Length >= cellWidth * cellHeight && sensor.BlackLevels.Length > 1) {
      Shorts(DngDirectory.TagBlackLevelRepeatDim, cellHeight, cellWidth);
      Longs(DngDirectory.TagBlackLevel, sensor.BlackLevels.Take(cellWidth * cellHeight).Select(static b => (long)b).ToArray());
    } else {
      Longs(DngDirectory.TagBlackLevel, sensor.BlackLevels.FirstOrDefault());
    }

    Longs(DngDirectory.TagWhiteLevel, Enumerable.Repeat((long)sensor.WhiteLevel, spp).ToArray());

    var (left, top, cropWidth, cropHeight) = sensor.Crop;
    if (left != 0 || top != 0 || cropWidth != width || cropHeight != height)
      Longs(DngDirectory.TagActiveArea, top, left, top + cropHeight, left + cropWidth);

    var matrix = sensor.ColorMatrix is { Length: >= 9 } m ? m.Take(9).Select(static f => (double)f) : _XyzToSrgb;
    SRationals(DngDirectory.TagColorMatrix1, matrix);
    Shorts(DngDirectory.TagCalibrationIlluminant1, 21); // D65

    var wb = sensor.WhiteBalance is { Length: >= 3 } w && w.Take(3).All(static f => f > 0) ? w : [1f, 1f, 1f];
    Rationals(DngDirectory.TagAsShotNeutral, wb.Take(3).Select(f => wb[1] / (double)f));

    return _Assemble(entries, chunks, tiled);
  }

  private static byte[] _Assemble(SortedDictionary<ushort, (ushort Type, uint Count, byte[] Value)> entries, List<byte[]> chunks, bool tiled) {
    const int ifdOffset = 8;
    var ifdSize = 2 + entries.Count * 12 + 4;

    // The out-of-line values' total size does not depend on the offsets inside them, so the data's
    // position is known before the offsets are filled in.
    var extraSize = 0;
    foreach (var (_, (_, _, value)) in entries)
      if (value.Length > 4)
        extraSize += (extraSize & 1) + value.Length;

    var position = (long)ifdOffset + ifdSize + extraSize;
    position += position & 1;
    var offsets = new List<long>();
    foreach (var chunk in chunks) {
      offsets.Add(position);
      position += chunk.Length + (chunk.Length & 1);
    }

    var offsetTag = tiled ? DngDirectory.TagTileOffsets : DngDirectory.TagStripOffsets;
    var offsetEntry = entries[offsetTag];
    entries[offsetTag] = offsetEntry with { Value = offsets.SelectMany(static o => BitConverter.GetBytes((uint)o)).ToArray() };

    var result = new byte[position];
    result[0] = result[1] = (byte)'I';
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2), 42);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), ifdOffset);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(ifdOffset), (ushort)entries.Count);

    var pos = ifdOffset + 2;
    var extraPos = ifdOffset + ifdSize;
    foreach (var (tag, (entryType, entryCount, value)) in entries) {
      BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(pos), tag);
      BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(pos + 2), entryType);
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(pos + 4), entryCount);
      if (value.Length <= 4)
        value.CopyTo(result, pos + 8);
      else {
        extraPos += extraPos & 1;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(pos + 8), (uint)extraPos);
        value.CopyTo(result, extraPos);
        extraPos += value.Length;
      }
      pos += 12;
    }

    for (var i = 0; i < chunks.Count; ++i)
      chunks[i].CopyTo(result, offsets[i]);

    return result;
  }
}
