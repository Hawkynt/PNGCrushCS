using System;
using System.Buffers.Binary;
using System.Numerics;

namespace FileFormat.ErdasImagine;

/// <summary>The pixel types an <c>Eimg_Layer</c> can hold, numbered as the file numbers them (<c>EPTType</c>).</summary>
public enum ErdasImagineDataType : short {
  U1 = 0,
  U2 = 1,
  U4 = 2,
  U8 = 3,
  S8 = 4,
  U16 = 5,
  S16 = 6,
  U32 = 7,
  S32 = 8,
  F32 = 9,
  F64 = 10,
  C64 = 11,
  C128 = 12,
}

/// <summary>Sizes and sample access for <see cref="ErdasImagineDataType"/>.</summary>
internal static class HfaSamples {

  /// <summary>Bits one sample takes in a block, as <c>HFAGetDataTypeBits</c> has it.</summary>
  public static int BitsOf(ErdasImagineDataType type) => type switch {
    ErdasImagineDataType.U1 => 1,
    ErdasImagineDataType.U2 => 2,
    ErdasImagineDataType.U4 => 4,
    ErdasImagineDataType.U8 or ErdasImagineDataType.S8 => 8,
    ErdasImagineDataType.U16 or ErdasImagineDataType.S16 => 16,
    ErdasImagineDataType.U32 or ErdasImagineDataType.S32 or ErdasImagineDataType.F32 => 32,
    ErdasImagineDataType.F64 or ErdasImagineDataType.C64 => 64,
    ErdasImagineDataType.C128 => 128,
    _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Not an HFA pixel type."),
  };

  /// <summary>Bytes one unpacked sample takes: the sub-byte types widen to a byte each.</summary>
  public static int ElementSize(ErdasImagineDataType type) => Math.Max(1, BitsOf(type) / 8);

  public static bool IsSubByte(ErdasImagineDataType type) => type is ErdasImagineDataType.U1 or ErdasImagineDataType.U2 or ErdasImagineDataType.U4;

  public static bool IsComplex(ErdasImagineDataType type) => type is ErdasImagineDataType.C64 or ErdasImagineDataType.C128;

  /// <summary>The <paramref name="index"/>th sample of packed block data (sub-byte types low bits first), as a number.</summary>
  public static double ReadSample(ReadOnlySpan<byte> packed, ErdasImagineDataType type, int index) => type switch {
    ErdasImagineDataType.U1 => (packed[index >> 3] >> (index & 7)) & 1,
    ErdasImagineDataType.U2 => (packed[index >> 2] >> ((index & 3) * 2)) & 3,
    ErdasImagineDataType.U4 => (packed[index >> 1] >> ((index & 1) * 4)) & 15,
    _ => ReadElement(packed, type, index),
  };

  /// <summary>The <paramref name="index"/>th sample of unpacked data, as a number; complex samples give their magnitude.</summary>
  public static double ReadElement(ReadOnlySpan<byte> samples, ErdasImagineDataType type, int index) {
    var at = samples[(index * ElementSize(type))..];
    return type switch {
      ErdasImagineDataType.U1 or ErdasImagineDataType.U2 or ErdasImagineDataType.U4 or ErdasImagineDataType.U8 => at[0],
      ErdasImagineDataType.S8 => (sbyte)at[0],
      ErdasImagineDataType.U16 => BinaryPrimitives.ReadUInt16LittleEndian(at),
      ErdasImagineDataType.S16 => BinaryPrimitives.ReadInt16LittleEndian(at),
      ErdasImagineDataType.U32 => BinaryPrimitives.ReadUInt32LittleEndian(at),
      ErdasImagineDataType.S32 => BinaryPrimitives.ReadInt32LittleEndian(at),
      ErdasImagineDataType.F32 => BinaryPrimitives.ReadSingleLittleEndian(at),
      ErdasImagineDataType.F64 => BinaryPrimitives.ReadDoubleLittleEndian(at),
      ErdasImagineDataType.C64 => Complex.Abs(new(BinaryPrimitives.ReadSingleLittleEndian(at), BinaryPrimitives.ReadSingleLittleEndian(at[4..]))),
      ErdasImagineDataType.C128 => Complex.Abs(new(BinaryPrimitives.ReadDoubleLittleEndian(at), BinaryPrimitives.ReadDoubleLittleEndian(at[8..]))),
      _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Not an HFA pixel type."),
    };
  }

  /// <summary>Writes a number as one unpacked sample, saturating integers to the type's range.</summary>
  public static void WriteElement(Span<byte> samples, ErdasImagineDataType type, int index, double value) {
    var at = samples[(index * ElementSize(type))..];
    switch (type) {
      case ErdasImagineDataType.U1: at[0] = (byte)(value != 0 ? 1 : 0); break;
      case ErdasImagineDataType.U2: at[0] = (byte)Math.Clamp((int)value, 0, 3); break;
      case ErdasImagineDataType.U4: at[0] = (byte)Math.Clamp((int)value, 0, 15); break;
      case ErdasImagineDataType.U8: at[0] = (byte)Math.Clamp((int)value, 0, 255); break;
      case ErdasImagineDataType.S8: at[0] = (byte)(sbyte)Math.Clamp((int)value, -128, 127); break;
      case ErdasImagineDataType.U16: BinaryPrimitives.WriteUInt16LittleEndian(at, (ushort)Math.Clamp((int)value, 0, 65535)); break;
      case ErdasImagineDataType.S16: BinaryPrimitives.WriteInt16LittleEndian(at, (short)Math.Clamp((int)value, -32768, 32767)); break;
      case ErdasImagineDataType.U32: BinaryPrimitives.WriteUInt32LittleEndian(at, (uint)Math.Clamp(value, 0, uint.MaxValue)); break;
      case ErdasImagineDataType.S32: BinaryPrimitives.WriteInt32LittleEndian(at, (int)Math.Clamp(value, int.MinValue, int.MaxValue)); break;
      case ErdasImagineDataType.F32: BinaryPrimitives.WriteSingleLittleEndian(at, (float)value); break;
      case ErdasImagineDataType.F64: BinaryPrimitives.WriteDoubleLittleEndian(at, value); break;
      case ErdasImagineDataType.C64:
        BinaryPrimitives.WriteSingleLittleEndian(at, (float)value);
        BinaryPrimitives.WriteSingleLittleEndian(at[4..], 0f);
        break;
      case ErdasImagineDataType.C128:
        BinaryPrimitives.WriteDoubleLittleEndian(at, value);
        BinaryPrimitives.WriteDoubleLittleEndian(at[8..], 0d);
        break;
      default:
        throw new ArgumentOutOfRangeException(nameof(type), type, "Not an HFA pixel type.");
    }
  }

  /// <summary>The name the dictionary's <c>pixelType</c> enumeration gives a type.</summary>
  public static string NameOf(ErdasImagineDataType type) => type.ToString().ToLowerInvariant();
}
