using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.Hdf5;

/// <summary>A named part of a compound type.</summary>
/// <param name="Name">What it is called.</param>
/// <param name="Offset">Where in the value it begins, in bytes.</param>
/// <param name="Type">What it is.</param>
public sealed record Hdf5Member(string Name, int Offset, Hdf5DataType Type);

/// <summary>What the bytes of a value mean.</summary>
public sealed class Hdf5DataType {

  /// <summary>Types nest a few levels; a broken file must not run the stack out.</summary>
  private const int _DEEPEST = 32;

  private Hdf5DataType(Hdf5TypeClass kind, int size, uint flags) => (this.Class, this.Size, this.Flags) = (kind, size, flags);

  /// <summary>What kind of value it is.</summary>
  public Hdf5TypeClass Class { get; }

  /// <summary>How many bytes a value has.</summary>
  public int Size { get; }

  /// <summary>Whether a number has its high byte first.</summary>
  public bool IsBigEndian => this.Class is Hdf5TypeClass.Integer or Hdf5TypeClass.Float or Hdf5TypeClass.BitField or Hdf5TypeClass.Time && (this.Flags & 1) != 0 && !this.IsVax;

  /// <summary>Whether whole numbers have a sign.</summary>
  public bool IsSigned => this.Class == Hdf5TypeClass.Integer ? (this.Flags & 8) != 0 : this.Class is Hdf5TypeClass.Enumeration && this.Base!.IsSigned;

  /// <summary>The lowest bit that counts in a number.</summary>
  public int BitOffset { get; private init; }

  /// <summary>How many bits count in a number.</summary>
  public int Precision { get; private init; }

  /// <summary>What an array, a list, an enumeration or a complex number consists of.</summary>
  public Hdf5DataType? Base { get; private init; }

  /// <summary>The parts of a compound.</summary>
  public IReadOnlyList<Hdf5Member> Members { get; private init; } = [];

  /// <summary>How long an array is in each of its dimensions.</summary>
  public IReadOnlyList<int> Dimensions { get; private init; } = [];

  /// <summary>The names an enumeration has, and the values they stand for.</summary>
  public IReadOnlyList<(string Name, long Value)> Names { get; private init; } = [];

  /// <summary>Whether it is text, of a fixed or of any length.</summary>
  public bool IsText => this.Class == Hdf5TypeClass.Text || this.Class == Hdf5TypeClass.VariableLength && (this.Flags & 15) == 1;

  /// <summary>Whether a value is one number.</summary>
  public bool IsNumber => this.Class is Hdf5TypeClass.Integer or Hdf5TypeClass.Float or Hdf5TypeClass.BitField or Hdf5TypeClass.Enumeration;

  /// <summary>Whether a value is a number that may have a fraction.</summary>
  public bool IsFraction => this.Class == Hdf5TypeClass.Float;

  internal uint Flags { get; }

  /// <summary>The type as the file has it, which is also how it is written.</summary>
  internal byte[] Encoded { get; private set; } = [];

  internal bool IsVax => this.Class == Hdf5TypeClass.Float && (this.Flags & 0x41) == 0x41 && this.Encoded[0] >> 4 >= 3;

  internal bool IsObjectReference => this.Class == Hdf5TypeClass.Reference && (this.Flags & 15) == 0;

  internal bool IsRegionReference => this.Class == Hdf5TypeClass.Reference && (this.Flags & 15) == 1;

  private int _signBit;
  private int _exponentBit;
  private int _exponentSize;
  private int _mantissaBit;
  private int _mantissaSize;
  private uint _bias;

  // ------------------------------------------------------------------------------------------
  // Making types
  // ------------------------------------------------------------------------------------------

  /// <summary>Whole numbers of 1, 2, 4 or 8 bytes, low byte first.</summary>
  public static Hdf5DataType Integer(int size, bool isSigned) {
    var bytes = _Start(Hdf5TypeClass.Integer, isSigned ? 8u : 0, size is 1 or 2 or 4 or 8 ? size : throw new ArgumentOutOfRangeException(nameof(size), size, "Whole numbers have 1, 2, 4 or 8 bytes."), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(10), (ushort)(size * 8));
    return Read(new(bytes));
  }

