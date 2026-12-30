using System;
using System.IO;

namespace FileFormat.Hdf5;

/// <summary>Reads chunks of which only the bits that count were stored.</summary>
/// <remarks>Converted from the HDF5 library's <c>H5Znbit.c</c> (BSD-3-Clause).</remarks>
internal ref struct Hdf5NBit {

  private const int _DEEPEST = 32;

  private readonly byte[] _result;
  private readonly uint[] _parameters;
  private Hdf5BitReader _bits;

  private Hdf5NBit(byte[] data, uint[] parameters, int size) {
    this._bits = new(data);
    this._parameters = parameters;
    this._result = new byte[size];
  }

  public static byte[] Decode(byte[] data, uint[] parameters, int size) {
    if (parameters.Length < 5 || parameters[0] != parameters.Length)
      throw new InvalidDataException("The HDF5 N-Bit filter lacks its parameters.");

    // Types that fill all their bits are stored as they are.
    if (parameters[1] != 0)
      return data;

    var (count, sizeOfValue) = (parameters[2], parameters[4]);
    if (sizeOfValue == 0 || (ulong)count * sizeOfValue > (ulong)size)
      throw new InvalidDataException($"An HDF5 chunk packed with N-Bit has {count} values of {sizeOfValue} bytes, and room for {size} bytes.");

    var reader = new Hdf5NBit(data, parameters, size);
    for (var i = 0; i < count; ++i) {
      var at = 3;
      reader._ReadType(ref at, i * (int)sizeOfValue, (int)sizeOfValue, 0);
    }

    return reader._result;
  }

  private readonly int _Next(ref int at) => at < this._parameters.Length && this._parameters[at] <= int.MaxValue
    ? (int)this._parameters[at++]
    : throw new InvalidDataException("The parameters of the HDF5 N-Bit filter do not describe a type.");

  /// <summary>Reads a value of the type that is described at a place among the parameters, and goes on behind that.</summary>
  private void _ReadType(ref int at, int offset, int room, int depth) {
    var kind = this._Next(ref at);
    var size = this._Next(ref at);
    if (size == 0 || size > room || depth > _DEEPEST)
      throw new InvalidDataException($"The HDF5 N-Bit filter has a value of {size} bytes where there is room for {room}.");

    switch (kind) {
      case 1: {
        var isHighFirst = this._Next(ref at) != 0;
        var precision = this._Next(ref at);
        var low = this._Next(ref at);
        if (precision == 0 || (long)precision + low > size * 8L)
          throw new InvalidDataException($"The HDF5 N-Bit filter has {precision} bits from {low} on in a value of {size} bytes.");

        // Byte by byte from the highest bit down.
        for (var bit = low + precision - 1; bit >= low;) {
          var count = Math.Min(bit % 8 + 1, bit - low + 1);
          var index = bit / 8;
          this._result[offset + (isHighFirst ? size - 1 - index : index)] |= (byte)(this._bits.Read(count) << bit % 8 + 1 - count);
          bit -= count;
        }

        break;
      }
      case 2: {
        // The size of what the array is made of stands behind the kind.
        var start = at;
        var step = at + 1 < this._parameters.Length ? this._parameters[at + 1] : 0;
        if (step == 0 || step > size)
          throw new InvalidDataException("The HDF5 N-Bit filter has an array of nothing.");

        for (var i = 0; i < size / (int)step; ++i) {
          at = start;
          this._ReadType(ref at, offset + i * (int)step, (int)step, depth + 1);
        }

        break;
      }
      case 3:
        for (var members = this._Next(ref at); members > 0; --members) {
          var member = this._Next(ref at);
          if (member >= size)
            throw new InvalidDataException("A member lies outside its compound in the HDF5 N-Bit filter.");

          this._ReadType(ref at, offset + member, size - member, depth + 1);
        }

        break;
      case 4:
        for (var i = 0; i < size; ++i)
          this._result[offset + i] = (byte)this._bits.Read(8);

        break;
      default:
        throw new InvalidDataException($"The HDF5 N-Bit filter has a type of the unknown kind {kind}.");
    }
  }
}
