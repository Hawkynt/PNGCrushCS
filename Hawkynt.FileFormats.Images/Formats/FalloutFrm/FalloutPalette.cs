using System;
using System.IO;

namespace FileFormat.FalloutFrm;

/// <summary>The Fallout <c>.pal</c>: 256 colours of six bits a component, then a table from RGB555 to the nearest index.</summary>
public static class FalloutPalette {

  /// <summary>Bytes of the colour entries.</summary>
  public const int ColorBytes = 768;

  /// <summary>Bytes of the RGB555 lookup that follows them.</summary>
  public const int LookupBytes = 32768;

  /// <summary>The length of a palette without the optional lighting and blending tables.</summary>
  public const int MinimalSize = ColorBytes + LookupBytes;

  /// <summary>A six-bit component spread over eight bits.</summary>
  public static byte Expand(byte value) => (byte)(value << 2 | value >> 4);

  /// <summary>The colours of a palette file as eight-bit RGB, or null when it is not one.</summary>
  /// <remarks>An entry with any component above 63 is one the engine treats as unmapped and shows black.</remarks>
  public static byte[]? Read(ReadOnlySpan<byte> data) {
    if (data.Length < MinimalSize)
      return null;

    var palette = new byte[ColorBytes];
    for (var i = 0; i < 256; ++i) {
      var entry = data.Slice(i * 3, 3);
      if (entry[0] > 0x3F || entry[1] > 0x3F || entry[2] > 0x3F)
        continue;

      for (var c = 0; c < 3; ++c)
        palette[i * 3 + c] = Expand(entry[c]);
    }

    return palette;
  }

  internal static byte[]? TryRead(FileInfo file) {
    try {
      return file.Exists && file.Length >= MinimalSize && file.Length <= 0x40000 ? Read(File.ReadAllBytes(file.FullName)) : null;
    } catch (IOException) {
      return null;
    } catch (UnauthorizedAccessException) {
      return null;
    }
  }

  /// <summary>A minimal palette file: the colours cut to six bits and the RGB555 table of nearest indices.</summary>
  public static byte[] ToBytes(ReadOnlySpan<byte> rgb) {
    if (rgb.Length < ColorBytes)
      throw new ArgumentException("A Fallout palette needs 256 RGB entries.", nameof(rgb));

    var result = new byte[MinimalSize];
    for (var i = 0; i < ColorBytes; ++i)
      result[i] = (byte)(rgb[i] >> 2);

    // Index 0 is transparent to the sprite blitters, so the table maps no colour to it.
    for (var key = 0; key < LookupBytes; ++key) {
      var r = (key >> 10 & 31) << 1;
      var g = (key >> 5 & 31) << 1;
      var b = (key & 31) << 1;
      var best = 1;
      var bestDistance = int.MaxValue;
      for (var i = 1; i < 256; ++i) {
        var dr = result[i * 3] - r;
        var dg = result[i * 3 + 1] - g;
        var db = result[i * 3 + 2] - b;
        var distance = dr * dr + dg * dg + db * db;
        if (distance >= bestDistance)
          continue;

        bestDistance = distance;
        best = i;
      }

      result[ColorBytes + key] = (byte)best;
    }

    return result;
  }
}
