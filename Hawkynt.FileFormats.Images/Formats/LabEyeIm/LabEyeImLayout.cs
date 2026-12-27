using System;
using System.Collections.Generic;

namespace FileFormat.LabEyeIm;

/// <summary>How the samples of one frame are laid out, as Pillow's raw modes name them.</summary>
public enum LabEyeImEncoding {

  /// <summary>One bit a pixel, most significant first, 1 white; rows padded to a byte (<c>1</c>).</summary>
  Bilevel,

  /// <summary>Two bits a pixel, most significant first, rows padded to a byte (<c>P;2</c>).</summary>
  Packed2,

  /// <summary>Four bits a pixel, most significant first, rows padded to a byte (<c>P;4</c>).</summary>
  Packed4,

  /// <summary>One byte a pixel (<c>L</c>, <c>P</c>).</summary>
  Byte,

  /// <summary>A row of each band in turn (<c>RGB;L</c>, <c>LA;L</c>, <c>RGBA;L</c>, ...).</summary>
  LineInterleaved,

  /// <summary>Red, green and blue next to one another (<c>RGB</c>).</summary>
  PixelInterleaved,

  /// <summary>Three whole planes, read by Pillow as green, red, blue (<c>RGB;T</c>).</summary>
  Planes,

  /// <summary>16-bit little-endian (<c>I;16</c>, <c>I;16L</c>).</summary>
  UInt16Little,

  /// <summary>16-bit big-endian (<c>I;16B</c>).</summary>
  UInt16Big,

  /// <summary>32-bit little-endian whole numbers kept as they are (<c>I;32</c>, <c>I;32S</c>).</summary>
  Int32Little,

  /// <summary>Unsigned bytes as floats (<c>F;8</c>).</summary>
  FloatFromUInt8,

  /// <summary>Signed bytes as floats (<c>F;8S</c>).</summary>
  FloatFromInt8,

  /// <summary>Unsigned 16-bit little-endian as floats (<c>F;16</c>).</summary>
  FloatFromUInt16,

  /// <summary>Signed 16-bit little-endian as floats (<c>F;16S</c>).</summary>
  FloatFromInt16,

  /// <summary>Unsigned 32-bit little-endian as floats (<c>F;32</c>).</summary>
  FloatFromUInt32,

  /// <summary>IEEE singles, little-endian (<c>F;32F</c>).</summary>
  Float32,

  /// <summary>
  /// <see cref="LabEyeImLayout.Bits"/> bits a sample, least significant first, rows padded to a byte and stored bottom
  /// row first, as floats (Pillow's bit decoder for <c>F;n</c>).
  /// </summary>
  FloatFromBits,
}

/// <summary>What an <c>Image type</c> stands for: the Pillow mode it opens as, and how its samples lie.</summary>
/// <param name="Mode">Pillow's mode before a lookup table is applied: <c>1</c>, <c>L</c>, <c>P</c>, <c>LA</c>, <c>RGB</c>, ...</param>
/// <param name="Encoding">How one frame is laid out.</param>
/// <param name="Bands">Bands of a line-interleaved layout; 1 otherwise.</param>
/// <param name="Bits">Bits a sample of <see cref="LabEyeImEncoding.FloatFromBits"/>; 0 otherwise.</param>
/// <param name="IsPaletteAlpha">Whether the raw mode is <c>PA;L</c>: index and alpha, not grey and alpha.</param>
public sealed record LabEyeImLayout(string Mode, LabEyeImEncoding Encoding, int Bands = 1, int Bits = 0, bool IsPaletteAlpha = false) {

  /// <summary>The types Pillow lists, in the order its table is built, so that the later entries win as they do there.</summary>
  /// <remarks>Converted from the <c>OPEN</c> table of Pillow 13.0.0's <c>ImImagePlugin.py</c>.</remarks>
  private static readonly Dictionary<string, LabEyeImLayout?> _types = _Build();

