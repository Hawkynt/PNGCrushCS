using System;
using System.IO;

namespace FileFormat.Codecs;

/// <summary>Geometry and RGB555 colour arithmetic shared by MVC1's reader and writer.</summary>
internal static class Mvc1Block {

  internal static (int Width, int Height) Geometry(int width, int height) {
    var w = ((long)width + 3) & ~3L;
    var h = ((long)height + 3) & ~3L;
    if (width <= 0 || height <= 0 || w * h > Array.MaxLength / 3)
      throw new InvalidDataException($"MVC1 picture geometry {width}x{height} cannot be addressed as padded BGR24.");
    return ((int)w, (int)h);
  }

  internal static int Pair(int x, int y) => (y / 2 * 2 + x / 2) * 2;

  internal static int Pack(ReadOnlySpan<byte> bgr) => (bgr[2] >> 3) << 10 | (bgr[1] >> 3) << 5 | bgr[0] >> 3;

  internal static void Expand(int colour, Span<byte> bgr) {
    for (var channel = 0; channel < 3; ++channel) {
      var value = (colour >> (5 * channel)) & 31;
      bgr[channel] = (byte)((value << 3) | (value >> 2));
    }
  }

  internal static int Distance(int a, int b) {
    var blue = (a & 31) - (b & 31);
    var green = ((a >> 5) & 31) - ((b >> 5) & 31);
    var red = ((a >> 10) & 31) - ((b >> 10) & 31);
    return blue * blue + green * green + red * red;
  }

  // Deterministic two-means, seeded with the first sample and the sample furthest from it.
  // Empty clusters retain their old centre; a rounded mean minimises the integer squared error.
  internal static (int First, int Second, int Error) Fit(ReadOnlySpan<int> samples) {
    var first = samples[0];
    var second = first;
    foreach (var sample in samples)
      if (Distance(sample, first) > Distance(second, first))
        second = sample;

    Span<int> sums = stackalloc int[8];
    for (var iteration = 0; iteration < 8; ++iteration) {
      sums.Clear();
      foreach (var sample in samples) {
        var offset = Distance(sample, first) <= Distance(sample, second) ? 0 : 4;
        sums[offset] += sample & 31;
        sums[offset + 1] += (sample >> 5) & 31;
        sums[offset + 2] += (sample >> 10) & 31;
        ++sums[offset + 3];
      }

      var nextFirst = _Mean(sums[..4], first);
      var nextSecond = _Mean(sums[4..], second);
      if (nextFirst == first && nextSecond == second)
        break;
      first = nextFirst;
      second = nextSecond;
    }

    var error = 0;
    foreach (var sample in samples)
      error += Math.Min(Distance(sample, first), Distance(sample, second));
    return (first, second, error);
  }

  private static int _Mean(ReadOnlySpan<int> sums, int previous) {
    var count = sums[3];
    if (count == 0)
      return previous;
    return ((sums[2] + count / 2) / count) << 10
           | ((sums[1] + count / 2) / count) << 5
           | (sums[0] + count / 2) / count;
  }
}
