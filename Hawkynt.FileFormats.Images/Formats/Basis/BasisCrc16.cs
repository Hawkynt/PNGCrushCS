using System;

namespace FileFormat.Basis;

/// <summary>The CRC-16 basis_universal protects its headers, data and key/value section with (<c>crc16</c> in basisu_transcoder.cpp).</summary>
internal static class BasisCrc16 {

  /// <summary>Computes the checksum of <paramref name="data"/>, continuing from <paramref name="crc"/>.</summary>
  public static ushort Compute(ReadOnlySpan<byte> data, ushort crc = 0) {
    var c = (ushort)~crc;
    foreach (var b in data) {
      var q = (ushort)(b ^ (c >> 8));
      var k = (ushort)((q >> 4) ^ q);
      c = (ushort)((c << 8) ^ k ^ (k << 5) ^ (k << 12));
    }

    return (ushort)~c;
  }
}
