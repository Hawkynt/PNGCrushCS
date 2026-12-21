using System;
using FileFormat.CameraRaw;

namespace FileFormat.QuickTake;

/// <summary>QuickTake 100's predictive mosaic decoder (dcraw 9.28).</summary>
internal static class QuickTakePredictiveDecoder {

  private static readonly int[] _GreenSteps = [-89, -60, -44, -32, -22, -15, -8, -2, 2, 8, 15, 22, 32, 44, 60, 89];
  private static readonly int[] _ColorSteps = [-3, -1, 1, 3, -5, -1, 1, 5, -8, -2, 2, 8, -13, -3, 3, 13, -19, -4, 4, 19, -28, -6, 6, 28];
  private static readonly ushort[] _Curve = [
    0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 11, 12, 13, 14, 15, 16,
    17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 32, 33,
    34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 46, 47, 48, 49,
    50, 51, 53, 54, 55, 56, 57, 58, 59, 60, 61, 62, 63, 64, 65, 66,
    67, 68, 69, 70, 71, 72, 74, 75, 76, 77, 78, 79, 80, 81, 82, 83,
    84, 86, 88, 90, 92, 94, 97, 99, 101, 103, 105, 107, 110, 112, 114, 116,
    118, 120, 123, 125, 127, 129, 131, 134, 136, 138, 140, 142, 144, 147, 149, 151,
    153, 155, 158, 160, 162, 164, 166, 168, 171, 173, 175, 177, 179, 181, 184, 186,
    188, 190, 192, 195, 197, 199, 201, 203, 205, 208, 210, 212, 214, 216, 218, 221,
    223, 226, 230, 235, 239, 244, 248, 252, 257, 261, 265, 270, 274, 278, 283, 287,
    291, 296, 300, 305, 309, 313, 318, 322, 326, 331, 335, 339, 344, 348, 352, 357,
    361, 365, 370, 374, 379, 383, 387, 392, 396, 400, 405, 409, 413, 418, 422, 426,
    431, 435, 440, 444, 448, 453, 457, 461, 466, 470, 474, 479, 483, 487, 492, 496,
    500, 508, 519, 531, 542, 553, 564, 575, 587, 598, 609, 620, 631, 643, 654, 665,
    676, 687, 698, 710, 721, 732, 743, 754, 766, 777, 788, 799, 810, 822, 833, 844,
    855, 866, 878, 889, 900, 911, 922, 933, 945, 956, 967, 978, 989, 1001, 1012, 1023,
  ];

  public static ushort[] Decode(ReadOnlySpan<byte> payload, int width, int height) {
    var bits = new RawMsbBitReader(payload);
    var stride = width + 4;
    var pixels = new byte[(height + 4) * stride];
    Array.Fill(pixels, (byte)128);

    for (var y = 2; y < height + 2; ++y) {
      var x = 2 + (y & 1);
      byte value = 128;
      for (; x < width + 2; x += 2) {
        var at = y * stride + x;
        var prediction = (pixels[at - stride - 1] + 2 * pixels[at - stride + 1] + pixels[at - 2]) >> 2;
        pixels[at] = value = (byte)Math.Clamp(prediction + _GreenSteps[bits.Read(4)], 0, 255);
        if (x < 4)
          pixels[at - 2] = pixels[(y + 1) * stride + (~y & 1)] = value;
        if (y == 2)
          pixels[at - stride + 1] = pixels[at - stride + 3] = value;
      }
      pixels[y * stride + x] = value;
    }

    for (var parity = 0; parity < 2; ++parity)
      for (var y = 2 + parity; y < height + 2; y += 2)
        for (var x = 3 - (y & 1); x < width + 2; x += 2) {
          var at = y * stride + x;
          int left = pixels[at - 2], above = pixels[at - 2 * stride], diagonal = pixels[at - 2 * stride - 2];
          var gradient = Math.Abs(left - above) + Math.Abs(above - diagonal) + Math.Abs(left - diagonal);
          var sharpness = y < 4 || x < 4 ? 2 : gradient switch { < 4 => 0, < 8 => 1, < 16 => 2, < 32 => 3, < 48 => 4, _ => 5 };
          var prediction = (left + above) >> 1;
          var value = (byte)Math.Clamp(prediction + _ColorSteps[sharpness * 4 + bits.Read(2)], 0, 255);
          pixels[at] = value;
          if (y < 4)
            pixels[at - 2 * stride + 2] = value;
          if (x < 4)
            pixels[at + 2 * stride - 2] = value;
        }

    for (var y = 2; y < height + 2; ++y)
      for (var x = 3 - (y & 1); x < width + 2; x += 2) {
        var at = y * stride + x;
        pixels[at] = (byte)Math.Clamp(((pixels[at - 1] + (pixels[at] << 2) + pixels[at + 1]) >> 1) - 256, 0, 255);
      }

    var samples = new ushort[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        samples[y * width + x] = _Curve[pixels[(y + 2) * stride + x + 2]];
    return samples;
  }
}
