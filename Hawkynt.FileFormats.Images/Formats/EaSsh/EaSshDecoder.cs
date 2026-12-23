using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.EaSsh;

/// <summary>Turns SSH image and palette records into pictures.</summary>
internal static class EaSshDecoder {

  public const byte Pal4 = 0x01;
  public const byte Pal8 = 0x02;
  public const byte Rgba5551 = 0x03;
  public const byte Rgb888 = 0x04;
  public const byte Rgba8888 = 0x05;

  /// <summary>Palette records: 32-bit RGBA, 16-colour RGBX5551, 24-bit RGB, 32-bit BGRA.</summary>
  public const byte Palette32 = 0x21;
  public const byte Palette5551 = 0x23;
  public const byte Palette24 = 0x24;
  public const byte Palette32Bgra = 0x2A;

  /// <summary>Bytes of a palette record's header after the id and link: count, height, colours, first colour, x, y.</summary>
  public const int PaletteHeaderSize = 12;

  /// <summary>GS alpha, where 0x80 is opaque, on the 0–255 scale; larger values saturate, as Scarlet reads them.</summary>
  public static byte FromGsAlpha(byte alpha) => (byte)Math.Min(255, alpha * 255 / 128);

  /// <summary>0–255 alpha on the GS scale.</summary>
  public static byte ToGsAlpha(byte alpha) => (byte)((alpha * 128 + 127) / 255);

  public static int BitsPerPixel(byte type) => type switch {
    Pal4 => 4,
    Pal8 => 8,
    Rgba5551 => 16,
    Rgb888 => 24,
    Rgba8888 => 32,
    _ => 0,
  };

  public static bool IsPalette(byte id) => id is Palette32 or Palette5551 or Palette24 or Palette32Bgra;

