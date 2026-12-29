using System;
using System.Buffers.Binary;

namespace FileFormat.Nitf;

/// <summary>The unpacked samples of an image: one plane a band, big-endian, right-justified in 1, 2, 4 or 8 bytes.</summary>
/// <param name="Width">How many columns there are.</param>
/// <param name="Height">How many rows there are.</param>
/// <param name="SampleSize">How many bytes a sample has.</param>
/// <param name="Planes">The samples of every band, row by row.</param>
/// <param name="Missing">Which pixels are not there, or <c>null</c> where all are.</param>
internal sealed record NitfRaster(int Width, int Height, int SampleSize, byte[][] Planes, bool[]? Missing) {

  /// <summary>How many pixels there are.</summary>
  public int Count => this.Width * this.Height;

  /// <summary>How many bytes a sample of so many bits is unpacked to.</summary>
  public static int SizeOf(int bits) => bits switch { <= 8 => 1, <= 16 => 2, <= 32 => 4, _ => 8 };

  /// <summary>The bits of a sample as they are.</summary>
  public ulong Bits(int band, int index) {
    var at = this.Planes[band].AsSpan(index * this.SampleSize);
    return this.SampleSize switch {
      1 => at[0],
      2 => BinaryPrimitives.ReadUInt16BigEndian(at),
      4 => BinaryPrimitives.ReadUInt32BigEndian(at),
      _ => BinaryPrimitives.ReadUInt64BigEndian(at),
    };
  }

  /// <summary>Puts the bits of a sample.</summary>
  public void SetBits(int band, int index, ulong bits) => Put(this.Planes[band], this.SampleSize, index, bits);

  public static void Put(byte[] plane, int size, int index, ulong bits) {
    var at = plane.AsSpan(index * size);
    switch (size) {
      case 1: at[0] = (byte)bits; break;
      case 2: BinaryPrimitives.WriteUInt16BigEndian(at, (ushort)bits); break;
      case 4: BinaryPrimitives.WriteUInt32BigEndian(at, (uint)bits); break;
      default: BinaryPrimitives.WriteUInt64BigEndian(at, bits); break;
    }
  }

  /// <summary>The number that a sample of so many bits stands for.</summary>
  public static double Number(ulong bits, int count, NitfSampleType type) => type switch {
    NitfSampleType.Signed => (long)(bits << 64 - count) >> 64 - count,
    NitfSampleType.Real when count == 32 => BitConverter.UInt32BitsToSingle((uint)bits),
    NitfSampleType.Real => BitConverter.UInt64BitsToDouble(bits),
    NitfSampleType.Complex => BitConverter.UInt32BitsToSingle((uint)(bits >> 32)),
    _ => bits,
  };

  /// <summary>The bits that stand for a number.</summary>
  public static ulong BitsOf(double number, int count, NitfSampleType type) => type switch {
    NitfSampleType.Real when count == 32 => BitConverter.SingleToUInt32Bits((float)number),
    NitfSampleType.Real => BitConverter.DoubleToUInt64Bits(number),
    NitfSampleType.Signed => (ulong)(long)number & ulong.MaxValue >> 64 - count,
    _ => (ulong)number,
  };
}
