using System;
using System.IO;

namespace FileFormat.WestwoodShp;

/// <summary>Westwood's <c>.pal</c>: 256 RGB triplets of six-bit VGA DAC values.</summary>
public static class WestwoodShpPalette {

  /// <summary>Bytes in a palette file.</summary>
  public const int Size = 768;

  /// <summary>Widens a six-bit DAC value to eight bits, repeating its top bits into the bottom.</summary>
  public static byte Expand(byte value) => (byte)(value << 2 | value >> 4);

  /// <summary>The palette as eight-bit RGB, or null when the bytes are not one.</summary>
  /// <remarks>A palette whose bytes all fit six bits is widened; one with larger values is taken as eight-bit already.</remarks>
  public static byte[]? Read(ReadOnlySpan<byte> data) {
    if (data.Length != Size)
      return null;

    var sixBit = true;
    foreach (var b in data)
      if (b > 63) {
        sixBit = false;
        break;
      }

    var rgb = data.ToArray();
    if (sixBit)
      for (var i = 0; i < rgb.Length; ++i)
        rgb[i] = Expand(rgb[i]);

    return rgb;
  }

  public static byte[]? TryRead(FileInfo file) {
    try {
      return file.Exists && file.Length == Size ? Read(File.ReadAllBytes(file.FullName)) : null;
    } catch (IOException) {
      return null;
    } catch (UnauthorizedAccessException) {
      return null;
    }
  }

  /// <summary>Six-bit triplets of an eight-bit RGB palette.</summary>
  public static byte[] ToBytes(ReadOnlySpan<byte> rgb) {
    var result = new byte[Size];
    for (var i = 0; i < Math.Min(rgb.Length, Size); ++i)
      result[i] = (byte)(rgb[i] >> 2);

    return result;
  }
}
