using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Gd;

/// <summary>Reads libgd <c>.gd</c> images in all three layouts libgd accepts.</summary>
public static class GdReader {

  /// <summary>Signature word of a GD 2.x palette file.</summary>
  public const ushort PaletteSignature = 0xFFFF;

  /// <summary>Signature word of a GD 2.x truecolour file.</summary>
  public const ushort TrueColorSignature = 0xFFFE;

  /// <summary>GD 1.x header: width, height, colour count byte, transparent word.</summary>
  private const int _GD1_HEADER_SIZE = 7;

  /// <summary>GD 2.x palette header: signature, width, height, truecolour byte, count word, transparent dword.</summary>
  private const int _GD2_PALETTE_HEADER_SIZE = 13;

  /// <summary>GD 2.x truecolour header: signature, width, height, truecolour byte, transparent dword.</summary>
  private const int _GD2_TRUECOLOR_HEADER_SIZE = 11;

  /// <summary>The value of the GD 1.x transparent word meaning "none".</summary>
  public const int Gd1NoTransparency = 257;

  public static GdFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("GD file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static GdFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static GdFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Recognises a GD 2.x header; GD 1.x has no signature and is left to the extension.</summary>
  /// <remarks>
  /// The two signature words alone are too weak to claim a file by, so the truecolour byte that
  /// has to repeat the signature, a non-empty size and, for palettes, a colour count of at most 256
  /// must agree as well.
  /// </remarks>
  public static bool? MatchesGd2Header(ReadOnlySpan<byte> header) => _ParseHeader(header, requireGd2: true) != null ? true : null;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (_ParseHeader(header, requireGd2: false) is not { } parsed)
      return null;

    return parsed.Variant == GdVariant.Gd2TrueColor
      ? new(parsed.Width, parsed.Height, 32, "ARGB (7-bit alpha)", "none")
      : new(parsed.Width, parsed.Height, 8, "Indexed", "none");
  }

  private readonly record struct Header(GdVariant Variant, int Width, int Height, int ColorsTotal, int Transparent, int PaletteOffset, int PixelOffset);

  private static Header? _ParseHeader(ReadOnlySpan<byte> data, bool requireGd2) {
    if (data.Length < 4)
      return null;

    var first = BinaryPrimitives.ReadUInt16BigEndian(data);
    if (first is TrueColorSignature or PaletteSignature) {
      if (data.Length < 7)
        return null;

      int width = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
      int height = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
      var trueColorByte = data[6];
      if (width == 0 || height == 0)
        return null;

      // libgd 2.0.12 and later insist the byte repeats the signature; files from 2.0.0-2.0.11
      // wrote truecolour under FF FF and are refused by libgd, and here too.
      if (first == TrueColorSignature) {
        if (trueColorByte != 1 || data.Length < _GD2_TRUECOLOR_HEADER_SIZE)
          return null;

        return new(GdVariant.Gd2TrueColor, width, height, 0, BinaryPrimitives.ReadInt32BigEndian(data[7..]), _GD2_TRUECOLOR_HEADER_SIZE, _GD2_TRUECOLOR_HEADER_SIZE);
      }

      if (trueColorByte != 0 || data.Length < _GD2_PALETTE_HEADER_SIZE)
        return null;

      int count = BinaryPrimitives.ReadUInt16BigEndian(data[7..]);
      if (count > GdFile.PaletteEntries)
        return null;

      return new(GdVariant.Gd2Palette, width, height, count, BinaryPrimitives.ReadInt32BigEndian(data[9..]),
        _GD2_PALETTE_HEADER_SIZE, _GD2_PALETTE_HEADER_SIZE + GdFile.PaletteEntries * 4);
    }

    if (requireGd2 || data.Length < _GD1_HEADER_SIZE)
      return null;

    int gd1Height = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
    if (first == 0 || gd1Height == 0)
      return null;

    return new(GdVariant.Gd1Palette, first, gd1Height, data[4], BinaryPrimitives.ReadUInt16BigEndian(data[5..]),
      _GD1_HEADER_SIZE, _GD1_HEADER_SIZE + GdFile.PaletteEntries * 3);
  }

  public static GdFile FromSpan(ReadOnlySpan<byte> data) {
    if (_ParseHeader(data, requireGd2: false) is not { } header)
      throw new InvalidDataException(data.Length < _GD1_HEADER_SIZE
        ? $"Data too small for a GD header ({data.Length} bytes)."
        : "Not a GD image: zero size, a truecolour byte that contradicts the signature, or more than 256 palette colours.");

    var bytesPerPixel = header.Variant == GdVariant.Gd2TrueColor ? 4 : 1;
    var pixelBytes = (long)header.Width * header.Height * bytesPerPixel;
    if (data.Length - header.PixelOffset < pixelBytes)
      throw new InvalidDataException($"A {header.Width}x{header.Height} {header.Variant} GD image needs {header.PixelOffset + pixelBytes} bytes; only {data.Length} are present.");

    byte[] palette = [];
    if (header.Variant != GdVariant.Gd2TrueColor) {
      palette = new byte[GdFile.PaletteEntries * 4];
      var stored = data[header.PaletteOffset..header.PixelOffset];
      var entrySize = header.Variant == GdVariant.Gd1Palette ? 3 : 4;
      for (var i = 0; i < GdFile.PaletteEntries; ++i)
        stored.Slice(i * entrySize, entrySize).CopyTo(palette.AsSpan(i * 4));
    }

    return new() {
      Variant = header.Variant,
      Width = header.Width,
      Height = header.Height,
      ColorsTotal = header.ColorsTotal,
      Transparent = header.Transparent,
      Palette = palette,
      PixelData = data.Slice(header.PixelOffset, (int)pixelBytes).ToArray(),
    };
  }
}
