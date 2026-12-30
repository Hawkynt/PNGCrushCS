using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Sai2;

/// <summary>The small picture in a document (<c>thum</c>): a JPEG without its headers, each row of blocks with its size in front.</summary>
internal static class Sai2Thumbnail {

  public const string Tag = "thum";

  private const int _HeaderSize = 18;
  private const int _TableSize = 64;

  /// <summary>The small picture is shorter than this. A canvas that is so itself has none.</summary>
  private const int _Limit = 512;

  /// <summary>A row this long has its size in four bytes, the upper half first and marked.</summary>
  private const int _LongRow = 0x8000;

  /// <summary>What brightness is divided by, in the order of the file.</summary>
  private static readonly byte[] _Luminance = [
    2, 2, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 4, 4,
    4, 4, 4, 4, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6,
    6, 6, 6, 6, 8, 8, 8, 8, 8, 8, 8, 9, 9, 9, 9, 9,
    9, 10, 10, 10, 10, 10, 12, 12, 12, 12, 14, 14, 14, 16, 16, 16
  ];

  /// <summary>What colour is divided by, in the order of the file.</summary>
  private static readonly byte[] _Chrominance = [
    6, 6, 6, 6, 6, 6, 8, 8, 8, 8, 9, 9, 9, 9, 9, 12,
    12, 12, 12, 12, 12, 16, 16, 16, 16, 16, 16, 16, 19, 19, 19, 19,
    19, 19, 19, 19, 23, 23, 23, 23, 23, 23, 23, 27, 27, 27, 27, 27,
    27, 32, 32, 32, 32, 32, 37, 37, 37, 37, 37, 37, 37, 37, 37, 37
  ];

  /// <summary>Reads the small picture, or returns null where it is stored in a way that is not known.</summary>
  public static RawImage? Read(ReadOnlySpan<byte> data) {
    if (data.Length < _HeaderSize || !data[8..12].SequenceEqual("jssf"u8))
      return null;

    int width = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
    int height = BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);
    int channels = BinaryPrimitives.ReadUInt16LittleEndian(data[16..]);
    if (channels is not (1 or 3) || width == 0 || height == 0)
      return null;

    var tables = channels == 1 ? 1 : 2;
    data = data[_HeaderSize..];
    if (data.Length < tables * _TableSize)
      throw _Damaged();

    using var jpeg = new MemoryStream();
    JpegMarkerWriter.WriteSoi(jpeg);
    for (var table = 0; table < tables; ++table)
      JpegMarkerWriter.WriteDqt(jpeg, table, Array.ConvertAll(data.Slice(table * _TableSize, _TableSize).ToArray(), static value => (int)value));

    var components = new JpegComponentInfo[channels];
    var scans = new (byte, byte, byte)[channels];
    for (var i = 0; i < channels; ++i) {
      var table = (byte)(i == 0 ? 0 : 1);
      components[i] = new() { Id = (byte)(i + 1), HSamplingFactor = 1, VSamplingFactor = 1, QuantTableId = table };
      scans[i] = ((byte)(i + 1), table, table);
    }

    JpegMarkerWriter.WriteSof(jpeg, JpegMarker.SOF0, new() { Precision = 8, Width = width, Height = height, Components = components });
    JpegMarkerWriter.WriteDht(jpeg, 0, 0, new() { Bits = JpegStandardTables.DcLuminanceBits, Values = JpegStandardTables.DcLuminanceValues });
    JpegMarkerWriter.WriteDht(jpeg, 1, 0, new() { Bits = JpegStandardTables.AcLuminanceBits, Values = JpegStandardTables.AcLuminanceValues });
    if (tables > 1) {
      JpegMarkerWriter.WriteDht(jpeg, 0, 1, new() { Bits = JpegStandardTables.DcChrominanceBits, Values = JpegStandardTables.DcChrominanceValues });
      JpegMarkerWriter.WriteDht(jpeg, 1, 1, new() { Bits = JpegStandardTables.AcChrominanceBits, Values = JpegStandardTables.AcChrominanceValues });
    }

    JpegMarkerWriter.WriteDri(jpeg, _BlocksFor(width));
    JpegMarkerWriter.WriteSos(jpeg, new() { Components = scans, SpectralStart = 0, SpectralEnd = 63 });
    data = data[(tables * _TableSize)..];
    var rows = _BlocksFor(height);
    for (var row = 0; row < rows; ++row) {
      var size = _Take(ref data);
      if (size >= _LongRow)
        size = (size - _LongRow) << 16 | _Take(ref data);
      if (size > data.Length || _HasMarker(data[..size]))
        throw _Damaged();

      jpeg.Write(data[..size]);
      data = data[size..];
      if (row < rows - 1)
        JpegMarkerWriter.WriteMarker(jpeg, (byte)(JpegMarker.RST0 + row % 8));
    }

