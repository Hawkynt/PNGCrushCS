using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Bclim;
using FileFormat.Core;
using FileFormat.Gx2;
using FileFormat.PicaTexture;

namespace FileFormat.Bflim;

/// <summary>A NintendoWare layout image (BFLIM): texel data followed by a FLIM footer.</summary>
/// <remarks>
/// Two flavours share the name. Little-endian files come from the 3DS and hold PICA200 texels
/// numbered as in BCLIM; big-endian files come from the Wii U and hold a GX2 surface whose tile mode
/// and swizzle sit in the footer. Both are read and written back as stored; pictures are encoded to
/// the 3DS flavour only. See SPEC.md.
/// </remarks>
[FormatMimeType("image/x-nintendo-bflim")]
public sealed record BflimFile : IImageFormatReader<BflimFile>, IImageToRawImage<BflimFile>, IImageFromRawImage<BflimFile>, IImageFormatWriter<BflimFile>, IImageInfoReader<BflimFile> {

  internal const int FooterSize = 0x28;

  /// <summary>The largest side the PICA200 samples.</summary>
  public const int MaxPicaDimension = 1024;

  /// <summary>The largest side a GX2 surface has.</summary>
  public const int MaxGx2Dimension = 8192;

  /// <summary>The version the 3DS tools write, 7.2.1.0.</summary>
  public const uint Default3dsVersion = 0x07020100;

  /// <summary>The alignment 3DS files carry.</summary>
  public const ushort Default3dsAlignment = 0x80;

  static string IImageFormatMetadata<BflimFile>.PrimaryExtension => ".bflim";
  static string[] IImageFormatMetadata<BflimFile>.FileExtensions => [".bflim"];
  static byte[] IImageFormatWriter<BflimFile>.ToBytes(BflimFile file) => ToBytes(file);

  /// <summary>True for the big-endian Wii U flavour, false for the 3DS.</summary>
  public bool IsBigEndian { get; init; }

  /// <summary>Visible width in pixels.</summary>
  public int Width { get; init; }

  /// <summary>Visible height in pixels.</summary>
  public int Height { get; init; }

  /// <summary>The footer's alignment field.</summary>
  public ushort Alignment { get; init; }

  /// <summary>The format number as stored; its meaning depends on <see cref="IsBigEndian"/>.</summary>
  public byte FormatCode { get; init; }

  /// <summary>Wii U: tile mode in bits 0-4 and swizzle in bits 5-7. 3DS: an orientation flag, 0 when upright.</summary>
  public byte TileModeAndSwizzle { get; init; }

  /// <summary>The FLIM header's version word.</summary>
  public uint Version { get; init; }

  /// <summary>The texel data before the footer.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>The 3DS texel format, or null for Wii U files and unknown numbers.</summary>
  public PicaTextureFormat? PicaFormat => this.IsBigEndian ? null : BclimFile.FormatFromCode(this.FormatCode);

  /// <summary>The Wii U GX2 tile mode.</summary>
  public Gx2TileMode TileMode => (Gx2TileMode)(this.TileModeAndSwizzle & 0x1F);

  /// <summary>The Wii U GX2 swizzle word (pipe and bank swizzle in bits 8-10).</summary>
  public uint Swizzle => (uint)(this.TileModeAndSwizzle >> 5) << 8;

  /// <summary>The GX2 surface format and component selectors (0-3 a channel, 4 zero, 5 one) a Wii U format number stands for.</summary>
  public static (uint Format, byte[] Selectors)? Gx2Format(byte code) => code switch {
    0 => (0x001, [0, 0, 0, 5]),         // L8
    1 => (0x001, [5, 5, 5, 0]),         // A8
    2 => (0x002, [0, 0, 0, 1]),         // LA4
    3 => (0x007, [0, 0, 0, 1]),         // LA8
    4 => (0x007, [0, 1, 4, 5]),         // HILO8
    5 => (0x008, [0, 1, 2, 5]),         // RGB565
    7 => (0x00A, [0, 1, 2, 3]),         // RGB5A1
    8 => (0x00B, [0, 1, 2, 3]),         // RGBA4
    9 => (0x01A, [0, 1, 2, 3]),         // RGBA8
    12 => (0x031, [0, 1, 2, 3]),        // BC1
    13 => (0x032, [0, 1, 2, 3]),        // BC2
    14 => (0x033, [0, 1, 2, 3]),        // BC3
    15 => (0x034, [0, 0, 0, 5]),        // BC4 as luminance
    16 => (0x034, [5, 5, 5, 0]),        // BC4 as alpha
    17 => (0x035, [0, 0, 0, 1]),        // BC5 as luminance and alpha
    20 => (0x41A, [0, 1, 2, 3]),        // RGBA8 sRGB
    21 => (0x431, [0, 1, 2, 3]),        // BC1 sRGB
    22 => (0x432, [0, 1, 2, 3]),        // BC2 sRGB
    23 => (0x433, [0, 1, 2, 3]),        // BC3 sRGB
    24 => (0x019, [0, 1, 2, 3]),        // RGB10A2
    _ => null,
  };

