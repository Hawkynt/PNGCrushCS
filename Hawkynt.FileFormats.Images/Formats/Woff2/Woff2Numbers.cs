using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Woff2;

/// <summary>Reads the numbers of a WOFF2 file one after the other, those of fixed and of variable length.</summary>
internal ref struct Woff2Cursor(ReadOnlySpan<byte> data) {

  private readonly ReadOnlySpan<byte> _data = data;

  public int Position { get; private set; }

  /// <summary>What is left.</summary>
  public readonly ReadOnlySpan<byte> Rest => this._data[this.Position..];

  public ReadOnlySpan<byte> Take(uint length) {
    if (length > (uint)(this._data.Length - this.Position))
      throw new InvalidDataException($"The WOFF2 data ends {length - (uint)(this._data.Length - this.Position)} bytes early.");

    var result = this._data.Slice(this.Position, (int)length);
    this.Position += (int)length;
    return result;
  }

  public byte Byte() => this.Take(1)[0];
  public ushort U16() => BinaryPrimitives.ReadUInt16BigEndian(this.Take(2));
  public uint U32() => BinaryPrimitives.ReadUInt32BigEndian(this.Take(4));

  /// <summary>A UIntBase128: seven bits a byte, the highest first, with the top bit set in all but the last.</summary>
  public uint Base128() {
    var result = 0u;
    for (var i = 0; i < 5; ++i) {
      var code = this.Byte();
      if (i == 0 && code == 0x80)
        throw new InvalidDataException("A WOFF2 number starts with zeros, which the format does not allow.");
      if ((result & 0xFE000000) != 0)
        break;

      result = (result << 7) | (code & 0x7Fu);
      if ((code & 0x80) == 0)
        return result;
    }

    throw new InvalidDataException("A WOFF2 number takes more than 32 bits.");
  }

  /// <summary>A 255UInt16: one byte up to 252, and three marks for the ways to store what is larger.</summary>
  public ushort Short255() => this.Byte() switch {
    Woff2Numbers.WordMark => this.U16(),
    Woff2Numbers.OneMoreByteMark => (ushort)(this.Byte() + Woff2Numbers.LowestMark),
    Woff2Numbers.OneMoreByteMark2 => (ushort)(this.Byte() + Woff2Numbers.LowestMark * 2),
    var code => code,
  };
}

/// <summary>Writes what <see cref="Woff2Cursor"/> reads.</summary>
internal static class Woff2Numbers {

  public const byte WordMark = 253, OneMoreByteMark2 = 254, OneMoreByteMark = 255, LowestMark = 253;

  public static void Bytes(this List<byte> target, ReadOnlySpan<byte> bytes) => CollectionExtensions.AddRange(target, bytes);

  public static void U16(this List<byte> target, int value) {
    target.Add((byte)(value >> 8));
    target.Add((byte)value);
  }

  public static void U32(this List<byte> target, uint value) {
    target.U16((int)(value >> 16));
    target.U16((int)(value & 0xFFFF));
  }

  public static void Base128(this List<byte> target, uint value) {
    for (var shift = 28; shift > 0; shift -= 7)
      if (value >> shift != 0)
        target.Add((byte)(0x80 | (value >> shift)));

    target.Add((byte)(value & 0x7F));
  }

  public static void Short255(this List<byte> target, int value) {
    switch (value) {
      case < LowestMark:
        target.Add((byte)value);
        break;
      case < LowestMark + 256:
        target.Add(OneMoreByteMark);
        target.Add((byte)(value - LowestMark));
        break;
      case < LowestMark * 2 + 256:
        target.Add(OneMoreByteMark2);
        target.Add((byte)(value - LowestMark * 2));
        break;
      default:
        target.Add(WordMark);
        target.U16(value);
        break;
    }
  }
}