    JpegMarkerWriter.WriteEoi(jpeg);
    return JpegFile.ToRawImage(JpegReader.FromBytes(jpeg.ToArray()));
  }

  /// <summary>Makes the small picture of a large one, on white, or returns null for a canvas that is small itself.</summary>
  public static byte[]? Write(byte[] pixels, int width, int height) {
    var step = 1;
    while ((Math.Max(width, height) + step - 1) / step >= _Limit)
      step *= 2;
    if (step == 1)
      return null;

    var (columns, rows) = ((width + step - 1) / step, (height + step - 1) / step);
    var small = _Shrink(pixels, width, height, step, columns, rows);
    var image = JpegManagedEncoder.BuildImage(small, columns, rows, 100, JpegMode.Baseline, JpegSubsampling.Chroma444, false, null, [_Natural(_Luminance), _Natural(_Chrominance)]);
    image.RestartInterval = _BlocksFor(columns);
    var jpeg = JpegCoefficientWriter.Write(image, JpegMode.Baseline, false, true).AsSpan();

    using var target = new MemoryStream();
    using var writer = new BinaryWriter(target);
    writer.Write(columns);
    writer.Write(rows);
    writer.Write("jssf"u8);
    writer.Write((ushort)columns);
    writer.Write((ushort)rows);
    writer.Write((ushort)3);
    writer.Write(_Luminance);
    writer.Write(_Chrominance);

    // The packed rows are behind the last header and parted by restarts, up to the end of the picture.
    var scan = jpeg.LastIndexOf([(byte)0xFF, JpegMarker.SOS]);
    var rest = jpeg[(scan + 2 + BinaryPrimitives.ReadUInt16BigEndian(jpeg[(scan + 2)..]))..];
    for (var row = 0; row < _BlocksFor(rows); ++row) {
      var end = 0;
      while (rest[end] != 0xFF || rest[end + 1] == 0)
        ++end;

      if (end >= _LongRow)
        writer.Write((ushort)(_LongRow | end >> 16));
      writer.Write((ushort)end);
      writer.Write(rest[..end]);
      rest = rest[(end + 2)..];
    }

    Sai2Container.Align(target);
    return target.ToArray();
  }

  private static byte[] _Shrink(byte[] pixels, int width, int height, int step, int columns, int rows) {
    var result = new byte[columns * rows * 3];
    Sai2Parallel.For(rows, row => {
      for (var column = 0; column < columns; ++column) {
        var (right, bottom) = (Math.Min(width, (column + 1) * step), Math.Min(height, (row + 1) * step));
        for (var channel = 0; channel < 3; ++channel) {
          var (sum, count) = (0L, 0);
          for (var y = row * step; y < bottom; ++y)
            for (var x = column * step; x < right; ++x, ++count) {
              var at = (y * width + x) * 4;
              sum += pixels[at + channel] * pixels[at + 3] + 255 * (255 - pixels[at + 3]);
            }

          result[(row * columns + column) * 3 + channel] = (byte)((sum + count * 255L / 2) / (count * 255L));
        }
      }
    });
    return result;
  }

  private static int[] _Natural(byte[] values) {
    var result = new int[_TableSize];
    for (var i = 0; i < _TableSize; ++i)
      result[JpegZigZag.Order[i]] = values[i];
    return result;
  }

  /// <summary>Whether something else than packed pixels is in a row: behind a byte of 255 there is always a 0.</summary>
  private static bool _HasMarker(ReadOnlySpan<byte> row) {
    for (int at; (at = row.IndexOf((byte)0xFF)) >= 0; row = row[(at + 2)..])
      if (at + 1 >= row.Length || row[at + 1] != 0)
        return true;

    return false;
  }

  private static int _BlocksFor(int edge) => (edge + 7) / 8;

  private static int _Take(ref ReadOnlySpan<byte> data) {
    if (data.Length < 2)
      throw _Damaged();

    var result = BinaryPrimitives.ReadUInt16LittleEndian(data);
    data = data[2..];
    return result;
  }

  private static InvalidDataException _Damaged() => new("The small picture of the document is damaged.");
}
