using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Tiff;

/// <summary>Writes little-endian classic TIFF files: pages of strips or tiles, each with its directory.</summary>
/// <remarks>
/// Each page is laid out as its coded strips or tiles, then the values too long for a directory
/// entry, then the directory, whose next-directory field is patched once the following page is
/// placed. Everything a directory points at starts on a word boundary (TIFF 6.0, section 2), and the
/// entries are sorted by tag, which the specification requires of a writer.
/// </remarks>
internal static class TiffEncoder {

  internal const ushort TypeByte = 1, TypeAscii = 2, TypeShort = 3, TypeLong = 4, TypeRational = 5, TypeUndefined = 7;

  /// <summary>One directory entry: its tag, type, value count and value bytes in file order.</summary>
  internal readonly record struct Field(ushort Tag, ushort Type, uint Count, byte[] Value) {

    public static Field Short(ushort tag, params int[] values) {
      var bytes = new byte[values.Length * 2];
      for (var i = 0; i < values.Length; ++i)
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), (ushort)values[i]);
      return new(tag, TypeShort, (uint)values.Length, bytes);
    }

    public static Field Long(ushort tag, params long[] values) {
      var bytes = new byte[values.Length * 4];
      for (var i = 0; i < values.Length; ++i)
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), (uint)values[i]);
      return new(tag, TypeLong, (uint)values.Length, bytes);
    }

    /// <summary>A NUL-terminated ASCII string; characters outside ASCII become '?'.</summary>
    public static Field Ascii(ushort tag, string value) {
      var bytes = new byte[value.Length + 1];
      Encoding.ASCII.GetBytes(value, 0, value.Length, bytes, 0);
      return new(tag, TypeAscii, (uint)bytes.Length, bytes);
    }

    /// <summary>A positive number as the nearest rational with a denominator of at most 10000.</summary>
    public static Field Rational(ushort tag, double value) {
      var bytes = new byte[8];
      uint numerator, denominator = 1;
      if (Math.Abs(value - Math.Round(value)) < 1e-9 && value <= uint.MaxValue)
        numerator = (uint)Math.Round(value);
      else {
        denominator = 10000;
        numerator = (uint)Math.Min(Math.Round(value * denominator), uint.MaxValue);
      }

      BinaryPrimitives.WriteUInt32LittleEndian(bytes, numerator);
      BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), denominator);
      return new(tag, TypeRational, 1, bytes);
    }

    public static Field Bytes(ushort tag, ushort type, byte[] value) => new(tag, type, (uint)value.Length, value);
  }

  /// <summary>One page: its fields, without the strip or tile tables, and its coded strips or tiles.</summary>
  internal readonly record struct Page(List<Field> Fields, List<byte[]> Chunks, bool Tiled);

  /// <summary>Assembles the pages into one file.</summary>
  public static byte[] Write(IReadOnlyList<Page> pages) {
    using var ms = new MemoryStream();
    ms.Write([0x49, 0x49, 0x2A, 0x00, 0, 0, 0, 0]);

    // Where the pointer to the next directory goes: the header's first, then each directory's own.
    long patchAt = 4;
    var entry = new byte[12];
    foreach (var page in pages) {
      var offsets = new long[page.Chunks.Count];
      var counts = new long[page.Chunks.Count];
      for (var i = 0; i < page.Chunks.Count; ++i) {
        _Align(ms);
        offsets[i] = ms.Position;
        counts[i] = page.Chunks[i].Length;
        ms.Write(page.Chunks[i]);
      }

      var fields = new List<Field>(page.Fields) {
        Field.Long(page.Tiled ? TiffConstants.TagTileOffsets : TiffConstants.TagStripOffsets, offsets),
        Field.Long(page.Tiled ? TiffConstants.TagTileByteCounts : TiffConstants.TagStripByteCounts, counts),
      };
      fields.Sort((a, b) => a.Tag.CompareTo(b.Tag));

      // Values too long for the entry go first, each on a word boundary.
      var valueOffsets = new long[fields.Count];
      for (var i = 0; i < fields.Count; ++i) {
        if (fields[i].Value.Length <= 4)
          continue;

        _Align(ms);
        valueOffsets[i] = ms.Position;
        ms.Write(fields[i].Value);
      }

      _Align(ms);
      var directoryAt = ms.Position;
      if (directoryAt > uint.MaxValue)
        throw new InvalidOperationException("The pictures are too large for a classic TIFF file.");

      _Patch(ms, patchAt, (uint)directoryAt);

      _WriteUInt16(ms, (ushort)fields.Count);
      for (var i = 0; i < fields.Count; ++i) {
        var field = fields[i];
        Array.Clear(entry, 0, entry.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(entry, field.Tag);
        BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(2), field.Type);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(4), field.Count);
        if (field.Value.Length <= 4)
          field.Value.CopyTo(entry, 8);
        else
          BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(8), (uint)valueOffsets[i]);
        ms.Write(entry);
      }

      patchAt = ms.Position;
      _WriteUInt32(ms, 0);
    }

    return ms.ToArray();
  }

  /// <summary>The fields every page carries, for contiguous samples of one depth.</summary>
  public static List<Field> BaseFields(int width, int height, int samplesPerPixel, int bitsPerSample, ushort compression,
    ushort photometric, bool predictor, int tileWidth, int tileHeight, int rowsPerStrip, byte[]? colorMap) {
    var bits = new int[samplesPerPixel];
    Array.Fill(bits, bitsPerSample);

    var fields = new List<Field> {
      Field.Long(TiffConstants.TagImageWidth, width),
      Field.Long(TiffConstants.TagImageLength, height),
      Field.Short(TiffConstants.TagBitsPerSample, bits),
      Field.Short(TiffConstants.TagCompression, compression),
      Field.Short(TiffConstants.TagPhotometric, photometric),
      Field.Short(TiffConstants.TagOrientation, TiffConstants.OrientationTopLeft),
      Field.Short(TiffConstants.TagSamplesPerPixel, samplesPerPixel),
      Field.Short(TiffConstants.TagPlanarConfig, TiffConstants.PlanarConfigContig),
    };

    if (tileWidth > 0 && tileHeight > 0) {
      fields.Add(Field.Long(TiffConstants.TagTileWidth, tileWidth));
      fields.Add(Field.Long(TiffConstants.TagTileLength, tileHeight));
    } else
      fields.Add(Field.Long(TiffConstants.TagRowsPerStrip, rowsPerStrip));

    if (predictor)
      fields.Add(Field.Short(TiffConstants.TagPredictor, TiffConstants.PredictorHorizontal));

    // Samples beyond what the photometric interpretation uses must be declared (TIFF 6.0, section 7);
    // this writer only produces them as alpha.
    var colorSamples = photometric == TiffConstants.PhotometricRgb ? 3 : 1;
    if (samplesPerPixel > colorSamples) {
      var extra = new int[samplesPerPixel - colorSamples];
      Array.Fill(extra, TiffConstants.ExtraSampleUnassociatedAlpha);
      fields.Add(Field.Short(TiffConstants.TagExtraSamples, extra));
    }

    if (colorMap != null && photometric == TiffConstants.PhotometricPalette) {
      var entries = 1 << bitsPerSample;
      var map = new int[entries * 3];
      for (var i = 0; i < entries && i * 3 + 2 < colorMap.Length; ++i) {
        map[i] = colorMap[i * 3] * 257;
        map[entries + i] = colorMap[i * 3 + 1] * 257;
        map[entries * 2 + i] = colorMap[i * 3 + 2] * 257;
      }

      fields.Add(Field.Short(TiffConstants.TagColorMap, map));
    }

    return fields;
  }

  private static void _Align(MemoryStream ms) {
    if ((ms.Position & 1) != 0)
      ms.WriteByte(0);
  }

  private static void _Patch(MemoryStream ms, long at, uint value) {
    var end = ms.Position;
    ms.Position = at;
    _WriteUInt32(ms, value);
    ms.Position = end;
  }

  private static void _WriteUInt16(MemoryStream ms, ushort value) {
    Span<byte> bytes = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
    ms.Write(bytes);
  }

  private static void _WriteUInt32(MemoryStream ms, uint value) {
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
    ms.Write(bytes);
  }
}
