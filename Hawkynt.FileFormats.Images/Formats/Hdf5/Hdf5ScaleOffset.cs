using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Hdf5;

/// <summary>Reads chunks stored as the distance of each value from the smallest one.</summary>
/// <remarks>Converted from the HDF5 library's <c>H5Zscaleoffset.c</c> (BSD-3-Clause).</remarks>
internal static class Hdf5ScaleOffset {

  private const int _SIZE_OF_HEADER = 21;

  /// <param name="data">How many bits a distance has, the smallest value, and the distances.</param>
  /// <param name="parameters">Scale type and factor, the number of values, then their class, size, sign and byte order, and what they are where there is no data.</param>
  /// <param name="size">How many bytes there may be at most.</param>
  public static byte[] Decode(byte[] data, uint[] parameters, int size) {
    if (parameters.Length < 8)
      throw new InvalidDataException("The HDF5 scale-offset filter lacks its parameters.");

    var (scaleType, scale, count, isFloat, width, isHighFirst, hasFill) = (parameters[0], (int)parameters[1], parameters[2], parameters[3] == 1, (int)parameters[4], parameters[6] == 1, parameters[7] != 0);
    if (width is not (1 or 2 or 4 or 8) || isFloat && width < 4 || (ulong)count * (uint)width > (ulong)size)
      throw new InvalidDataException($"An HDF5 chunk packed with scale-offset has {count} values of {width} bytes, and room for {size} bytes.");
    if (isFloat && scaleType != 0)
      throw new NotSupportedException("Floating-point numbers packed with the E-scale of the HDF5 scale-offset filter are not read.");

    // Told to keep all bits, the filter leaves the values as they are.
    if (!isFloat && scale == width * 8)
      return data;

    var cursor = new Hdf5Cursor(data);
    var bits = cursor.Int();
    var sizeOfLeast = cursor.Byte();
    var least = cursor.Number(Math.Min((int)sizeOfLeast, 8));
    if (bits > width * 8)
      throw new InvalidDataException($"An HDF5 chunk packed with scale-offset has {bits} bits for values of {width} bytes.");
    if (data.Length < _SIZE_OF_HEADER)
      throw new InvalidDataException("An HDF5 chunk packed with scale-offset breaks off.");

    var result = new byte[size];
    var isWhole = bits == width * 8;
    var fill = 0UL;
    if (hasFill)
      for (var i = 0; i < (width + 3) / 4; ++i)
        fill |= (ulong)(8 + i < parameters.Length ? parameters[8 + i] : throw new InvalidDataException("The HDF5 scale-offset filter lacks its fill value.")) << 32 * i;

    var reader = new Hdf5BitReader(data.AsSpan(_SIZE_OF_HEADER));
    var marker = bits >= 64 ? ulong.MaxValue : (1UL << (int)bits) - 1;
    for (var i = 0; i < count; ++i) {
      var value = bits > 32 ? (ulong)reader.Read((int)bits - 32) << 32 | reader.Read(32) : bits > 0 ? reader.Read((int)bits) : 0;
      if (isWhole) {
        // All bits were needed, so the bytes went in as they were, low one first.
        value = width switch { 1 => value, 2 => BinaryPrimitives.ReverseEndianness((ushort)value), 4 => BinaryPrimitives.ReverseEndianness((uint)value), _ => BinaryPrimitives.ReverseEndianness(value) };
      } else if (hasFill && value == marker)
        value = fill;
      else if (!isFloat)
        value += least;
      else if (width == 4)
        value = BitConverter.SingleToUInt32Bits((int)value / MathF.Pow(10, scale) + BitConverter.UInt32BitsToSingle((uint)least));
      else
        value = BitConverter.DoubleToUInt64Bits((long)value / Math.Pow(10, scale) + BitConverter.UInt64BitsToDouble(least));

      var at = result.AsSpan(i * width);
      for (var b = 0; b < width; ++b)
        at[isHighFirst ? width - 1 - b : b] = (byte)(value >> 8 * b);
    }

    return result;
  }
}
