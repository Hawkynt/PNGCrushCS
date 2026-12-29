using System;
using System.IO;
using System.Runtime.InteropServices;
using FileFormat.Hdf5;
using FileFormat.Jpeg2000.Codec;
using FileFormat.Png;

namespace FileFormat.Grib;

/// <summary>The offset and the scales between packed numbers and values.</summary>
internal readonly record struct GribScale(double Reference, int Binary, int Decimal) {

  public double[] Apply(ReadOnlySpan<long> packed) {
    var result = new double[packed.Length];
    var (two, ten) = (GribNumbers.PowerOfTwo(this.Binary), GribNumbers.PowerOfTen(-this.Decimal));
    for (var i = 0; i < packed.Length; ++i)
      result[i] = packed[i] == GribUnpacker.Missing ? double.NaN : (packed[i] * two + this.Reference) * ten;

    return result;
  }

  public double Apply(long packed) => (packed * GribNumbers.PowerOfTwo(this.Binary) + this.Reference) * GribNumbers.PowerOfTen(-this.Decimal);
}

/// <summary>Unpacks the numbers of GRIB 2, by the templates of its section 5.</summary>
/// <remarks>Converted from the accessors of ecCodes (Apache-2.0).</remarks>
internal static class GribUnpacker {

  /// <summary>Stands for a point without a value among packed numbers.</summary>
  public const long Missing = long.MaxValue;

  public static GribPacking PackingOf(int template) => template switch {
    0 => GribPacking.Simple,
    2 => GribPacking.Complex,
    3 => GribPacking.SpatialDifferencing,
    4 => GribPacking.IeeeFloat,
    40 or 40000 => GribPacking.Jpeg2000,
    41 or 40010 => GribPacking.Png,
    42 => GribPacking.Ccsds,
    50 or 51 or 53 => GribPacking.Spectral,
    61 => GribPacking.Logarithmic,
    200 => GribPacking.RunLength,
    _ => GribPacking.Unknown,
  };

  /// <summary>Unpacks a field.</summary>
  /// <param name="section">Section 5, which says how the numbers are packed.</param>
  /// <param name="data">What section 7 holds.</param>
  /// <param name="count">How many numbers there are, without the points a bitmap leaves out.</param>
  /// <returns>The values, and <see cref="double.NaN"/> where the packing itself says that there is none.</returns>
  public static double[] Unpack(ReadOnlySpan<byte> section, ReadOnlySpan<byte> data, int count) {
    var template = (int)GribNumbers.Unsigned(section, 9, 2);
    var packing = PackingOf(template);
    switch (packing) {
      case GribPacking.IeeeFloat:
        return ReadFloats(data, count, (int)GribNumbers.Unsigned(section, 11, 1));
      case GribPacking.RunLength:
        return _ReadRuns(section, data, count);
      case GribPacking.Spectral or GribPacking.Unknown:
        throw new NotSupportedException($"This GRIB field is packed by template 5.{template}, which is not read.");
    }

    var scale = ScaleOf(section);
    var bits = section[19];
    if (packing is GribPacking.Complex or GribPacking.SpatialDifferencing)
      return scale.Apply(_ReadGroups(section, data, count, packing == GribPacking.SpatialDifferencing));

    if (bits > 32)
      throw new InvalidDataException($"A GRIB field is packed with {bits} bits a number.");

    var packed = new long[count];
    if (bits != 0 && !(packing == GribPacking.Ccsds && data.IsEmpty))
      switch (packing) {
        case GribPacking.Jpeg2000:
          _ReadJpeg2000(data, packed);
          break;
        case GribPacking.Png:
          _ReadPng(data, bits, packed);
          break;
        case GribPacking.Ccsds:
          _ReadCcsds(section, data, bits, packed);
          break;
        default:
          var reader = new GribBitReader(data);
          reader.Read(bits, packed);
          break;
      }

    var result = scale.Apply(packed);
    if (packing != GribPacking.Logarithmic)
      return result;

    var added = GribNumbers.Float(section, 20);
    for (var i = 0; i < result.Length; ++i)
      result[i] = Math.Exp(result[i]) - added;

    return result;
  }

  public static GribScale ScaleOf(ReadOnlySpan<byte> section) {
    var result = new GribScale(GribNumbers.Float(section, 11), GribNumbers.Signed(section, 15, 2), GribNumbers.Signed(section, 17, 2));
    if (section.Length < 20 || !double.IsFinite(result.Reference))
      throw new InvalidDataException("A GRIB field does not say how its numbers are scaled.");

    return result;
  }