  /// <summary>IEEE 754 floating-point numbers of 4 or 8 bytes, low byte first.</summary>
  public static Hdf5DataType Float(int size) {
    var isDouble = size == 8 || (size == 4 ? false : throw new ArgumentOutOfRangeException(nameof(size), size, "Floating-point numbers have 4 or 8 bytes."));
    var bytes = _Start(Hdf5TypeClass.Float, isDouble ? 0x3F20u : 0x1F20u, size, 12);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(10), (ushort)(size * 8));
    (bytes[12], bytes[13], bytes[14], bytes[15]) = isDouble ? ((byte)52, (byte)11, (byte)0, (byte)52) : ((byte)23, (byte)8, (byte)0, (byte)23);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), isDouble ? 1023u : 127u);
    return Read(new(bytes));
  }

  /// <summary>UTF-8 text of a number of bytes, the last of which is zero.</summary>
  public static Hdf5DataType Text(int size) => Read(new(_Start(Hdf5TypeClass.Text, 0x10, size, 0)));

  /// <summary>Places of other objects.</summary>
  public static Hdf5DataType ObjectReference { get; } = Read(new(_Start(Hdf5TypeClass.Reference, 0, 8, 0)));

  private static byte[] _Start(Hdf5TypeClass kind, uint flags, int size, int more) {
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
    var result = new byte[8 + more];
    BinaryPrimitives.WriteUInt32LittleEndian(result, flags << 8 | 0x10 | (uint)kind);
    BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), size);
    return result;
  }

  // ------------------------------------------------------------------------------------------
  // Reading types
  // ------------------------------------------------------------------------------------------

  internal static Hdf5DataType Read(Hdf5Cursor message) => _Read(message, 0);

  private static Hdf5DataType _Read(Hdf5Cursor message, int depth) {
    if (depth > _DEEPEST)
      throw new InvalidDataException($"An HDF5 type nests deeper than {_DEEPEST} levels.");

    // The bytes a type takes are known once it has been read.
    var whole = message.Fork();
    var result = _Parse(message, depth);
    result.Encoded = whole.Take(message.Position - whole.Position).ToArray();
    return result;
  }

  private static Hdf5DataType _Parse(Hdf5Cursor message, int depth) {
    var first = message.Int();
    var (kind, version, flags) = ((Hdf5TypeClass)(first & 15), (int)(first >> 4 & 15), first >> 8);
    var stated = message.Int();
    if (version is 0 or > 5)
      throw new NotSupportedException($"An HDF5 type has version {version}.");
    if (stated is 0 or > int.MaxValue)
      throw new InvalidDataException($"An HDF5 type has values of {stated} bytes.");

    var size = (int)stated;
    switch (kind) {
      case Hdf5TypeClass.Integer or Hdf5TypeClass.BitField: {
        var (offset, precision) = (message.Short(), message.Short());
        _CheckBits(offset, precision, size);
        return new(kind, size, flags) { BitOffset = offset, Precision = precision };
      }
      case Hdf5TypeClass.Float: {
        var (offset, precision) = (message.Short(), message.Short());
        var result = new Hdf5DataType(kind, size, flags) {
          BitOffset = offset, Precision = precision, _signBit = (int)(flags >> 8 & 255),
          _exponentBit = message.Byte(), _exponentSize = message.Byte(), _mantissaBit = message.Byte(), _mantissaSize = message.Byte(), _bias = message.Int(),
        };
        _CheckBits(offset, precision, size);
        _CheckBits(result._exponentBit, result._exponentSize, size);
        _CheckBits(result._mantissaBit, result._mantissaSize, size);
        _CheckBits(result._signBit, 1, size);
        return result;
      }
      case Hdf5TypeClass.Time:
        return new(kind, size, flags) { Precision = message.Short() };
      case Hdf5TypeClass.Text or Hdf5TypeClass.Reference:
        return new(kind, size, flags);
      case Hdf5TypeClass.Opaque:
        message.Skip(flags & 255);
        return new(kind, size, flags);
      case Hdf5TypeClass.Compound: {
        var members = new List<Hdf5Member>();
        var sizeOfOffset = System.Numerics.BitOperations.Log2(stated) / 8 + 1;
        for (var count = flags & 0xFFFF; count > 0; --count) {
          var start = message.Position;
          var name = message.Name();
          if (version < 3)
            message.Align(start);

          var offset = version < 3 ? message.Int() : (uint)message.Number(sizeOfOffset);
          int[] dimensions = [];
          if (version == 1) {
            var rank = message.Byte();
            message.Skip(11);
            var lengths = new int[4];
            for (var i = 0; i < 4; ++i)
              lengths[i] = (int)message.Int();

            dimensions = rank <= 4 ? lengths[..rank] : throw new InvalidDataException($"The member {name} of an HDF5 type has {rank} dimensions.");
          }

          var type = _Read(message, depth + 1);
          if (dimensions.Length > 0)
            type = _ArrayOf(type, dimensions);
          if (offset > size || type.Size > size - offset)
            throw new InvalidDataException($"The member {name} lies outside its HDF5 type.");

          members.Add(new(name, (int)offset, type));
        }

        return new(kind, size, flags) { Members = members };
      }
      case Hdf5TypeClass.Enumeration: {
        var type = _Read(message, depth + 1);
        if (type.Class != Hdf5TypeClass.Integer || type.Size != size)
          throw new InvalidDataException("An HDF5 enumeration is not made of whole numbers.");

        var names = new string[flags & 0xFFFF];
        for (var i = 0; i < names.Length; ++i) {
          var start = message.Position;
          names[i] = message.Name();
          if (version < 3)
            message.Align(start);
        }

        var values = new (string, long)[names.Length];
        for (var i = 0; i < names.Length; ++i)
          values[i] = (names[i], size <= 8 ? (long)type._Whole(message.Take(size)) : 0);

        return new(kind, size, flags) { Base = type, Names = values, BitOffset = type.BitOffset, Precision = type.Precision };
      }
      case Hdf5TypeClass.VariableLength:
        return new(kind, size, flags) { Base = _Read(message, depth + 1) };
      case Hdf5TypeClass.Complex: {
        var part = _Read(message, depth + 1);
        return part.Size * 2L == size ? new(kind, size, flags) { Base = part } : throw new InvalidDataException($"A complex HDF5 number of {size} bytes has parts of {part.Size}.");
      }
      case Hdf5TypeClass.Array: {
        var rank = message.Byte();
        message.Skip(version < 3 ? 3 : 0);
        var dimensions = new int[rank];
        for (var i = 0; i < rank; ++i)
          dimensions[i] = message.Int() is > 0 and <= int.MaxValue and var length ? (int)length : throw new InvalidDataException("An array in an HDF5 type has an impossible length.");

        message.Skip(version < 3 ? 4 * rank : 0);
        var type = _Read(message, depth + 1);
        return dimensions.Aggregate((Int128)type.Size, static (product, length) => Int128.Min(product * length, long.MaxValue)) == size
          ? new(kind, size, flags) { Base = type, Dimensions = dimensions }
          : throw new InvalidDataException($"An array in an HDF5 type does not have the {size} bytes it should have.");
      }
      default:
        throw new NotSupportedException($"An HDF5 type is of the unknown class {(int)kind}.");
    }
  }

  private static Hdf5DataType _ArrayOf(Hdf5DataType type, int[] dimensions) {
    var size = dimensions.Aggregate((Int128)type.Size, static (product, length) => length > 0 ? Int128.Min(product * length, long.MaxValue) : throw new InvalidDataException("An array in an HDF5 type has an impossible length."));
    return size <= int.MaxValue ? new(Hdf5TypeClass.Array, (int)size, 0) { Base = type, Dimensions = dimensions } : throw new InvalidDataException("An array in an HDF5 type is too large.");
  }

  private static void _CheckBits(int from, int count, int size) {
    if (count == 0 || from + count > size * 8L)
      throw new InvalidDataException($"An HDF5 number of {size} bytes has {count} bits from {from} on.");
  }

  // ------------------------------------------------------------------------------------------
  // Reading numbers
  // ------------------------------------------------------------------------------------------

  /// <summary>Whether the bytes are a number as the machine has it, but for their order.</summary>
  internal bool IsPlain => this.Class switch {
    Hdf5TypeClass.Integer or Hdf5TypeClass.BitField or Hdf5TypeClass.Enumeration => this.BitOffset == 0 && this.Precision == this.Size * 8 && this.Size <= 8,
    Hdf5TypeClass.Float => !this.IsVax && (this.Flags >> 4 & 3) == 2 && this.BitOffset == 0
      && (this.Size, this._signBit, this._exponentBit, this._exponentSize, this._mantissaBit, this._mantissaSize, this._bias) is (4, 31, 23, 8, 0, 23, 127) or (8, 63, 52, 11, 0, 52, 1023) or (2, 15, 10, 5, 0, 10, 15),
    _ => false,
  };

  /// <summary>What the machine can read by itself.</summary>
  private enum _Way { Unknown, BitByBit, Byte, SByte, UShort, UShortTurned, Short, ShortTurned, UInt, UIntTurned, Int, IntTurned, Half, HalfTurned, Single, SingleTurned, Double, DoubleTurned }

  /// <summary>Found out once, as there are many numbers of a type.</summary>
  private _Way _way;

  private _Way _FindWay() {
    if (!this.IsPlain)
      return _Way.BitByBit;

    var way = (this.IsFraction, this.Size, this.IsSigned) switch {
      (false, 1, false) => _Way.Byte,
      (false, 1, true) => _Way.SByte,
      (false, 2, false) => _Way.UShort,
      (false, 2, true) => _Way.Short,
      (false, 4, false) => _Way.UInt,
      (false, 4, true) => _Way.Int,
      (true, 2, _) => _Way.Half,
      (true, 4, _) => _Way.Single,
      (true, 8, _) => _Way.Double,
      _ => _Way.BitByBit,
    };
    return way > _Way.SByte && (this.Base ?? this).IsBigEndian ? way + 1 : way;
  }

  /// <summary>Reads one number; what is stored with more digits than a <see cref="double"/> has is rounded.</summary>
  internal double ReadNumber(ReadOnlySpan<byte> data) {
    if (this._way == _Way.Unknown)
      this._way = this._FindWay();

    return this._way switch {
      _Way.Byte => data[0],
      _Way.SByte => (sbyte)data[0],
      _Way.UShort => BinaryPrimitives.ReadUInt16LittleEndian(data),
      _Way.UShortTurned => BinaryPrimitives.ReadUInt16BigEndian(data),
      _Way.Short => BinaryPrimitives.ReadInt16LittleEndian(data),
      _Way.ShortTurned => BinaryPrimitives.ReadInt16BigEndian(data),
      _Way.UInt => BinaryPrimitives.ReadUInt32LittleEndian(data),
      _Way.UIntTurned => BinaryPrimitives.ReadUInt32BigEndian(data),
      _Way.Int => BinaryPrimitives.ReadInt32LittleEndian(data),
      _Way.IntTurned => BinaryPrimitives.ReadInt32BigEndian(data),
      _Way.Half => (double)BinaryPrimitives.ReadHalfLittleEndian(data),
      _Way.HalfTurned => (double)BinaryPrimitives.ReadHalfBigEndian(data),
      _Way.Single => BinaryPrimitives.ReadSingleLittleEndian(data),
      _Way.SingleTurned => BinaryPrimitives.ReadSingleBigEndian(data),
      _Way.Double => BinaryPrimitives.ReadDoubleLittleEndian(data),
      _Way.DoubleTurned => BinaryPrimitives.ReadDoubleBigEndian(data),
      _ => this._ReadBitByBit(data),
    };
  }

  private double _ReadBitByBit(ReadOnlySpan<byte> data) {
    if (this.Class == Hdf5TypeClass.Enumeration)
      return this.Base!.ReadNumber(data);
    if (this.Class != Hdf5TypeClass.Float) {
      var whole = this._Whole(data);
      return this.IsSigned ? (long)whole : whole;
    }

    var exponent = (long)this._Bits(data, this._exponentBit, Math.Min(this._exponentSize, 32));

    // The 64 highest bits of the fraction are more than are kept.
    var digits = Math.Min(this._mantissaSize, 64);
    var mantissa = this._Bits(data, this._mantissaBit + this._mantissaSize - digits, digits);
    var isNegative = this._Bits(data, this._signBit, 1) != 0;
    var hasHiddenOne = (this.Flags >> 4 & 3) == 2;
    double result;
    if (!this.IsVax && this._exponentSize <= 32 && exponent == (1L << this._exponentSize) - 1)
      result = (hasHiddenOne ? mantissa : mantissa << 65 - digits) == 0 ? double.PositiveInfinity : double.NaN;
    else {
      var isTiny = exponent == 0;
      var fraction = Math.ScaleB((double)mantissa, -digits + (hasHiddenOne ? 0 : 1)) + (hasHiddenOne && !isTiny ? 1 : 0);
      var shift = exponent - this._bias + (isTiny && hasHiddenOne && !this.IsVax ? 1 : 0);
      result = isTiny && this.IsVax ? 0 : Math.ScaleB(fraction, (int)Math.Clamp(shift, -100000, 100000));
    }

    return isNegative ? -result : result;
  }

  private ulong _Whole(ReadOnlySpan<byte> data) {
    if (this.Precision > 64)
      throw new NotSupportedException($"Whole HDF5 numbers of {this.Precision} bits are not read.");

    var value = this._Bits(data, this.BitOffset, this.Precision);
    return this.IsSigned && this.Precision < 64 && (value >> this.Precision - 1) != 0 ? value | ulong.MaxValue << this.Precision : value;
  }

  private ulong _Bits(ReadOnlySpan<byte> data, int from, int count) {
    var result = 0UL;
    for (var done = 0; done < count;) {
      var bit = from + done;
      var index = bit / 8;

      // The order of the VAX has pairs of bytes from high to low, and within them the low one first.
      if (this.IsVax)
        index = (this.Size - 2 - (index & ~1)) + (index & 1);
      else if (this.IsBigEndian)
        index = this.Size - 1 - index;

      result |= (ulong)(data[index] >> bit % 8) << done;
      done += 8 - bit % 8;
    }

    return count >= 64 ? result : result & (1UL << count) - 1;
  }

  /// <summary>The smallest and the largest whole number that fits.</summary>
  internal (double Lowest, double Highest) Range {
    get {
      if (this.Class == Hdf5TypeClass.Float)
        return this.Size <= 4 ? (float.MinValue, float.MaxValue) : (double.MinValue, double.MaxValue);

      var span = Math.Pow(2, this.Precision);
      return this.IsSigned ? (-span / 2, span / 2 - 1) : (0, span - 1);
    }
  }

  /// <inheritdoc/>
  public override string ToString() => this.Class switch {
    Hdf5TypeClass.Integer => (this.IsSigned ? "Int" : "UInt") + this.Precision,
    Hdf5TypeClass.Float => "Float" + this.Precision,
    Hdf5TypeClass.BitField => "Bits" + this.Precision,
    Hdf5TypeClass.Enumeration => this.Base!.ToString(),
    _ => this.Class.ToString(),
  };
}