  private static Dictionary<string, LabEyeImLayout?> _Build() {
    var bilevel = new LabEyeImLayout("1", LabEyeImEncoding.Bilevel);
    var grey = new LabEyeImLayout("L", LabEyeImEncoding.Byte);
    var rgbLines = new LabEyeImLayout("RGB", LabEyeImEncoding.LineInterleaved, 3);
    var planes = new LabEyeImLayout("RGB", LabEyeImEncoding.Planes);
    var types = new Dictionary<string, LabEyeImLayout?>(StringComparer.Ordinal) {
      ["0 1 image"] = bilevel,
      ["L 1 image"] = bilevel,
      ["Greyscale image"] = grey,
      ["Grayscale image"] = grey,
      ["RGB image"] = rgbLines,
      // Listed with the raw mode "RLB", which Pillow has no unpacker for: it cannot read these.
      ["RLB image"] = null,
      ["RYB image"] = null,
      ["B1 image"] = bilevel,
      ["B2 image"] = new("P", LabEyeImEncoding.Packed2),
      ["B4 image"] = new("P", LabEyeImEncoding.Packed4),
      ["X 24 image"] = new("RGB", LabEyeImEncoding.PixelInterleaved),
      ["L 32 S image"] = new("I", LabEyeImEncoding.Int32Little),
      ["L 32 F image"] = new("F", LabEyeImEncoding.FloatFromUInt32),
      ["RGB3 image"] = planes,
      ["RYB3 image"] = planes,
      ["LA image"] = new("LA", LabEyeImEncoding.LineInterleaved, 2),
      ["PA image"] = new("LA", LabEyeImEncoding.LineInterleaved, 2, IsPaletteAlpha: true),
      ["RGBA image"] = new("RGBA", LabEyeImEncoding.LineInterleaved, 4),
      ["RGBX image"] = new("RGB", LabEyeImEncoding.LineInterleaved, 4),
      ["CMYK image"] = new("CMYK", LabEyeImEncoding.LineInterleaved, 4),
      ["YCC image"] = new("YCbCr", LabEyeImEncoding.LineInterleaved, 3),
    };

    foreach (var (suffix, encoding) in new[] {
      ("8", LabEyeImEncoding.FloatFromUInt8), ("8S", LabEyeImEncoding.FloatFromInt8),
      ("16", LabEyeImEncoding.FloatFromUInt16), ("16S", LabEyeImEncoding.FloatFromInt16),
      ("32", LabEyeImEncoding.FloatFromUInt32), ("32F", LabEyeImEncoding.Float32),
    }) {
      types[$"L {suffix} image"] = new("F", encoding);
      types[$"L*{suffix} image"] = new("F", encoding);
    }

    foreach (var (suffix, mode, encoding) in new[] {
      ("16", "I;16", LabEyeImEncoding.UInt16Little), ("16L", "I;16L", LabEyeImEncoding.UInt16Little), ("16B", "I;16B", LabEyeImEncoding.UInt16Big),
    }) {
      types[$"L {suffix} image"] = new(mode, encoding);
      types[$"L*{suffix} image"] = new(mode, encoding);
    }

    types["L 32S image"] = new("I", LabEyeImEncoding.Int32Little);
    types["L*32S image"] = new("I", LabEyeImEncoding.Int32Little);

    // "L*n" for every n from 2 to 32 is F;n, which overrides "L*16" from above. 8, 16 and 32 are unpacked as
    // whole samples, every other width by the bit decoder.
    for (var bits = 2; bits <= 32; ++bits)
      types[$"L*{bits} image"] = bits switch {
        8 => new("F", LabEyeImEncoding.FloatFromUInt8),
        16 => new("F", LabEyeImEncoding.FloatFromUInt16),
        32 => new("F", LabEyeImEncoding.FloatFromUInt32),
        _ => new("F", LabEyeImEncoding.FloatFromBits, Bits: bits),
      };

    return types;
  }

  /// <summary>Whether Pillow's table has this type at all, readable or not.</summary>
  public static bool IsListed(string imageType) => _types.ContainsKey(imageType);

  /// <summary>The layout of an <c>Image type</c>, or <c>null</c> where it has none that can be read.</summary>
  public static LabEyeImLayout? Of(string imageType) => _types.GetValueOrDefault(imageType);

  /// <summary>How many bytes one row of one band takes, or of all bands where they are interleaved by pixel.</summary>
  public long RowBytes(int width) => this.Encoding switch {
    LabEyeImEncoding.Bilevel => (width + 7L) / 8,
    LabEyeImEncoding.Packed2 => (width * 2L + 7) / 8,
    LabEyeImEncoding.Packed4 => (width * 4L + 7) / 8,
    LabEyeImEncoding.Byte or LabEyeImEncoding.FloatFromUInt8 or LabEyeImEncoding.FloatFromInt8 => width,
    LabEyeImEncoding.LineInterleaved => (long)width * this.Bands,
    LabEyeImEncoding.PixelInterleaved or LabEyeImEncoding.Planes => width * 3L,
    LabEyeImEncoding.UInt16Little or LabEyeImEncoding.UInt16Big or LabEyeImEncoding.FloatFromUInt16 or LabEyeImEncoding.FloatFromInt16 => width * 2L,
    LabEyeImEncoding.FloatFromBits => ((long)width * this.Bits + 7) / 8,
    _ => width * 4L,
  };

  /// <summary>How many bytes one frame takes.</summary>
  public long FrameBytes(int width, int height) => this.RowBytes(width) * height;

  /// <summary>How many bytes a pixel takes in <see cref="LabEyeImFile.Samples"/>.</summary>
  public static int SampleBytes(string mode) => mode switch {
    "1" or "L" or "P" => 1,
    "LA" or "PA" or "I;16" or "I;16L" or "I;16B" => 2,
    "RGB" or "YCbCr" => 3,
    _ => 4,
  };
}
