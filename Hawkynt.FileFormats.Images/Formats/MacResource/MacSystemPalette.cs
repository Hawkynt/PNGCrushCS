namespace FileFormat.MacResource;

/// <summary>The colours Mac OS gives to icons that carry none.</summary>
internal static class MacSystemPalette {

  /// <summary>The colours of <c>icl4</c>, <c>ics4</c> and <c>icm4</c>, as triplets.</summary>
  public static readonly byte[] Four = [
    0xFF, 0xFF, 0xFF, 0xFC, 0xF3, 0x05, 0xFF, 0x64, 0x02, 0xDD, 0x08, 0x06,
    0xF2, 0x08, 0x84, 0x46, 0x00, 0xA5, 0x00, 0x00, 0xD4, 0x02, 0xAB, 0xEA,
    0x1F, 0xB7, 0x14, 0x00, 0x64, 0x11, 0x56, 0x2C, 0x05, 0x90, 0x71, 0x3A,
    0xC0, 0xC0, 0xC0, 0x80, 0x80, 0x80, 0x40, 0x40, 0x40, 0x00, 0x00, 0x00,
  ];

  /// <summary>White and black.</summary>
  public static readonly byte[] One = [0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00];

  /// <summary>The colours of <c>icl8</c>, <c>ics8</c> and <c>icm8</c>, as triplets.</summary>
  /// <remarks>
  /// A cube of six steps from white, without its last colour; then ramps of red, green, blue and grey in the steps the
  /// cube leaves out; then black.
  /// </remarks>
  public static readonly byte[] Eight = _Eight();

  private static byte[] _Eight() {
    const int CUBE = 215;
    var result = new byte[3 * 256];
    for (var i = 0; i < CUBE; ++i)
      (result[3 * i], result[3 * i + 1], result[3 * i + 2]) = ((byte)((5 - i / 36) * 0x33), (byte)((5 - i / 6 % 6) * 0x33), (byte)((5 - i % 6) * 0x33));

    byte[] ramp = [0xEE, 0xDD, 0xBB, 0xAA, 0x88, 0x77, 0x55, 0x44, 0x22, 0x11];
    for (var channel = 0; channel < 4; ++channel)
      for (var i = 0; i < ramp.Length; ++i)
        for (var c = 0; c < 3; ++c)
          if (channel == 3 || channel == c)
            result[3 * (CUBE + channel * ramp.Length + i) + c] = ramp[i];

    return result;
  }
}
