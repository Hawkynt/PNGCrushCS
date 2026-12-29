using System;
using System.IO;

namespace FileFormat.Grib;

/// <summary>Unpacks the numbers of GRIB 1, by the flags of its binary data section.</summary>
/// <remarks>Converted from the accessors and definitions of ecCodes (Apache-2.0).</remarks>
internal static class GribUnpacker1 {

  private const int _SPECTRAL = 0x80;
  private const int _COMPLEX = 0x40;
  private const int _INTEGER = 0x20;
  private const int _EXTENDED = 0x10;

  /// <summary>The binary scale by which ECMWF marks a field without any number.</summary>
  private const int _NOTHING = -32767;

  private const int _MATRIX = 0x40;
  private const int _HAS_BITMAP = 0x20;
  private const int _HAS_WIDTHS = 0x10;
  private const int _IS_GENERAL = 0x08;
  private const int _IS_TURNING = 0x04;

  public static GribPacking PackingOf(ReadOnlySpan<byte> section) {
    var flags = GribNumbers.Unsigned(section, 3, 1);
    if ((flags & _SPECTRAL) != 0)
      return GribPacking.Spectral;
    if ((flags & _COMPLEX) == 0)
      return (flags & (_INTEGER | _EXTENDED)) == (_INTEGER | _EXTENDED) ? GribPacking.IeeeFloat : GribPacking.Simple;

    return ((int)GribNumbers.Unsigned(section, 13, 1) & (_MATRIX | _HAS_BITMAP | _HAS_WIDTHS | _IS_GENERAL)) switch {
      _HAS_WIDTHS => GribPacking.SecondOrderRowByRow,
      _HAS_BITMAP => GribPacking.SecondOrderConstantWidth,
      _HAS_BITMAP | _HAS_WIDTHS => GribPacking.SecondOrderGeneral,
      _HAS_WIDTHS | _IS_GENERAL => GribPacking.SecondOrderExtended,
      _ => GribPacking.Unknown,
    };
  }

  public static GribScale ScaleOf(ReadOnlySpan<byte> section, int decimalScale)
    => new(GribNumbers.IbmFloat(section, 6), GribNumbers.Signed(section, 4, 2), decimalScale);

  /// <summary>How many numbers simple packing has room for, or -1 where the bits do not tell.</summary>
  public static long CountOf(ReadOnlySpan<byte> section)
    => PackingOf(section) == GribPacking.Simple && section[3] >> 4 == 0 && section[10] is > 0 and var bits ? ((section.Length - 11) * 8L - (section[3] & 15)) / bits : -1;

  /// <summary>Whether every second row runs backwards, as the packing says.</summary>
  public static bool IsTurning(ReadOnlySpan<byte> section) => PackingOf(section) == GribPacking.SecondOrderExtended && (section[13] & _IS_TURNING) != 0;

  /// <summary>Unpacks a field.</summary>
  /// <param name="section">The binary data section.</param>
  /// <param name="decimalScale">The decimal scale of the product definition.</param>
  /// <param name="count">How many numbers there are, without the points a bitmap leaves out.</param>
  /// <param name="rows">How many of them each row has.</param>
  public static double[] Unpack(ReadOnlySpan<byte> section, int decimalScale, int count, ReadOnlySpan<int> rows) {
    var packing = PackingOf(section);
    var scale = ScaleOf(section, decimalScale);
    var bits = (int)GribNumbers.Unsigned(section, 10, 1);
    if (scale.Binary == _NOTHING) {
      var nothing = new double[count];
      nothing.AsSpan().Fill(double.NaN);
      return nothing;
    }

    switch (packing) {
      case GribPacking.IeeeFloat:
        return GribUnpacker.ReadFloats(section[12..], count, (int)GribNumbers.Unsigned(section, 11, 1));
      case GribPacking.Simple:
        if (bits > 32)
          throw new InvalidDataException($"A GRIB field is packed with {bits} bits a number.");

        var simple = new long[count];
        if (bits > 0) {
          var reader = new GribBitReader(section[_StartOf(section)..]);
          reader.Read(bits, simple);
        }

        return scale.Apply(simple);
      case GribPacking.Spectral or GribPacking.Unknown:
        throw new NotSupportedException("This GRIB 1 field is packed in a way that is not read.");
      default:
        var packed = new long[count];
        _ReadGroups(section, packing, bits, packed, rows);
        return scale.Apply(packed);
    }
  }

