using System;
using System.Buffers.Binary;
using System.Numerics;

namespace FileFormat.Hdf5;

/// <summary>The two checksums of HDF5: Bob Jenkins' lookup3 for the structures and Fletcher's for the values.</summary>
internal static class Hdf5Checksum {

  /// <summary>Bob Jenkins' <c>hashlittle</c> of 2006, which he placed in the public domain, starting from 0.</summary>
  public static uint Lookup3(ReadOnlySpan<byte> data) {
    uint b, c;
    var a = b = c = 0xDEADBEEF + (uint)data.Length;
    if (data.Length == 0)
      return c;

    for (; data.Length > 12; data = data[12..]) {
      a += BinaryPrimitives.ReadUInt32LittleEndian(data);
      b += BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
      c += BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
      a = a - c ^ BitOperations.RotateLeft(c, 4);
      c += b;
      b = b - a ^ BitOperations.RotateLeft(a, 6);
      a += c;
      c = c - b ^ BitOperations.RotateLeft(b, 8);
      b += a;
      a = a - c ^ BitOperations.RotateLeft(c, 16);
      c += b;
      b = b - a ^ BitOperations.RotateLeft(a, 19);
      a += c;
      c = c - b ^ BitOperations.RotateLeft(b, 4);
      b += a;
    }

    Span<byte> rest = stackalloc byte[12];
    rest.Clear();
    data.CopyTo(rest);
    a += BinaryPrimitives.ReadUInt32LittleEndian(rest);
    b += BinaryPrimitives.ReadUInt32LittleEndian(rest[4..]);
    c += BinaryPrimitives.ReadUInt32LittleEndian(rest[8..]);
    c = (c ^ b) - BitOperations.RotateLeft(b, 14);
    a = (a ^ c) - BitOperations.RotateLeft(c, 11);
    b = (b ^ a) - BitOperations.RotateLeft(a, 25);
    c = (c ^ b) - BitOperations.RotateLeft(b, 16);
    a = (a ^ c) - BitOperations.RotateLeft(c, 4);
    b = (b ^ a) - BitOperations.RotateLeft(a, 14);
    return (c ^ b) - BitOperations.RotateLeft(b, 24);
  }

  /// <summary>Fletcher's checksum over words that have their high byte first.</summary>
  public static uint Fletcher32(ReadOnlySpan<byte> data) {
    var (low, high) = (0u, 0u);
    var words = data.Length / 2;
    var at = 0;
    while (words > 0) {
      // As many as fit before 32 bits run over.
      var run = Math.Min(words, 360);
      words -= run;
      for (; run > 0; --run, at += 2) {
        low += BinaryPrimitives.ReadUInt16BigEndian(data[at..]);
        high += low;
      }

      low = (low & 0xFFFF) + (low >> 16);
      high = (high & 0xFFFF) + (high >> 16);
    }

    if ((data.Length & 1) != 0) {
      low += (uint)data[at] << 8;
      high += low;
      low = (low & 0xFFFF) + (low >> 16);
      high = (high & 0xFFFF) + (high >> 16);
    }

    low = (low & 0xFFFF) + (low >> 16);
    high = (high & 0xFFFF) + (high >> 16);
    return high << 16 | low;
  }
}