  private readonly record struct Footer(bool BigEndian, uint Version, int Width, int Height, ushort Alignment, byte Format, byte TileModeAndSwizzle, uint ImageSize);

  private static Footer? _ReadFooter(ReadOnlySpan<byte> data) {
    if (data.Length < FooterSize)
      return null;

    var footer = data[^FooterSize..];
    if (!footer.StartsWith("FLIM"u8) || !footer[0x14..].StartsWith("imag"u8))
      return null;

    bool bigEndian;
    if (footer[4] == 0xFE && footer[5] == 0xFF)
      bigEndian = true;
    else if (footer[4] == 0xFF && footer[5] == 0xFE)
      bigEndian = false;
    else
      return null;

    return new(bigEndian, _U32(footer[0x08..], bigEndian), _U16(footer[0x1C..], bigEndian), _U16(footer[0x1E..], bigEndian),
      _U16(footer[0x20..], bigEndian), footer[0x22], footer[0x23], _U32(footer[0x24..], bigEndian));
  }

  private static ushort _U16(ReadOnlySpan<byte> data, bool bigEndian)
    => bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data) : BinaryPrimitives.ReadUInt16LittleEndian(data);

  private static uint _U32(ReadOnlySpan<byte> data, bool bigEndian)
    => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(data) : BinaryPrimitives.ReadUInt32LittleEndian(data);

  private static void _Write16(Span<byte> data, int value, bool bigEndian) {
    if (bigEndian)
      BinaryPrimitives.WriteUInt16BigEndian(data, (ushort)value);
    else
      BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)value);
  }

  private static void _Write32(Span<byte> data, uint value, bool bigEndian) {
    if (bigEndian)
      BinaryPrimitives.WriteUInt32BigEndian(data, value);
    else
      BinaryPrimitives.WriteUInt32LittleEndian(data, value);
  }

  /// <summary>A FLIM header and an <c>imag</c> section must close the data.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => _ReadFooter(header) != null;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (_ReadFooter(header) is not { } footer || footer.Width == 0 || footer.Height == 0)
      return null;

    if (!footer.BigEndian)
      return BclimFile.FormatFromCode(footer.Format) is { } pica
        ? new(footer.Width, footer.Height, PicaTextureCodec.BitsPerPixel(pica), "RGBA", pica.ToString())
        : null;

    if (Gx2Format(footer.Format) is not { } gx2 || Gx2SurfaceDecoder.Element(gx2.Format) is not { } element)
      return null;

    return new(footer.Width, footer.Height, element.BitsPerElement / (element.BlockSize * element.BlockSize), "RGBA", Gx2SurfaceDecoder.Name(gx2.Format));
  }

  public static BflimFile FromSpan(ReadOnlySpan<byte> data) {
    var footer = _ReadFooter(data) ?? throw new InvalidDataException("Not a BFLIM file: no FLIM footer with an imag section at the end.");
    var available = data.Length - FooterSize;
    long size;
    if (footer.BigEndian) {
      if (footer.Width is <= 0 or > MaxGx2Dimension || footer.Height is <= 0 or > MaxGx2Dimension)
        throw new InvalidDataException($"BFLIM dimensions {footer.Width}x{footer.Height} are outside 1..{MaxGx2Dimension}.");
      if (Gx2Format(footer.Format) is not { } gx2)
        throw new InvalidDataException($"Wii U BFLIM format {footer.Format} is not defined.");

      var tileMode = (Gx2TileMode)(footer.TileModeAndSwizzle & 0x1F);
      if (tileMode is < Gx2TileMode.LinearAligned or > Gx2TileMode.LinearSpecial)
        throw new InvalidDataException($"Wii U BFLIM tile mode {(int)tileMode} is not defined.");

      var (blockSize, bits) = Gx2SurfaceDecoder.Element(gx2.Format)!.Value;
      var (elementsX, elementsY) = Gx2SurfaceDecoder.LevelElements(footer.Width, footer.Height, 0, blockSize);
      size = Gx2AddrLib.ComputeSurfaceInfo(tileMode, bits, elementsX, elementsY, 1, 0, false, false).Size;
      // Writers store the image size; the surface may legitimately be no longer than that.
      size = Math.Max(size, Math.Min(footer.ImageSize, (uint)Math.Max(available, 0)));
    } else {
      if (footer.Width is <= 0 or > MaxPicaDimension || footer.Height is <= 0 or > MaxPicaDimension)
        throw new InvalidDataException($"BFLIM dimensions {footer.Width}x{footer.Height} are outside 1..{MaxPicaDimension}.");
      if (BclimFile.FormatFromCode(footer.Format) is not { } pica)
        throw new InvalidDataException($"3DS BFLIM format {footer.Format} is not one of the PICA texture formats.");
      if (footer.TileModeAndSwizzle != 0)
        throw new InvalidDataException($"3DS BFLIM orientation flag {footer.TileModeAndSwizzle} (rotated or transposed texels) is not supported.");

      size = PicaTextureCodec.DataSize(PicaTextureCodec.StoredDimension(footer.Width), PicaTextureCodec.StoredDimension(footer.Height), pica);
    }

    if (size > available)
      throw new InvalidDataException($"BFLIM texture needs {size} bytes but only {Math.Max(available, 0)} precede the footer.");

    return new() {
      IsBigEndian = footer.BigEndian,
      Width = footer.Width,
      Height = footer.Height,
      Alignment = footer.Alignment,
      FormatCode = footer.Format,
      TileModeAndSwizzle = footer.TileModeAndSwizzle,
      Version = footer.Version,
      Data = data[..(int)size].ToArray(),
    };
  }

  public static byte[] ToBytes(BflimFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Width is <= 0 or > ushort.MaxValue || file.Height is <= 0 or > ushort.MaxValue)
      throw new InvalidOperationException($"BFLIM dimensions {file.Width}x{file.Height} do not fit the footer.");

    var output = new byte[file.Data.Length + FooterSize];
    file.Data.CopyTo(output, 0);
    var footer = output.AsSpan(file.Data.Length);
    var big = file.IsBigEndian;
    "FLIM"u8.CopyTo(footer);
    _Write16(footer[0x04..], 0xFEFF, big);
    _Write16(footer[0x06..], 0x14, big);
    _Write32(footer[0x08..], file.Version, big);
    _Write32(footer[0x0C..], (uint)output.Length, big);
    _Write16(footer[0x10..], 1, big);
    "imag"u8.CopyTo(footer[0x14..]);
    _Write32(footer[0x18..], 0x10, big);
    _Write16(footer[0x1C..], file.Width, big);
    _Write16(footer[0x1E..], file.Height, big);
    _Write16(footer[0x20..], file.Alignment, big);
    footer[0x22] = file.FormatCode;
    footer[0x23] = file.TileModeAndSwizzle;
    _Write32(footer[0x24..], (uint)file.Data.Length, big);
    return output;
  }

  public static RawImage ToRawImage(BflimFile file) {
    ArgumentNullException.ThrowIfNull(file);
    byte[] rgba;
    if (file.IsBigEndian) {
      var (format, selectors) = Gx2Format(file.FormatCode) ?? throw new InvalidDataException($"Wii U BFLIM format {file.FormatCode} is not defined.");
      var linear = Gx2SurfaceDecoder.UntileLevel(file.Data, format, file.TileMode, file.Swizzle, file.Width, file.Height, 1, 0, false, false);
      rgba = Gx2SurfaceDecoder.ToRgba(linear, format, file.Width, file.Height);
      Gx2SurfaceDecoder.ApplyComponentSelectors(rgba, selectors);
    } else {
      var format = file.PicaFormat ?? throw new InvalidDataException($"3DS BFLIM format {file.FormatCode} is not one of the PICA texture formats.");
      var storedWidth = PicaTextureCodec.StoredDimension(file.Width);
      var storedHeight = PicaTextureCodec.StoredDimension(file.Height);
      rgba = PicaTextureCodec.Crop(PicaTextureCodec.Decode(file.Data, storedWidth, storedHeight, format), storedWidth, file.Width, file.Height);
    }

    return new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>Encodes a picture as a 3DS BFLIM in RGBA8, or RGB8 when it has no alpha.</summary>
  public static BflimFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    return FromRawImage(image, PicaTextureCodec.LosslessFormat(image));
  }

  /// <summary>Encodes a picture as a 3DS BFLIM in a chosen uncompressed PICA format.</summary>
  public static BflimFile FromRawImage(RawImage image, PicaTextureFormat format) {
    var bclim = BclimFile.FromRawImage(image, format);
    return new() {
      IsBigEndian = false,
      Width = bclim.Width,
      Height = bclim.Height,
      Alignment = Default3dsAlignment,
      FormatCode = bclim.FormatCode,
      Version = Default3dsVersion,
      Data = bclim.TexelData,
    };
  }
}