  /// <summary>Where the numbers start: behind the scales, or behind the description of a matrix that every point could have.</summary>
  private static int _StartOf(ReadOnlySpan<byte> section) {
    if ((section[3] & _EXTENDED) == 0)
      return 11;
    if ((GribNumbers.Unsigned(section, 13, 1) & (_MATRIX | 0x08)) != 0)
      throw new NotSupportedException("A GRIB 1 field with a matrix at every point is not read.");

    var start = 24 + 4 * (int)(GribNumbers.Unsigned(section, 19, 1) + GribNumbers.Unsigned(section, 21, 1));
    return start <= section.Length ? start : throw new InvalidDataException("The matrix description of a GRIB 1 field goes beyond its end.");
  }

  private static void _ReadGroups(ReadOnlySpan<byte> section, GribPacking packing, int firstBits, long[] packed, ReadOnlySpan<int> rows) {
    // More than 65535 groups are counted by a byte of their own.
    var groups = (int)(GribNumbers.Unsigned(section, 16, 2) + (GribNumbers.Unsigned(section, 20, 1) << 16));
    if (groups > packed.Length)
      throw new InvalidDataException($"A GRIB field of {packed.Length} numbers has {groups} groups.");

    var reader = new GribBitReader(section[21..]);
    if (packing == GribPacking.SecondOrderExtended) {
      _ReadExtended(ref reader, section[13] & 3, firstBits, groups, packed);
      return;
    }

    var widths = reader.ReadPadded(packing == GribPacking.SecondOrderConstantWidth ? 1 : groups, 8);
    uint[]? starts = packing == GribPacking.SecondOrderRowByRow ? null : reader.ReadPadded(packed.Length, 1);
    var bases = reader.ReadPadded(groups, firstBits);
    if (starts == null && groups != rows.Length)
      throw new InvalidDataException($"A GRIB field of {rows.Length} rows is packed with {groups}.");

    var at = 0;
    for (var g = 0; g < groups && at < packed.Length; ++g) {
      int length;
      if (starts == null)
        length = rows[g];
      else {
        if (starts[at] == 0)
          throw new InvalidDataException("The first group of a GRIB field does not start.");

        length = 1;
        while (at + length < starts.Length && starts[at + length] == 0)
          ++length;
      }

      if (length > packed.Length - at)
        throw new InvalidDataException("The rows of a GRIB field have more numbers than it states.");

      reader.Read((int)widths[widths.Length == 1 ? 0 : g], packed.AsSpan(at, length), bases[g]);
      at += length;
    }

    if (at != packed.Length)
      throw new InvalidDataException($"The groups of a GRIB field have {at} numbers instead of {packed.Length}.");
  }

  private static void _ReadExtended(ref GribBitReader reader, int order, int firstBits, int groups, long[] packed) {
    var bitsOfWidths = (int)reader.Read(8);
    var bitsOfLengths = (int)reader.Read(8);

    // Where the second-order numbers start, which follows from the rest.
    reader.Read(16);
    var bias = 0L;
    if (order > packed.Length)
      throw new InvalidDataException($"A GRIB field of {packed.Length} numbers has differences of order {order}.");

    if (order > 0) {
      var bits = (int)reader.Read(8);
      reader.Require(order + 1, bits);
      for (var i = 0; i < order; ++i)
        packed[i] = reader.Read(bits);

      bias = reader.Read(bits);
      if (bits > 0 && (bias >> bits - 1 & 1) != 0)
        bias = -(bias & (1L << bits - 1) - 1);
      reader.Align();
    }

    var widths = reader.ReadPadded(groups, bitsOfWidths);
    var lengths = reader.ReadPadded(groups, bitsOfLengths);
    var bases = reader.ReadPadded(groups, firstBits);
    var at = order;
    for (var g = 0; g < groups; ++g) {
      if (lengths[g] > packed.Length - at || widths[g] > 32)
        throw new InvalidDataException($"A GRIB field has a group of {lengths[g]} numbers with {widths[g]} bits at number {at} of {packed.Length}.");

      reader.Read((int)widths[g], packed.AsSpan(at, (int)lengths[g]), bases[g]);
      at += (int)lengths[g];
    }

    if (at != packed.Length)
      throw new InvalidDataException($"The groups of a GRIB field have {at} numbers instead of {packed.Length}.");

    unchecked {
      for (var i = order; i < packed.Length && order > 0; ++i)
        packed[i] += bias + order switch {
          1 => packed[i - 1],
          2 => 2 * packed[i - 1] - packed[i - 2],
          _ => 3 * packed[i - 1] - 3 * packed[i - 2] + packed[i - 3],
        };
    }
  }
}
