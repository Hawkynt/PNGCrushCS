using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Nie;

/// <summary>The 12 bytes NIE and NIA share after their magic: version-and-configuration, width and height.</summary>
/// <remarks>
/// Version 1 of the Wuffs specification (doc/spec/nie-spec.md) allows only <c>FF</c>, then <c>'b'</c>,
/// then <c>'n'</c> or <c>'p'</c>, then <c>'4'</c> or <c>'8'</c>, and widths and heights with the high
/// bit clear. An <c>'r'</c> in the second place — RGBA order, from the draft Deark and abydos still
/// read and abydos wrote — is accepted on reading and the channels swapped to BGRA; it is never
/// written.
/// </remarks>
public static class NieConfiguration {

  /// <summary>The version byte of version 1.</summary>
  public const byte Version1 = 0xFF;

  /// <summary>Parses the 12 bytes; returns null when they are not version 1.</summary>
  public static (NiePixelConfig Config, bool RgbaOrder, int Width, int Height)? Parse(ReadOnlySpan<byte> twelve) {
    if (twelve.Length < 12 || twelve[0] != Version1 || twelve[1] is not ((byte)'b' or (byte)'r'))
      return null;

    var premultiplied = twelve[2] switch { (byte)'n' => false, (byte)'p' => true, _ => (bool?)null };
    var wide = twelve[3] switch { (byte)'4' => false, (byte)'8' => true, _ => (bool?)null };
    if (premultiplied == null || wide == null)
      return null;

    var width = BinaryPrimitives.ReadUInt32LittleEndian(twelve[4..]);
    var height = BinaryPrimitives.ReadUInt32LittleEndian(twelve[8..]);
    if (width > int.MaxValue || height > int.MaxValue)
      return null;

    var config = (wide.Value, premultiplied.Value) switch {
      (false, false) => NiePixelConfig.Bgra8,
      (false, true) => NiePixelConfig.BgraPremul8,
      (true, false) => NiePixelConfig.Bgra16,
      _ => NiePixelConfig.BgraPremul16,
    };
    return (config, twelve[1] == (byte)'r', (int)width, (int)height);
  }

  /// <summary>Writes the 12 bytes in BGRA order.</summary>
  public static void Write(Span<byte> twelve, NiePixelConfig config, int width, int height) {
    if (width < 0 || height < 0)
      throw new ArgumentOutOfRangeException(nameof(width), "NIE sizes are 31-bit.");

    twelve[0] = Version1;
    twelve[1] = (byte)'b';
    twelve[2] = IsPremultiplied(config) ? (byte)'p' : (byte)'n';
    twelve[3] = BytesPerPixel(config) == 8 ? (byte)'8' : (byte)'4';
    BinaryPrimitives.WriteUInt32LittleEndian(twelve[4..], (uint)width);
    BinaryPrimitives.WriteUInt32LittleEndian(twelve[8..], (uint)height);
  }

  public static int BytesPerPixel(NiePixelConfig config) => config is NiePixelConfig.Bgra16 or NiePixelConfig.BgraPremul16 ? 8 : 4;

  public static bool IsPremultiplied(NiePixelConfig config) => config is NiePixelConfig.BgraPremul8 or NiePixelConfig.BgraPremul16;

  /// <summary>The payload size, or an exception when it cannot fit what remains of the file.</summary>
  public static int PayloadSize(NiePixelConfig config, int width, int height, long available) {
    var size = (long)width * height * BytesPerPixel(config);
    if (size > available || size > Array.MaxLength)
      throw new InvalidDataException($"A {width}x{height} NIE image needs {size} bytes of pixels; only {available} remain.");
    return (int)size;
  }

  /// <summary>Copies a stored payload, swapping red and blue when it was in the draft RGBA order.</summary>
  public static byte[] ReadPixels(ReadOnlySpan<byte> payload, NiePixelConfig config, bool rgbaOrder) {
    var pixels = payload.ToArray();
    if (!rgbaOrder)
      return pixels;

    var channel = BytesPerPixel(config) / 4;
    for (var i = 0; i < pixels.Length; i += channel * 4)
      for (var k = 0; k < channel; ++k)
        (pixels[i + k], pixels[i + 2 * channel + k]) = (pixels[i + 2 * channel + k], pixels[i + k]);
    return pixels;
  }
}