  /// <summary>Reads floating-point numbers of 32 (precision 1) or 64 bits (precision 2).</summary>
  public static double[] ReadFloats(ReadOnlySpan<byte> data, int count, int precision) {
    if (precision is not (1 or 2))
      throw new NotSupportedException($"Floating-point numbers of precision {precision} in a GRIB field are not read.");

    var size = precision * 4;
    if ((long)count * size > data.Length)
      throw new InvalidDataException($"A GRIB field of {count} numbers has {data.Length} bytes.");

    var result = new double[count];
    for (var i = 0; i < count; ++i)
      result[i] = size == 4
        ? System.Buffers.Binary.BinaryPrimitives.ReadSingleBigEndian(data[(i * 4)..])
        : System.Buffers.Binary.BinaryPrimitives.ReadDoubleBigEndian(data[(i * 8)..]);

    return result;
  }

  private static long[] _ReadGroups(ReadOnlySpan<byte> section, ReadOnlySpan<byte> data, int count, bool isDifferenced) {
    var bits = section[19];
    var missing = (int)GribNumbers.Unsigned(section, 22, 1);
    var groups = GribNumbers.Unsigned(section, 31, 4);
    int widthBase = (int)GribNumbers.Unsigned(section, 35, 1), widthBits = (int)GribNumbers.Unsigned(section, 36, 1);
    long lengthBase = GribNumbers.Unsigned(section, 37, 4), lengthStep = GribNumbers.Unsigned(section, 41, 1), lastLength = GribNumbers.Unsigned(section, 42, 4);
    var lengthBits = (int)GribNumbers.Unsigned(section, 46, 1);
    var order = isDifferenced ? (int)GribNumbers.Unsigned(section, 47, 1) : 0;
    var octets = isDifferenced ? (int)GribNumbers.Unsigned(section, 48, 1) : 0;
    if (missing > 2 || isDifferenced && (order is not (1 or 2) || octets > 4))
      throw new InvalidDataException($"A GRIB field has differences of order {order} in {octets} bytes and way {missing} of leaving out values.");

    var packed = new long[count];
    if (groups == 0)
      return packed;
    if (groups > count)
      throw new InvalidDataException($"A GRIB field of {count} numbers has {groups} groups.");

    var reader = new GribBitReader(data);
    Span<long> first = stackalloc long[2];
    var bias = 0L;
    for (var i = 0; i < order; ++i)
      first[i] = reader.Read(octets * 8);
    if (order > 0 && octets > 0) {
      var sign = 1L << octets * 8 - 1;
      bias = reader.Read(octets * 8);
      if ((bias & sign) != 0)
        bias = -(bias & sign - 1);
    }

    var bases = reader.ReadPadded((int)groups, bits);
    var widths = reader.ReadPadded((int)groups, widthBits);
    var lengths = reader.ReadPadded((int)groups, lengthBits);
    var at = 0;
    for (var g = 0; g < bases.Length; ++g) {
      var width = widthBase + (long)widths[g];
      var length = g == bases.Length - 1 ? lastLength : lengthBase + lengths[g] * lengthStep;
      if (width > 32 || length > count - at)
        throw new InvalidDataException($"A GRIB field has a group of {length} numbers with {width} bits at number {at} of {count}.");

      var group = packed.AsSpan(at, (int)length);
      reader.Read((int)width, group, bases[g]);
      at += (int)length;
      if (missing == 0)
        continue;

      // The highest numbers of a group stand for no value; one without bits of its own says it with its base.
      var highest = (1L << (int)(width == 0 ? bits : width)) - 1 + (width == 0 ? 0 : bases[g]);
      for (var i = 0; i < group.Length; ++i)
        if (group[i] == highest || missing == 2 && group[i] == highest - 1)
          group[i] = Missing;
    }

    if (at != count)
      throw new InvalidDataException($"The groups of a GRIB field have {at} numbers instead of {count}.");

    if (order > 0)
      _AddUp(packed, order, bias, first);

    return packed;
  }

  /// <summary>Turns differences back into numbers, passing over the points without a value.</summary>
  private static void _AddUp(long[] packed, int order, long bias, ReadOnlySpan<long> first) {
    var seen = 0;
    long last = 0, before = 0;
    for (var i = 0; i < packed.Length; ++i) {
      if (packed[i] == Missing)
        continue;

      var value = seen < order ? first[seen] : unchecked(packed[i] + bias + (order == 1 ? last : 2 * last - before));
      ++seen;
      (before, last) = (last, value);
      packed[i] = value;
    }
  }

