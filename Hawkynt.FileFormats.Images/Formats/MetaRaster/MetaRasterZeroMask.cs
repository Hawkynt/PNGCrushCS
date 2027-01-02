using System;
using System.IO;

namespace FileFormat.MetaRaster;

/// <summary>The mask a JPEG tile carries, which tells the pixels that are zero in every band from those that only came out so.</summary>
internal static class MetaRasterZeroMask {

  /// <summary>What the segment that holds the mask starts with.</summary>
  public static ReadOnlySpan<byte> Key => "Zen\0"u8;

  private const int _SIDE = 8;
  private const int _LONGEST_RUN = 768 + 0xffff;
  private const int _LARGEST_SEGMENT = 65533;

  private static int _Size(int width, int height) => (width + _SIDE - 1) / _SIDE * ((height + _SIDE - 1) / _SIDE) * _SIDE;

  /// <summary>Makes the pixels outside the mask zero, and the zeros of all others one.</summary>
  /// <param name="samples">The samples of a tile.</param>
  /// <param name="content">What follows the key in the segment; nothing means that no pixel is zero.</param>
  /// <param name="width">Columns of the tile.</param>
  /// <param name="height">Rows of the tile.</param>
  /// <param name="bands">Samples a pixel.</param>
  /// <typeparam name="T">The type of the samples.</typeparam>
  public static void Apply<T>(Span<T> samples, ReadOnlySpan<byte> content, int width, int height, int bands) where T : struct, System.Numerics.INumber<T> {
    var mask = content.IsEmpty ? null : _Unpack(content, _Size(width, height));
    var unitsAcross = (width + _SIDE - 1) / _SIDE;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var pixel = samples.Slice((y * width + x) * bands, bands);
        if (mask != null && (mask[(y / _SIDE * unitsAcross + x / _SIDE) * _SIDE + y % _SIDE] >> (x % _SIDE) & 1) == 0)
          pixel.Clear();
        else
          foreach (ref var sample in pixel)
            if (sample == T.Zero)
              sample = T.One;
      }
  }

  /// <summary>Makes the content of the segment, key and all, for the samples of a tile.</summary>
  public static byte[] Make(ReadOnlySpan<byte> samples, int width, int height, int bands) {
    var mask = new byte[_Size(width, height)];
    var unitsAcross = (width + _SIDE - 1) / _SIDE;
    mask.AsSpan().Fill(255);
    var hasZeros = false;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        if (!samples.Slice((y * width + x) * bands, bands).ContainsAnyExcept((byte)0)) {
          hasZeros = true;
          mask[(y / _SIDE * unitsAcross + x / _SIDE) * _SIDE + y % _SIDE] &= (byte)~(1 << (x % _SIDE));
        }

    if (!hasZeros)
      return Key.ToArray();

    byte[] segment = [.. Key, .. _Pack(mask)];
    return segment.Length <= _LARGEST_SEGMENT ? segment : throw new InvalidDataException($"The zeros of a tile of {width}x{height} pixels are too scattered for one JPEG segment; smaller tiles are needed.");
  }

  private static byte[] _Unpack(ReadOnlySpan<byte> data, int size) {
    var result = new byte[size];
    var code = data[0];
    var (from, to) = (1, 0);
    while (to < size) {
      var value = Next(data);
      if (value != code) {
        result[to++] = value;
        continue;
      }

      int run = Next(data);
      if (run == 0) {
        result[to++] = code;
        continue;
      }

      if (run < 4) {
        run *= 256;
        if (run == 768)
          run += 256 * Next(data);
        run += Next(data);
      }

      if (run > size - to)
        throw new InvalidDataException("The mask of a JPEG tile is larger than the tile.");

      result.AsSpan(to, run).Fill(Next(data));
      to += run;
    }

    return result;

    byte Next(ReadOnlySpan<byte> source) => from < source.Length ? source[from++] : throw new InvalidDataException("The mask of a JPEG tile is cut off.");
  }

  private static byte[] _Pack(ReadOnlySpan<byte> mask) {
    // The rarest byte makes the cheapest code.
    Span<int> counts = stackalloc int[256];
    counts.Clear();
    foreach (var value in mask)
      ++counts[value];

    var code = 0;
    for (var i = 1; i < counts.Length; ++i)
      if (counts[i] < counts[code])
        code = i;

    using var result = new MemoryStream();
    result.WriteByte((byte)code);
    while (!mask.IsEmpty) {
      var value = mask[0];
      var run = mask.IndexOfAnyExcept(value) is > 0 and var end ? end : mask.Length;
      run = Math.Min(run, _LONGEST_RUN);
      if (run < 4) {
        run = 1;
        result.WriteByte(value);
        if (value == code)
          result.WriteByte(0);
      } else {
        result.WriteByte((byte)code);
        if (run >= 768) {
          result.WriteByte(3);
          result.WriteByte((byte)(run - 768 >> 8));
        } else if (run >= 256)
          result.WriteByte((byte)(run >> 8));

        result.WriteByte((byte)run);
        result.WriteByte(value);
      }

      mask = mask[run..];
    }

    return result.ToArray();
  }
}
