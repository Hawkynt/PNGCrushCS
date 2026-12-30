using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Hdf5;

/// <summary>Reads and writes single values.</summary>
internal static class Hdf5Numbers {

  /// <summary>Writes numbers of one of the types <see cref="Hdf5DataType.Integer"/> and <see cref="Hdf5DataType.Float"/> make.</summary>
  public static byte[] ToBytes(Hdf5DataType type, ReadOnlySpan<double> values) {
    var result = new byte[checked(values.Length * type.Size)];
    for (var i = 0; i < values.Length; ++i)
      Write(result.AsSpan(i * type.Size), type, values[i]);

    return result;
  }

  public static void Write(Span<byte> target, Hdf5DataType type, double value) {
    if (type.IsFraction) {
      if (type.Size == 4)
        BinaryPrimitives.WriteSingleLittleEndian(target, (float)value);
      else
        BinaryPrimitives.WriteDoubleLittleEndian(target, value);

      return;
    }

    var bits = value < 0 ? (ulong)(long)value : (ulong)value;
    for (var i = 0; i < type.Size; ++i)
      target[i] = (byte)(bits >> 8 * i);
  }

  public static bool TryParse(string text, out double value) => double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

  /// <summary>Reads a text of a fixed or of any length, without what it was filled up with.</summary>
  public static string ReadText(Hdf5Storage? storage, Hdf5DataType type, ReadOnlySpan<byte> value) {
    var bytes = type.Class == Hdf5TypeClass.VariableLength ? ReadList(storage, type, value) : value;
    var end = bytes.IndexOf((byte)0);
    if (end >= 0)
      bytes = bytes[..end];

    // Fortran fills up with spaces.
    var text = Encoding.UTF8.GetString(bytes);
    return type.Class == Hdf5TypeClass.Text && (type.Flags & 15) == 2 ? text.TrimEnd(' ') : text;
  }

  /// <summary>Fetches the bytes of a value of varying length.</summary>
  public static byte[] ReadList(Hdf5Storage? storage, Hdf5DataType type, ReadOnlySpan<byte> value) {
    if (storage == null)
      return [];

    var cursor = new Hdf5Cursor(value.ToArray());
    var count = cursor.Int();
    var address = cursor.Address(storage.SizeOfOffsets);
    var bytes = count == 0 ? [] : storage.ReadGlobal(address, (int)cursor.Int());
    var size = (long)count * type.Base!.Size;
    return size <= bytes.Length ? bytes[..(int)size] : throw new InvalidDataException($"An HDF5 list of {count} values has {bytes.Length} bytes.");
  }
}
