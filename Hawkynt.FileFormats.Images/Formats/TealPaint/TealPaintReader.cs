using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using FileFormat.Core;

namespace FileFormat.TealPaint;

/// <summary>Reads TealPaint databases.</summary>
public static partial class TealPaintReader {

  public static TealPaintFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("TealPaint database not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static TealPaintFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static TealPaintFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static TealPaintFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < TealPaintFile.HeaderSize)
      throw new InvalidDataException("Data too small for a Palm database header.");
    if (!data[60..68].SequenceEqual("DataTlPt"u8))
      throw new InvalidDataException("Not a TealPaint database: type and creator are not DataTlPt.");

    var count = BinaryPrimitives.ReadUInt16BigEndian(data[76..]);
    if (count == 0)
      throw new InvalidDataException("TealPaint database holds no records.");

    var tableEnd = TealPaintFile.HeaderSize + count * 8L;
    if (tableEnd > data.Length)
      throw new InvalidDataException($"TealPaint record table of {count} entries is truncated.");

    var offsets = new long[count];
    for (var i = 0; i < count; ++i) {
      offsets[i] = BinaryPrimitives.ReadUInt32BigEndian(data[(TealPaintFile.HeaderSize + i * 8)..]);
      if (offsets[i] < tableEnd || offsets[i] >= data.Length || (i > 0 && offsets[i] <= offsets[i - 1]))
        throw new InvalidDataException($"TealPaint record {i} has offset {offsets[i]}, outside the file or out of order.");
    }

    var records = new TealPaintRecord[count];
    for (var i = 0; i < count; ++i) {
      var entry = data[(TealPaintFile.HeaderSize + i * 8)..];
      var end = i + 1 < count ? offsets[i + 1] : data.Length;
      var record = new TealPaintRecord(entry[4], (entry[5] << 16) | (entry[6] << 8) | entry[7], data[(int)offsets[i]..(int)end].ToArray());
      _Check(record, i);
      records[i] = record;
    }

    return new() {
      Header = data[..76].ToArray(),
      Gap = data[(int)tableEnd..(int)offsets[0]].ToArray(),
      Records = records,
      Images = _Group(records),
    };
  }

  private static void _Check(TealPaintRecord record, int index) {
    var length = record.Data.Length;
    if (length < 22 || record.ThumbnailOffset < 22 || record.ThumbnailOffset > length)
      throw new InvalidDataException($"TealPaint record {index} is too short for its header.");
    if (record.ThumbnailOffset < TealPaintRecord.HeaderSize && length < 26)
      throw new InvalidDataException($"TealPaint record {index} is too short for its size fields.");
    if (record.BodyOffset > length || record.BodySize > length - record.BodyOffset)
      throw new InvalidDataException($"TealPaint record {index} body runs past the record.");
    if (record.NameOffset >= length || Array.IndexOf(record.Data, (byte)0, (int)record.NameOffset) < 0)
      throw new InvalidDataException($"TealPaint record {index} name is not terminated within the record.");
    if (record.Depth is not (1 or 2 or 4 or 8 or 16))
      throw new InvalidDataException($"TealPaint record {index} has depth {record.Depth}.");
    if (record.Compression > 1)
      throw new InvalidDataException($"TealPaint record {index} compression {record.Compression} is not known.");
    if (record.Width == 0 || record.Height == 0)
      throw new InvalidDataException($"TealPaint record {index} is {record.Width}×{record.Height}.");
  }

  [GeneratedRegex(@"^#\((\d+),(\d+)\) - (\d+)x(\d+) (?:\{(\d+)/(\d+)\} )?(.*)$", RegexOptions.Singleline)]
  private static partial Regex _TileName();

  /// <summary>Groups records into pictures as paintlib does: a picture starts at tile (0, 0) of its first layer.</summary>
  private static TealPaintImage[] _Group(TealPaintRecord[] records) {
    var images = new List<TealPaintImage>();
    for (var i = 0; i < records.Length; ++i) {
      var name = records[i].Name;
      var match = _TileName().Match(name);
      if (!match.Success || int.Parse(match.Groups[3].Value) == 0 || int.Parse(match.Groups[4].Value) == 0) {
        images.Add(new(name, records[i].Width, records[i].Height, records[i].Depth, i, 1, 1, 1, false));
        continue;
      }

      var column = int.Parse(match.Groups[1].Value);
      var row = int.Parse(match.Groups[2].Value);
      var layer = match.Groups[5].Success ? int.Parse(match.Groups[5].Value) : 0;
      if (column != 0 || row != 0 || layer > 1)
        continue;

      var width = int.Parse(match.Groups[3].Value);
      var height = int.Parse(match.Groups[4].Value);
      var layers = match.Groups[6].Success && int.Parse(match.Groups[6].Value) > 0 ? int.Parse(match.Groups[6].Value) : 1;
      var image = new TealPaintImage(match.Groups[7].Value, width, height, records[i].Depth, i,
        (width + TealPaintImage.TileSize - 1) / TealPaintImage.TileSize, (height + TealPaintImage.TileSize - 1) / TealPaintImage.TileSize, layers, true);
      if (i + (long)image.RecordCount > records.Length)
        throw new InvalidDataException($"TealPaint picture '{image.Title}' needs {image.RecordCount} records from {i}; the database has {records.Length}.");

      images.Add(image);
    }

    if (images.Count == 0)
      throw new InvalidDataException("TealPaint database holds no picture.");

    return [.. images];
  }
}
