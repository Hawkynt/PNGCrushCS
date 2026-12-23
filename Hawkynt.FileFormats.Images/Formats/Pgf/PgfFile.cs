using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Pgf;

/// <summary>A Progressive Graphics File (libpgf): a wavelet-coded picture, lossless or lossy.</summary>
/// <remarks>
/// "PGF", a version byte of feature flags, the header size, a 16-byte header, an optional colour
/// table and user data, the byte length of each wavelet level, then the levels from the smallest
/// up, each a run of bit-plane coded macro blocks. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x50, 0x47, 0x46])]
public readonly record struct PgfFile : IImageFormatReader<PgfFile>, IImageToRawImage<PgfFile>, IImageFromRawImage<PgfFile>,
  IImageFormatWriter<PgfFile>, IImageInfoReader<PgfFile> {

  /// <summary>Header structure of major version 2.</summary>
  public const byte Version2 = 2;

  /// <summary>Coefficients were coded as 32-bit values (otherwise 16-bit).</summary>
  public const byte Pgf32 = 4;

  /// <summary>Levels are split into tiles so a region can be decoded alone.</summary>
  public const byte RegionOfInterest = 8;

  /// <summary>The coding scheme of major version 5: HL and LH coded one after the other.</summary>
  public const byte Version5 = 16;

  /// <summary>The header size is 32 bits wide.</summary>
  public const byte Version6 = 32;

  /// <summary>The header holds the codec version; a bitmap codes one pixel a coefficient.</summary>
  public const byte Version7 = 64;

  /// <summary>The flags libpgf 7 writes in its default 32-bit build.</summary>
  public const byte CurrentVersion = Version2 | Pgf32 | Version5 | Version6 | Version7;

  /// <summary>The codec version libpgf 7.26.50 stores: major 7, year 26, week 50.</summary>
  public const ushort CurrentCodecVersion = 7 | (26 << 4) | (50 << 10);

  internal const int HeaderSize = 16;
  internal const int ColorTableSize = 256 * 4;

  static string IImageFormatMetadata<PgfFile>.PrimaryExtension => ".pgf";
  static string[] IImageFormatMetadata<PgfFile>.FileExtensions => [".pgf"];
  static PgfFile IImageFormatReader<PgfFile>.FromSpan(ReadOnlySpan<byte> data) => PgfReader.FromSpan(data);
  static byte[] IImageFormatWriter<PgfFile>.ToBytes(PgfFile file) => PgfWriter.ToBytes(file);

  /// <summary>"PGF" followed by a version byte that carries the version-2 flag or no flag at all.</summary>
  static bool? IImageFormatMetadata<PgfFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length < 4 || !header.StartsWith("PGF"u8) ? null : header[3] == 0 || (header[3] & Version2) != 0 && (header[3] & 0x81) == 0;

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>The image mode, which fixes the channels and their depth.</summary>
  public PgfImageMode Mode { get; init; }

  /// <summary>Wavelet levels; 0 lets the writer choose as libpgf does.</summary>
  public int Levels { get; init; }

  /// <summary>Quantization: 0 is lossless, 4 libpgf's standard and from 4 on colour chroma is halved.</summary>
  public int Quality { get; init; }

  /// <summary>Significant bits of each channel of a 16- or 32-bit mode.</summary>
  public int UsedBitsPerChannel { get; init; }

  /// <summary>The version flags read from the file; the writer always writes <see cref="CurrentVersion"/>.</summary>
  public byte VersionFlags { get; init; }

  /// <summary>The codec version stored in a version-7 header.</summary>
  public ushort CodecVersion { get; init; }

  /// <summary>256 RGB triplets for <see cref="PgfImageMode.IndexedColor"/>, else null.</summary>
  public byte[]? Palette { get; init; }

  /// <summary>The user data (metadata) stored after the header, or null.</summary>
  public byte[]? UserData { get; init; }

  /// <summary>
  /// The pixels in libpgf's bitmap layout for the mode: rows padded to whole bytes, colour as
  /// B, G, R (and A or K), Lab as L, a, b, CMYK as libpgf's channel order, 16- and 32-bit samples
  /// little-endian, a bitmap one bit a pixel from the most significant bit.
  /// </summary>
  public byte[] PixelData { get; init; }

  public static int ChannelsOf(PgfImageMode mode) => mode switch {
    PgfImageMode.Bitmap or PgfImageMode.GrayScale or PgfImageMode.IndexedColor or PgfImageMode.Gray16 or PgfImageMode.Gray32 => 1,
    PgfImageMode.CmykColor or PgfImageMode.Cmyk64 or PgfImageMode.Rgba => 4,
    _ => 3,
  };

  public static int BitsPerPixelOf(PgfImageMode mode) => mode switch {
    PgfImageMode.Bitmap => 1,
    PgfImageMode.GrayScale or PgfImageMode.IndexedColor => 8,
    PgfImageMode.Rgb12 => 12,
    PgfImageMode.Gray16 or PgfImageMode.Rgb16 => 16,
    PgfImageMode.RgbColor or PgfImageMode.LabColor or PgfImageMode.HslColor or PgfImageMode.HsbColor => 24,
    PgfImageMode.Rgba or PgfImageMode.CmykColor or PgfImageMode.Gray32 => 32,
    PgfImageMode.Rgb48 or PgfImageMode.Lab48 => 48,
    PgfImageMode.Cmyk64 => 64,
    _ => throw new NotSupportedException($"PGF image mode {mode} is not supported."),
  };

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (header.Length < 8 || !header.StartsWith("PGF"u8))
      return null;

    var at = (header[3] & Version6) != 0 ? 8 : 6;
    if (header.Length < at + 10)
      return null;

    var width = BinaryPrimitives.ReadUInt32LittleEndian(header[at..]);
    var height = BinaryPrimitives.ReadUInt32LittleEndian(header[(at + 4)..]);
    if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue)
      return null;

    var mode = (PgfImageMode)header[at + 12];
    var bpp = header[at + 10];
    return new((int)width, (int)height, bpp, Enum.IsDefined(mode) ? mode.ToString() : null, header[at + 9] == 0 ? "PGF lossless" : "PGF lossy");
  }

  public static RawImage ToRawImage(PgfFile file) {
    var w = file.Width;
    var h = file.Height;
    var pitch = Codec.PgfColor.Pitch(w, BitsPerPixelOf(file.Mode));
    var src = file.PixelData;
    switch (file.Mode) {
      case PgfImageMode.Bitmap:
        return new() { Width = w, Height = h, Format = PixelFormat.Indexed1, PixelData = src[..], Palette = [0, 0, 0, 255, 255, 255], PaletteCount = 2 };
      case PgfImageMode.GrayScale:
        return new() { Width = w, Height = h, Format = PixelFormat.Gray8, PixelData = src[..] };
      case PgfImageMode.IndexedColor:
        return new() { Width = w, Height = h, Format = PixelFormat.Indexed8, PixelData = src[..], Palette = file.Palette?[..] ?? _GrayRamp(), PaletteCount = 256 };
      case PgfImageMode.RgbColor:
        return new() { Width = w, Height = h, Format = PixelFormat.Bgr24, PixelData = src[..] };
      case PgfImageMode.Rgba:
        return new() { Width = w, Height = h, Format = PixelFormat.Bgra32, PixelData = src[..] };
      case PgfImageMode.Gray16: {
        var dst = new byte[w * h * 2];
        for (var i = 0; i < w * h; ++i)
          BinaryPrimitives.WriteUInt16BigEndian(dst.AsSpan(i * 2), BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(i * 2)));

        return new() { Width = w, Height = h, Format = PixelFormat.Gray16, PixelData = dst };
      }
      case PgfImageMode.Gray32: {
        var dst = new byte[w * h * 2];
        for (var i = 0; i < w * h; ++i)
          BinaryPrimitives.WriteUInt16BigEndian(dst.AsSpan(i * 2), (ushort)(BinaryPrimitives.ReadUInt32LittleEndian(src.AsSpan(i * 4)) >> 15));

        return new() { Width = w, Height = h, Format = PixelFormat.Gray16, PixelData = dst };
      }
      case PgfImageMode.Rgb48: {
        var dst = new byte[w * h * 6];
        for (var i = 0; i < w * h; ++i)
          for (var c = 0; c < 3; ++c)
            BinaryPrimitives.WriteUInt16BigEndian(dst.AsSpan(i * 6 + c * 2), BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(i * 6 + (2 - c) * 2)));

        return new() { Width = w, Height = h, Format = PixelFormat.Rgb48, PixelData = dst };
      }
      case PgfImageMode.Cmyk64: {
        var dst = new byte[w * h * 3];
        for (var i = 0; i < w * h; ++i)
          _CmykToRgb(dst, i, src[i * 8 + 1], src[i * 8 + 3], src[i * 8 + 5], src[i * 8 + 7]);

        return new() { Width = w, Height = h, Format = PixelFormat.Rgb24, PixelData = dst };
      }
      case PgfImageMode.CmykColor: {
        var dst = new byte[w * h * 3];
        for (var i = 0; i < w * h; ++i)
          _CmykToRgb(dst, i, src[i * 4], src[i * 4 + 1], src[i * 4 + 2], src[i * 4 + 3]);

        return new() { Width = w, Height = h, Format = PixelFormat.Rgb24, PixelData = dst };
      }
      case PgfImageMode.LabColor or PgfImageMode.Lab48: {
        var dst = new byte[w * h * 3];
        var wide = file.Mode == PgfImageMode.Lab48;
        for (var i = 0; i < w * h; ++i) {
          double l, a, b;
          if (wide) {
            l = BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(i * 6)) * 100.0 / 65535;
            a = BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(i * 6 + 2)) / 257.0 - 128;
            b = BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(i * 6 + 4)) / 257.0 - 128;
          } else {
            l = src[i * 3] * 100.0 / 255;
            a = src[i * 3 + 1] - 128;
            b = src[i * 3 + 2] - 128;
          }

          _LabToRgb(dst, i, l, a, b);
        }

        return new() { Width = w, Height = h, Format = PixelFormat.Rgb24, PixelData = dst };
      }
      case PgfImageMode.HslColor or PgfImageMode.HsbColor:
        // Without a defined channel scaling these render as their three stored channels.
        return new() { Width = w, Height = h, Format = PixelFormat.Rgb24, PixelData = src[..] };
      case PgfImageMode.Rgb12: {
        var dst = new byte[w * h * 3];
        for (var y = 0; y < h; ++y)
          for (var x = 0; x < w; ++x) {
            var nibble = y * pitch * 2 + x * 3;
            int Nibble(int n) => (src[n >> 1] >> ((n & 1) * 4)) & 0xF;
            var o = (y * w + x) * 3;
            dst[o + 2] = (byte)(Nibble(nibble) * 17);
            dst[o + 1] = (byte)(Nibble(nibble + 1) * 17);
            dst[o] = (byte)(Nibble(nibble + 2) * 17);
          }

        return new() { Width = w, Height = h, Format = PixelFormat.Rgb24, PixelData = dst };
      }
      case PgfImageMode.Rgb16: {
        var dst = new byte[w * h * 3];
        for (var y = 0; y < h; ++y)
          for (var x = 0; x < w; ++x) {
            var word = BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(y * pitch + x * 2));
            var o = (y * w + x) * 3;
            dst[o] = (byte)(((word >> 11) & 0x1F) * 255 / 31);
            dst[o + 1] = (byte)(((word >> 5) & 0x3F) * 255 / 63);
            dst[o + 2] = (byte)((word & 0x1F) * 255 / 31);
          }

        return new() { Width = w, Height = h, Format = PixelFormat.Rgb24, PixelData = dst };
      }
      default:
        throw new NotSupportedException($"PGF image mode {file.Mode} is not supported.");
    }
  }

  /// <summary>Takes grey, palette, RGB, RGBA and their 16-bit forms as they are; everything else as RGBA.</summary>
  public static PgfFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var w = image.Width;
    var h = image.Height;
    switch (image.Format) {
      case PixelFormat.Gray8:
        return new() { Width = w, Height = h, Mode = PgfImageMode.GrayScale, PixelData = image.PixelData[..] };
      case PixelFormat.Indexed8 when image.Palette is { } palette && palette.Length >= 3 * Math.Max(1, image.PaletteCount) && image.AlphaTable == null: {
        var table = new byte[768];
        palette.AsSpan(0, Math.Min(palette.Length, 768)).CopyTo(table);
        return new() { Width = w, Height = h, Mode = PgfImageMode.IndexedColor, Palette = table, PixelData = image.PixelData[..] };
      }
      case PixelFormat.Gray16: {
        var dst = new byte[w * h * 2];
        for (var i = 0; i < w * h; ++i)
          BinaryPrimitives.WriteUInt16LittleEndian(dst.AsSpan(i * 2), BinaryPrimitives.ReadUInt16BigEndian(image.PixelData.AsSpan(i * 2)));

        return new() { Width = w, Height = h, Mode = PgfImageMode.Gray16, UsedBitsPerChannel = 16, PixelData = dst };
      }
      case PixelFormat.Rgb48: {
        var dst = new byte[w * h * 6];
        for (var i = 0; i < w * h; ++i)
          for (var c = 0; c < 3; ++c)
            BinaryPrimitives.WriteUInt16LittleEndian(dst.AsSpan(i * 6 + (2 - c) * 2), BinaryPrimitives.ReadUInt16BigEndian(image.PixelData.AsSpan(i * 6 + c * 2)));

        return new() { Width = w, Height = h, Mode = PgfImageMode.Rgb48, UsedBitsPerChannel = 16, PixelData = dst };
      }
      case PixelFormat.Rgb24 or PixelFormat.Bgr24: {
        var bgr = image.EnsureFormat(PixelFormat.Bgr24);
        return new() { Width = w, Height = h, Mode = PgfImageMode.RgbColor, PixelData = bgr.PixelData[..] };
      }
      default: {
        var bgra = image.EnsureFormat(PixelFormat.Bgra32);
        return new() { Width = w, Height = h, Mode = PgfImageMode.Rgba, PixelData = bgra.PixelData[..] };
      }
    }
  }

  private static byte[] _GrayRamp() {
    var ramp = new byte[768];
    for (var i = 0; i < 256; ++i)
      ramp[i * 3] = ramp[i * 3 + 1] = ramp[i * 3 + 2] = (byte)i;

    return ramp;
  }

  /// <summary>Uncalibrated ink-to-light conversion; a PGF carries no colour profile to do better.</summary>
  private static void _CmykToRgb(byte[] dst, int i, int c, int m, int y, int k) {
    dst[i * 3] = (byte)((255 - c) * (255 - k) / 255);
    dst[i * 3 + 1] = (byte)((255 - m) * (255 - k) / 255);
    dst[i * 3 + 2] = (byte)((255 - y) * (255 - k) / 255);
  }

  /// <summary>CIE L*a*b* (D50, as Photoshop's Lab mode) to sRGB through XYZ with Bradford adaptation to D65.</summary>
  private static void _LabToRgb(byte[] dst, int i, double l, double a, double b) {
    var fy = (l + 16) / 116;
    var fx = fy + a / 500;
    var fz = fy - b / 200;
    static double Inverse(double t) => t > 6.0 / 29 ? t * t * t : 3 * (6.0 / 29) * (6.0 / 29) * (t - 4.0 / 29);
    var x = 0.96422 * Inverse(fx);
    var y = 1.0 * Inverse(fy);
    var z = 0.82521 * Inverse(fz);
    var r = 3.1338561 * x - 1.6168667 * y - 0.4906146 * z;
    var g = -0.9787684 * x + 1.9161415 * y + 0.0334540 * z;
    var bl = 0.0719453 * x - 0.2289914 * y + 1.4052427 * z;
    static byte Encode(double v) {
      v = v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
      return (byte)Math.Clamp((int)Math.Round(v * 255), 0, 255);
    }

    dst[i * 3] = Encode(r);
    dst[i * 3 + 1] = Encode(g);
    dst[i * 3 + 2] = Encode(bl);
  }
}
