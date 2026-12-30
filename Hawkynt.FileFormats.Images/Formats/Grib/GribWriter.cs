using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Jpeg2000;
using FileFormat.Png;

namespace FileFormat.Grib;

/// <summary>Puts files together from messages, and messages from numbers.</summary>
internal static class GribWriter {

  /// <summary>What precedes the name of a colour in the local section of a message this package wrote.</summary>
  public const string ChannelMark = "color_interpretation=";

  private const int _MASTER_TABLES = 30;

  public static byte[] ToBytes(GribFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Messages.Count == 0)
      throw new ArgumentException("A GRIB file has at least one message.", nameof(file));

    using var output = new MemoryStream();
    foreach (var message in file.Messages) {
      output.Write(message.Preamble);
      output.Write(message.Data);
    }

    output.Write(file.Trailer);
    return output.ToArray();
  }

  /// <summary>What a new message says besides its numbers.</summary>
  /// <param name="Grid">The grid, which decides the edition.</param>
  /// <param name="Discipline">The discipline of GRIB 2.</param>
  /// <param name="Identification">Section 1, or <c>null</c> for one that says nothing.</param>
  /// <param name="Product">Section 4 of GRIB 2, or <c>null</c> for one that says nothing.</param>
  /// <param name="Channel">Which colour of a picture the field is, or <c>null</c>.</param>
  public sealed record Header(GribGrid Grid, int Discipline = 255, byte[]? Identification = null, byte[]? Product = null, string? Channel = null);

  /// <summary>Makes a message of numbers in stored order, <see cref="double.NaN"/> where a point has none.</summary>
  /// <param name="header">What the message says besides.</param>
  /// <param name="values">The numbers.</param>
  /// <param name="packing">How they are packed.</param>
  /// <param name="bits">How many bits each gets, or 0 to choose.</param>
  /// <param name="isWhole">Whether whole numbers from 0 to 65535 are to be told from others by how they are packed.</param>
  public static GribMessage Create(Header header, double[] values, GribPacking packing, int bits, bool isWhole) {
    if (header.Grid.PointCount != values.Length)
      throw new ArgumentException($"There are {values.Length} numbers for a grid of {header.Grid.PointCount} points.", nameof(values));

    var known = Array.FindAll(values, double.IsFinite);
    var bitmap = known.Length == values.Length ? null : new byte[(values.Length + 7) / 8];
    for (var i = 0; bitmap != null && i < values.Length; ++i)
      if (double.IsFinite(values[i]))
        bitmap[i >> 3] |= (byte)(0x80 >> (i & 7));

    var data = header.Grid.Edition == 1 ? _First(header, known, values.Length, bitmap, packing, bits, isWhole) : _Second(header, known, bitmap, packing, bits, isWhole);
    return GribReader.FromSpan(data).Messages[0];
  }

  /// <summary>Whole numbers and what makes the values of them.</summary>
  private sealed record _Packed(uint[] Numbers, int Bits, double Reference, int Binary);

  /// <summary>Turns values into whole numbers of a width.</summary>
  /// <param name="values">The values.</param>
  /// <param name="bits">The width, or 0 for as many as whole numbers need, and 24 otherwise.</param>
  /// <param name="isWhole">Whether values that are whole numbers are to be stored as they are.</param>
  /// <param name="floor">Finds the largest number not above another that the edition can write.</param>
  private static _Packed _Pack(double[] values, int bits, bool isWhole, Func<double, double> floor) {
    if (values.Length == 0)
      return new([], 0, 0, 0);

    var (lowest, highest) = (values.Min(), values.Max());
    if (isWhole && lowest >= 0 && highest <= ushort.MaxValue && Array.TrueForAll(values, double.IsInteger)) {
      var needed = highest <= byte.MaxValue ? 8 : 16;
      return new([.. values.Select(static v => (uint)v)], Math.Max(needed, bits), 0, 0);
    }

    var reference = floor(lowest);
    if (!double.IsFinite(reference))
      throw new ArgumentOutOfRangeException(nameof(values), $"GRIB cannot pack numbers as low as {lowest}.");

    if (bits == 0)
      bits = 24;

    var most = (1L << bits) - 1;
    var span = highest - reference;
    if (!double.IsFinite(span))
      throw new ArgumentOutOfRangeException(nameof(values), $"GRIB cannot pack numbers from {lowest} to {highest}.");

    var binary = span > 0 ? Math.Max((int)Math.Floor(Math.Log2(span / most)), -1000) : 0;
    while (Math.Round(Math.ScaleB(span, -binary)) > most)
      ++binary;

    return new([.. values.Select(v => (uint)Math.Round(Math.ScaleB(v - reference, -binary)))], bits, reference, binary);
  }

  private static byte[] _Bits(uint[] numbers, int bits) {
    var result = new byte[checked((int)(((long)numbers.Length * bits + 7) / 8))];
    var at = 0L;
    foreach (var number in numbers)
      for (var bit = bits - 1; bit >= 0; --bit, ++at)
        if ((number >> bit & 1) != 0)
          result[at >> 3] |= (byte)(0x80 >> (int)(at & 7));

    return result;
  }

  // ------------------------------------------------------------------------------------------
  // GRIB 1
  // ------------------------------------------------------------------------------------------

  private static double _FloorToIbm(double value) {
    Span<byte> stored = stackalloc byte[4];
    GribNumbers.PutUnsigned(stored, 0, 4, GribNumbers.ToIbmFloat(value));
    return GribNumbers.IbmFloat(stored, 0);
  }

  private static byte[] _First(Header header, double[] values, int points, byte[]? bitmap, GribPacking packing, int bits, bool isWhole) {
    if (packing != GribPacking.Simple)
      throw new NotSupportedException($"GRIB 1 messages are written with simple packing, not {packing}.");

    var identification = header.Identification?.ToArray() ?? _EmptyFirst();
    if (identification.Length < 28)
      throw new ArgumentException("The product definition of a GRIB 1 message has at least 28 bytes.", nameof(header));

    // The grid is in the message, the bitmap only where points lack a number, and numbers are not scaled by tens.
    identification[7] = (byte)(0x80 | (bitmap != null ? 0x40 : 0));
    GribNumbers.PutSigned(identification, 26, 2, 0);

    var packed = _Pack(values, bits, isWhole, _FloorToIbm);
    var numbers = _Bits(packed.Numbers, packed.Bits);

    // Sections of GRIB 1 have an even length, and say how many bits at the end mean nothing.
    var map = Array.Empty<byte>();
    if (bitmap != null) {
      map = new byte[6 + bitmap.Length + (bitmap.Length & 1)];
      GribNumbers.PutUnsigned(map, 0, 3, (uint)map.Length);
      map[3] = (byte)((map.Length - 6) * 8 - points);
      bitmap.CopyTo(map, 6);
    }

    var data = new byte[11 + numbers.Length + (numbers.Length & 1 ^ 1)];
    data[3] = (byte)((data.Length - 11) * 8L - (long)packed.Numbers.Length * packed.Bits);
    GribNumbers.PutSigned(data, 4, 2, packed.Binary);
    GribNumbers.PutUnsigned(data, 6, 4, GribNumbers.ToIbmFloat(packed.Reference));
    data[10] = (byte)packed.Bits;
    numbers.CopyTo(data, 11);

    var length = 8L + identification.Length + header.Grid.Section.Length + map.Length + data.Length + 4;
    var stated = (uint)data.Length;
    if (length >= GribReader.LARGE) {
      // Three bytes hold no such length: it is stated in units of 120, and by the data how much that is too many.
      var units = (length - 4 + GribReader.LARGE_UNIT - 1) / GribReader.LARGE_UNIT;
      if (units >= GribReader.LARGE || map.Length >= 1 << 24)
        throw new NotSupportedException($"A GRIB 1 message of {length} bytes is too large; GRIB 2 has room for it.");

      stated = (uint)(units * GribReader.LARGE_UNIT - (length - 4));
      length = GribReader.LARGE | units;
    }

    GribNumbers.PutUnsigned(data, 0, 3, stated);
    var start = new byte[8];
    "GRIB"u8.CopyTo(start);
    GribNumbers.PutUnsigned(start, 4, 3, (uint)length);
    start[7] = 1;
    return [.. start, .. identification, .. header.Grid.Section, .. map, .. data, .. "7777"u8];
  }

  private static byte[] _EmptyFirst() {
    var result = new byte[28];
    GribNumbers.PutUnsigned(result, 0, 3, 28);
    result[3] = 3;
    result.AsSpan(4, 6).Fill(255);
    (result[12], result[13], result[14], result[17], result[24]) = (70, 1, 1, 1, 20);
    return result;
  }

  // ------------------------------------------------------------------------------------------
  // GRIB 2
  // ------------------------------------------------------------------------------------------

  private static byte[] _Section(int number, ReadOnlySpan<byte> content) {
    var result = new byte[5 + content.Length];
    GribNumbers.PutUnsigned(result, 0, 4, (uint)result.Length);
    result[4] = (byte)number;
    content.CopyTo(result.AsSpan(5));
    return result;
  }

  private static double _FloorToFloat(double value) {
    var result = (float)value;
    return result > value ? MathF.BitDecrement(result) : result;
  }

  private static byte[] _Second(Header header, double[] values, byte[]? bitmap, GribPacking packing, int bits, bool isWhole) {
    var (description, data) = packing == GribPacking.IeeeFloat ? _Floats(values, bits) : _Whole(header.Grid, values, bitmap != null, packing, bits, isWhole);
    var body = new List<byte[]> { header.Identification ?? _EmptyIdentification() };
    if (header.Channel != null)
      body.Add(_Section(2, Encoding.ASCII.GetBytes(ChannelMark + header.Channel)));

    var count = new byte[4];
    GribNumbers.PutUnsigned(count, 0, 4, (uint)values.Length);
    body.Add(header.Grid.Section.ToArray());
    body.Add(header.Product ?? _EmptyProduct());
    body.Add(_Section(5, [.. count, .. description]));
    body.Add(_Section(6, bitmap == null ? [255] : [0, .. bitmap]));
    body.Add(_Section(7, data));

    var result = new byte[checked(16 + body.Sum(static s => s.Length) + 4)];
    "GRIB"u8.CopyTo(result);
    result[4] = result[5] = 255;
    result[6] = (byte)header.Discipline;
    result[7] = 2;
    GribNumbers.PutUnsigned(result, 12, 4, (uint)result.Length);
    var at = 16;
    foreach (var section in body) {
      section.CopyTo(result, at);
      at += section.Length;
    }

    "7777"u8.CopyTo(result.AsSpan(at));
    return result;
  }

  private static (byte[] Description, byte[] Data) _Floats(double[] values, int bits) {
    var isDouble = bits > 32;
    var size = isDouble ? 8 : 4;
    var data = new byte[checked(values.Length * size)];
    for (var i = 0; i < values.Length; ++i)
      if (isDouble)
        System.Buffers.Binary.BinaryPrimitives.WriteDoubleBigEndian(data.AsSpan(i * 8), values[i]);
      else
        GribNumbers.PutFloat(data, i * 4, (float)values[i]);

    return ([0, 4, (byte)(isDouble ? 2 : 1)], data);
  }

  private static (byte[] Description, byte[] Data) _Whole(GribGrid grid, double[] values, bool hasBitmap, GribPacking packing, int bits, bool isWhole) {
    var packed = _Pack(values, bits, isWhole, _FloorToFloat);

    // Pictures have the size of the grid only where every point is in them.
    var isGrid = !hasBitmap && grid.RowLengths == null && (grid.ScanningMode & 0x20) == 0;
    var (width, height) = isGrid ? (grid.Width, grid.Height) : (values.Length, 1);
    if (values.Length == 0)
      packing = GribPacking.Simple;

    var (template, data) = packing switch {
      GribPacking.Simple => (0, _Bits(packed.Numbers, packed.Bits)),
      GribPacking.Png => (41, _Png(ref packed, width, height)),
      GribPacking.Jpeg2000 when packed.Bits <= 24 => (40, Jpeg2000Writer.ToCodestreamBytes(width, height, packed.Bits, Array.ConvertAll(packed.Numbers, static n => (int)n))),
      GribPacking.Jpeg2000 => throw new NotSupportedException($"JPEG 2000 is written with up to 24 bits a number, not {packed.Bits}."),
      _ => throw new NotSupportedException($"GRIB 2 messages are not written with {packing} packing."),
    };

    var description = new byte[template == 40 ? 14 : 12];
    description[1] = (byte)template;
    GribNumbers.PutFloat(description, 2, (float)packed.Reference);
    GribNumbers.PutSigned(description, 6, 2, packed.Binary);
    description[10] = (byte)packed.Bits;

    // Whether the numbers were whole or not before, by code table 5.1; and a lossless codestream without a ratio.
    description[11] = (byte)(isWhole ? 1 : 0);
    if (template == 40)
      description[13] = 255;

    return (description, data);
  }

  private static byte[] _Png(ref _Packed packed, int width, int height) {
    // PNG has whole bytes: grey of one or two, and colours of three or four.
    var bytes = (packed.Bits + 7) / 8;
    packed = packed with { Bits = bytes * 8 };
    var numbers = packed.Numbers;
    var rows = new byte[height][];
    for (int y = 0, i = 0; y < height; ++y) {
      var row = rows[y] = new byte[checked(width * bytes)];
      for (var x = 0; x < width; ++x, ++i)
        GribNumbers.PutUnsigned(row, x * bytes, bytes, numbers[i]);
    }

    return PngWriter.ToBytes(new() {
      Width = width, Height = height, BitDepth = bytes == 2 ? 16 : 8, PixelData = rows,
      ColorType = bytes switch { <= 2 => PngColorType.Grayscale, 3 => PngColorType.RGB, _ => PngColorType.RGBA },
    });
  }

  /// <summary>Section 1 of a message that knows neither a centre nor a time.</summary>
  private static byte[] _EmptyIdentification() {
    var content = new byte[16];
    content.AsSpan(0, 4).Fill(255);
    content[4] = _MASTER_TABLES;
    GribNumbers.PutUnsigned(content, 7, 2, 1970);
    (content[9], content[10], content[14], content[15]) = (1, 1, 255, 255);
    return _Section(1, content);
  }

  /// <summary>Section 4 of a message that does not know what its numbers are: template 4.0 with all else missing.</summary>
  private static byte[] _EmptyProduct() {
    var content = new byte[29];
    content.AsSpan(4).Fill(255);
    content[12] = 1;
    content.AsSpan(13, 4).Clear();
    return _Section(4, content);
  }
}
