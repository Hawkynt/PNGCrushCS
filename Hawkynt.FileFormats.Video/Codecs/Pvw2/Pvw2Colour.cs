using System;

namespace FileFormat.Codecs.Pvw2;

/// <summary>
/// The vendor decoder's fixed-point YUV to BGR conversion (<c>SPEC.md</c> section 10): five 256-entry tables
/// of 16.16 values, summed per channel and saturated, with chroma replicated by nearest neighbour.
/// </summary>
internal static class Pvw2Colour {

  private static readonly int[] _luma = _Ramp(0x1008000, 0x129E4, 16, 235);
  private static readonly int[] _blueFromU = _BlueFromU();
  private static readonly int[] _greenFromU = _Ramp(0x2BDAB0, -0x643D, 16, 240);
  private static readonly int[] _greenFromV = _Ramp(0x5B00E0, -0xD002, 16, 240);
  private static readonly int[] _redFromV = _Ramp(-0xB2A8B0, 0x1985D, 16, 240);

  /// <summary>
  /// Writes a top-down BGR24 picture of <paramref name="width"/> x <paramref name="height"/> from three
  /// planes, each stored row-major at its own stride; chroma pixel (x / hf, y / vf) serves pixel (x, y).
  /// </summary>
  public static void ToBgr(
    byte[] luma, int lumaStride, byte[] blue, int blueStride, byte[] red, int redStride, int widthFactor, int heightFactor,
    int width, int height, byte[] output) {
    var at = 0;
    for (var y = 0; y < height; ++y) {
      var lumaRow = y * lumaStride;
      var blueRow = y / heightFactor * blueStride;
      var redRow = y / heightFactor * redStride;
      for (var x = 0; x < width; ++x) {
        var l = _luma[luma[lumaRow + x]];
        int u = blue[blueRow + x / widthFactor], v = red[redRow + x / widthFactor];
        output[at++] = _Saturate(l + _blueFromU[u]);
        output[at++] = _Saturate(l + _greenFromU[u] + _greenFromV[v]);
        output[at++] = _Saturate(l + _redFromV[v]);
      }
    }
  }

  private static byte _Saturate(int value) => (byte)Math.Clamp((value >> 16) - 256, 0, 255);

  /// <summary>A table rising by <paramref name="step"/> from <paramref name="first"/> at index <paramref name="low"/>, flat outside low..high.</summary>
  private static int[] _Ramp(int first, int step, int low, int high) {
    var table = new int[256];
    for (var i = 0; i < 256; ++i)
      table[i] = first + (Math.Clamp(i, low, high) - low) * step;
    return table;
  }

  /// <summary>The blue-from-U table, whose step alternates between 132130 and 132129.</summary>
  private static int[] _BlueFromU() {
    var table = new int[256];
    var value = -0xE1CEE0;
    for (var i = 16; i <= 240; ++i) {
      table[i] = value;
      value += i % 2 == 0 ? 132130 : 132129;
    }

    for (var i = 0; i < 16; ++i)
      table[i] = table[16];
    for (var i = 241; i < 256; ++i)
      table[i] = table[240];
    return table;
  }
}