  public static RawImage Decode(EaSshEntry entry, IReadOnlyList<EaSshEntry> archive) {
    var width = entry.Width;
    var height = entry.Height;
    if (IsPalette(entry.Type)) {
      // A palette stored as an entry of its own: show it as the strip of colours it is.
      var (strip, alpha) = _Palette(entry.Type, entry.Data, width * height, false);
      return _Indexed(width, height, _Ramp(width * height), strip, alpha);
    }

    var bits = BitsPerPixel(entry.Type);
    if (bits == 0)
      throw new NotSupportedException(entry.Type is >= 0x08 and <= 0x0F
        ? $"SSH image type 0x{entry.Type:X2} is GST compressed, a separate EA codec that is not supported."
        : $"SSH image type 0x{entry.Type:X2} is not a PS2 type this reader supports.");

    var needed = ((long)width * height * bits + 7) / 8;
    if (entry.Data.Length < needed)
      throw new System.IO.InvalidDataException($"SSH image {entry.Tag} holds {entry.Data.Length} of its {needed} bytes.");

    var data = entry.Data.AsSpan(0, (int)needed);
    switch (entry.Type) {
      case Pal8:
      case Pal4: {
        var colors = entry.Type == Pal8 ? 256 : 16;
        var (palette, alpha) = _FindPalette(entry, archive, colors);
        var stored = entry.IsSwizzled
          ? entry.Type == Pal8 ? Ps2Swizzle.Unswizzle8(data, width, height) : Ps2Swizzle.Unswizzle4(data, width, height)
          : data.ToArray();
        var indices = entry.Type == Pal8 ? stored : _Expand4(stored, width * height);
        return _Indexed(width, height, indices, palette, alpha);
      }
      case Rgba5551:
        if (entry.IsSwizzled)
          throw new NotSupportedException("Swizzled 16-bit SSH images are not supported: no verified unswizzle.");

        var bgra = new byte[width * height * 4];
        for (var i = 0; i < width * height; ++i)
          _Write5551(BinaryPrimitives.ReadUInt16LittleEndian(data[(2 * i)..]), bgra.AsSpan(4 * i), true);

        return new() { Width = width, Height = height, Format = PixelFormat.Bgra32, PixelData = bgra };
      case Rgb888:
        return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = data.ToArray() };
      default: {
        var rgba = data.ToArray();
        for (var i = 3; i < rgba.Length; i += 4)
          rgba[i] = FromGsAlpha(rgba[i]);

        return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
      }
    }
  }

  /// <summary>The image's own palette attachment, else the first palette entry in the archive, as EA's tools look for it.</summary>
  private static (byte[] Rgb, byte[] Alpha) _FindPalette(EaSshEntry entry, IReadOnlyList<EaSshEntry> archive, int colors) {
    foreach (var attachment in entry.Attachments) {
      if (!IsPalette(attachment.Id))
        continue;

      if (attachment.Body.Length < PaletteHeaderSize)
        throw new System.IO.InvalidDataException("SSH palette attachment is truncated.");

      var count = BinaryPrimitives.ReadUInt16LittleEndian(attachment.Body) * Math.Max(1, (int)BinaryPrimitives.ReadUInt16LittleEndian(attachment.Body.AsSpan(2)));
      var swizzled = (BinaryPrimitives.ReadUInt16LittleEndian(attachment.Body.AsSpan(8)) & EaSshEntry.SwizzledFlag) != 0;
      return _Fit(_Palette(attachment.Id, attachment.Body.AsSpan(PaletteHeaderSize), count, swizzled), colors);
    }

    foreach (var other in archive)
      if (IsPalette(other.Type))
        return _Fit(_Palette(other.Type, other.Data, other.Width * other.Height, other.IsSwizzled), colors);

    throw new System.IO.InvalidDataException($"SSH image {entry.Tag} needs a palette and the archive has none.");
  }

  private static (byte[] Rgb, byte[] Alpha) _Fit((byte[] Rgb, byte[] Alpha) palette, int colors) {
    var rgb = new byte[colors * 3];
    var alpha = new byte[colors];
    palette.Rgb.AsSpan(0, Math.Min(rgb.Length, palette.Rgb.Length)).CopyTo(rgb);
    palette.Alpha.AsSpan(0, Math.Min(alpha.Length, palette.Alpha.Length)).CopyTo(alpha);
    return (rgb, alpha);
  }

  /// <summary>Reads a palette record's colours; a 32-bit palette flagged swizzled is put back from CSM1 order.</summary>
  private static (byte[] Rgb, byte[] Alpha) _Palette(byte id, ReadOnlySpan<byte> data, int count, bool swizzled) {
    var stride = id switch { Palette5551 => 2, Palette24 => 3, Palette32Bgra when data.Length < count * 4 => 3, _ => 4 };
    count = Math.Min(Math.Clamp(count, 0, 256), data.Length / stride);
    var argb = new uint[count];
    for (var i = 0; i < count; ++i) {
      var entry = data.Slice(i * stride, stride);
      argb[i] = (id, stride) switch {
        (Palette32, _) => (uint)FromGsAlpha(entry[3]) << 24 | (uint)entry[0] << 16 | (uint)entry[1] << 8 | entry[2],
        (Palette32Bgra, 4) => (uint)entry[3] << 24 | (uint)entry[2] << 16 | (uint)entry[1] << 8 | entry[0],
        (Palette32Bgra, _) => 0xFF000000u | (uint)entry[2] << 16 | (uint)entry[1] << 8 | entry[0],
        (Palette24, _) => 0xFF000000u | (uint)entry[0] << 16 | (uint)entry[1] << 8 | entry[2],
        _ => _From5551(BinaryPrimitives.ReadUInt16LittleEndian(entry)),
      };
    }

    if (swizzled && id == Palette32)
      Ps2Swizzle.ReorderPalette<uint>(argb);

    var rgb = new byte[count * 3];
    var alpha = new byte[count];
    for (var i = 0; i < count; ++i) {
      rgb[i * 3] = (byte)(argb[i] >> 16);
      rgb[i * 3 + 1] = (byte)(argb[i] >> 8);
      rgb[i * 3 + 2] = (byte)argb[i];
      alpha[i] = (byte)(argb[i] >> 24);
    }

    return (rgb, alpha);
  }

  /// <summary>RGBX5551 palette entry: the top bit is not alpha, so every colour is opaque.</summary>
  private static uint _From5551(ushort value) {
    Span<byte> bgra = stackalloc byte[4];
    _Write5551(value, bgra, false);
    return (uint)bgra[3] << 24 | (uint)bgra[2] << 16 | (uint)bgra[1] << 8 | bgra[0];
  }

  private static void _Write5551(ushort value, Span<byte> bgra, bool alphaBit) {
    var r = value & 0x1F;
    var g = (value >> 5) & 0x1F;
    var b = (value >> 10) & 0x1F;
    bgra[0] = (byte)(b << 3 | b >> 2);
    bgra[1] = (byte)(g << 3 | g >> 2);
    bgra[2] = (byte)(r << 3 | r >> 2);
    bgra[3] = !alphaBit || (value & 0x8000) != 0 ? (byte)255 : (byte)0;
  }

  private static byte[] _Expand4(ReadOnlySpan<byte> packed, int count) {
    var result = new byte[count];
    for (var i = 0; i < count; ++i)
      result[i] = (byte)((packed[i >> 1] >> (i & 1) * 4) & 0x0F);

    return result;
  }

  private static byte[] _Ramp(int count) {
    var result = new byte[count];
    for (var i = 0; i < count; ++i)
      result[i] = (byte)i;

    return result;
  }

  private static RawImage _Indexed(int width, int height, byte[] indices, byte[] palette, byte[] alpha) => new() {
    Width = width,
    Height = height,
    Format = PixelFormat.Indexed8,
    PixelData = indices,
    Palette = palette,
    PaletteCount = palette.Length / 3,
    AlphaTable = alpha,
  };
}