  private static double[] _ReadRuns(ReadOnlySpan<byte> section, ReadOnlySpan<byte> data, int count) {
    var bits = (int)GribNumbers.Unsigned(section, 11, 1);
    var highest = GribNumbers.Unsigned(section, 12, 2);
    var levels = (int)GribNumbers.Unsigned(section, 14, 2);
    var scale = GribNumbers.PowerOfTen(-GribNumbers.Signed(section, 16, 1));
    if (bits is 0 or > 16 || highest > levels || highest >= 1u << bits)
      throw new InvalidDataException($"A GRIB field of runs has {bits} bits and {highest} of {levels} levels.");

    var values = new double[levels + 1];
    values[0] = double.NaN;
    for (var i = 0; i < levels; ++i)
      values[i + 1] = GribNumbers.Unsigned(section, 17 + 2 * i, 2) * scale;

    var result = new double[count];
    var reader = new GribBitReader(data);
    var range = (1L << bits) - 1 - highest;
    var at = 0;
    uint? next = null;
    while (at < count) {
      var level = next ?? reader.Read(bits);
      next = null;
      if (level > highest)
        throw new InvalidDataException("A GRIB field of runs starts with a length.");

      var length = 1L;
      for (var factor = 1L; reader.BitsLeft >= bits; factor = Math.Min(factor * range, int.MaxValue)) {
        var digit = reader.Read(bits);
        if (digit <= highest) {
          next = digit;
          break;
        }

        length += factor * (digit - highest - 1);
        if (length > count - at)
          break;
      }

      if (length > count - at)
        throw new InvalidDataException($"A GRIB field of {count} numbers has a run beyond its end.");

      result.AsSpan(at, (int)length).Fill(values[level]);
      at += (int)length;
    }

    return result;
  }

  private static void _ReadJpeg2000(ReadOnlySpan<byte> data, long[] packed) {
    // The size stands at the start (SOC and SIZ of ISO/IEC 15444-1 A.5) and has to be that of the grid, before anything is made for it.
    if (data.Length < 24 || data[0] != 0xFF || data[1] != 0x4F)
      throw new InvalidDataException("A GRIB field does not hold the JPEG 2000 codestream it states.");

    var width = (long)GribNumbers.Unsigned(data, 8, 4) - GribNumbers.Unsigned(data, 16, 4);
    var height = (long)GribNumbers.Unsigned(data, 12, 4) - GribNumbers.Unsigned(data, 20, 4);
    if (width <= 0 || height <= 0 || width > packed.Length || width * height != packed.Length)
      throw new InvalidDataException($"A GRIB field of {packed.Length} numbers holds a JPEG 2000 picture of {width}x{height}.");

    Jp2DecodedImage decoded;
    try {
      decoded = Jp2CodestreamDecoder.Decode(data.ToArray(), 0, data.Length);
    } catch (Exception e) when (e is InvalidOperationException or ArgumentException or IndexOutOfRangeException or OverflowException) {
      throw new InvalidDataException("The JPEG 2000 codestream of a GRIB field is damaged.", e);
    }

    var plane = decoded.Planes[0];
    if (plane.Length != packed.Length)
      throw new InvalidDataException($"A GRIB field of {packed.Length} numbers holds {plane.Length} in JPEG 2000.");

    var component = decoded.Components[0];
    var shift = component.Signed ? 0 : 1L << component.Precision - 1;
    for (var i = 0; i < plane.Length; ++i)
      packed[i] = plane[i] + shift;
  }

  private static void _ReadPng(ReadOnlySpan<byte> data, int bits, long[] packed) {
    if (data.Length < 24)
      throw new InvalidDataException("A GRIB field does not hold the PNG picture it states.");

    var (width, height) = ((long)GribNumbers.Unsigned(data, 16, 4), (long)GribNumbers.Unsigned(data, 20, 4));
    if (width == 0 || width > packed.Length || width * height != packed.Length)
      throw new InvalidDataException($"A GRIB field of {packed.Length} numbers holds a PNG picture of {width}x{height}.");

    var picture = PngReader.FromSpan(data);
    var depth = picture.BitDepth * picture.ColorType switch { PngColorType.Grayscale or PngColorType.Palette => 1, PngColorType.GrayscaleAlpha => 2, PngColorType.RGB => 3, _ => 4 };
    if (depth > 32 || picture.PixelData is not { } rows)
      throw new InvalidDataException($"A GRIB field of {bits} bits holds a PNG picture of {depth} bits.");

    var at = 0;
    foreach (var row in rows) {
      var reader = new GribBitReader(row);
      reader.Read(depth, packed.AsSpan(at, (int)width));
      at += (int)width;
    }
  }

  private static void _ReadCcsds(ReadOnlySpan<byte> section, ReadOnlySpan<byte> data, int bits, long[] packed) {
    var flags = GribNumbers.Unsigned(section, 21, 1);
    var block = (int)GribNumbers.Unsigned(section, 22, 1);
    var blocks = (int)GribNumbers.Unsigned(section, 23, 2);
    if ((flags & 1) != 0)
      throw new NotSupportedException("A GRIB field packed by CCSDS with signed numbers is not read.");

    Hdf5Szip.Decode(data, packed, block, blocks, bits, isPredicted: (flags & 8) != 0, isRestricted: (flags & 16) != 0, isPadded: (flags & 32) != 0);
  }
}
