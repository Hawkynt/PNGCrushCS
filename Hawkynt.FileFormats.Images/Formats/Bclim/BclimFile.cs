using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.PicaTexture;

namespace FileFormat.Bclim;

/// <summary>A Nintendo 3DS NintendoWare layout image (BCLIM): PICA200 texel data followed by a CLIM footer.</summary>
/// <remarks>
/// The texels are stored at power-of-two dimensions of at least 8, the footer's <c>imag</c> section
/// names the visible size and the format. See SPEC.md for the layout and the sources.
/// </remarks>
[FormatMimeType("image/x-nintendo-bclim")]
public readonly record struct BclimFile : IImageFormatReader<BclimFile>, IImageToRawImage<BclimFile>, IImageFromRawImage<BclimFile>, IImageFormatWriter<BclimFile>, IImageInfoReader<BclimFile> {

  /// <summary>The CLIM header plus the <c>imag</c> section.</summary>
  internal const int FooterSize = 0x28;

  /// <summary>The largest texture side the PICA200 samples.</summary>
  public const int MaxDimension = 1024;

  /// <summary>The version bclimtool and the NintendoWare 3DS tools write, 2.2.0.0.</summary>
  public const uint DefaultVersion = 0x02020000;

  static string IImageFormatMetadata<BclimFile>.PrimaryExtension => ".bclim";
  static string[] IImageFormatMetadata<BclimFile>.FileExtensions => [".bclim"];
  static byte[] IImageFormatWriter<BclimFile>.ToBytes(BclimFile file) => ToBytes(file);

  /// <summary>Visible width in pixels.</summary>
  public int Width { get; init; }

  /// <summary>Visible height in pixels.</summary>
  public int Height { get; init; }

  /// <summary>The texel format.</summary>
  public PicaTextureFormat Format { get; init; }

  /// <summary>The format number as stored; 0x13 is a second number for ETC1 that some tools write.</summary>
  public byte FormatCode { get; init; }

  /// <summary>The CLIM header's version word.</summary>
  public uint Version { get; init; }

  /// <summary>The tiled texel data at <see cref="StoredWidth"/> by <see cref="StoredHeight"/>.</summary>
  public byte[] TexelData { get; init; }

  /// <summary>The width the texels are stored at.</summary>
  public int StoredWidth => PicaTextureCodec.StoredDimension(this.Width);

  /// <summary>The height the texels are stored at.</summary>
  public int StoredHeight => PicaTextureCodec.StoredDimension(this.Height);

  /// <summary>The BCLIM format numbers, which order the PICA formats differently from the GPU.</summary>
  internal static PicaTextureFormat? FormatFromCode(uint code) => code switch {
    0 => PicaTextureFormat.L8,
    1 => PicaTextureFormat.A8,
    2 => PicaTextureFormat.La4,
    3 => PicaTextureFormat.La8,
    4 => PicaTextureFormat.HiLo8,
    5 => PicaTextureFormat.Rgb565,
    6 => PicaTextureFormat.Rgb8,
    7 => PicaTextureFormat.Rgba5551,
    8 => PicaTextureFormat.Rgba4,
    9 => PicaTextureFormat.Rgba8,
    10 or 0x13 => PicaTextureFormat.Etc1,
    11 => PicaTextureFormat.Etc1A4,
    12 => PicaTextureFormat.L4,
    13 => PicaTextureFormat.A4,
    _ => null,
  };

  /// <summary>The BCLIM number of a PICA format.</summary>
  internal static byte CodeFromFormat(PicaTextureFormat format) => format switch {
    PicaTextureFormat.L8 => 0,
    PicaTextureFormat.A8 => 1,
    PicaTextureFormat.La4 => 2,
    PicaTextureFormat.La8 => 3,
    PicaTextureFormat.HiLo8 => 4,
    PicaTextureFormat.Rgb565 => 5,
    PicaTextureFormat.Rgb8 => 6,
    PicaTextureFormat.Rgba5551 => 7,
    PicaTextureFormat.Rgba4 => 8,
    PicaTextureFormat.Rgba8 => 9,
    PicaTextureFormat.Etc1 => 10,
    PicaTextureFormat.Etc1A4 => 11,
    PicaTextureFormat.L4 => 12,
    PicaTextureFormat.A4 => 13,
    _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Not a PICA texture format."),
  };

  private readonly record struct Footer(int Width, int Height, uint FormatCode, PicaTextureFormat? Format, uint Version, long ImageSize);

  private static Footer? _ReadFooter(ReadOnlySpan<byte> data) {
    if (data.Length < FooterSize)
      return null;

    var footer = data[^FooterSize..];
    if (!footer.StartsWith("CLIM"u8) || footer[4] != 0xFF || footer[5] != 0xFE || !footer[0x14..].StartsWith("imag"u8))
      return null;

    var code = BinaryPrimitives.ReadUInt32LittleEndian(footer[0x20..]);
    return new(
      BinaryPrimitives.ReadUInt16LittleEndian(footer[0x1C..]),
      BinaryPrimitives.ReadUInt16LittleEndian(footer[0x1E..]),
      code,
      FormatFromCode(code),
      BinaryPrimitives.ReadUInt32LittleEndian(footer[0x08..]),
      BinaryPrimitives.ReadUInt32LittleEndian(footer[0x24..]));
  }

  /// <summary>A CLIM header and an <c>imag</c> section must close the data.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => _ReadFooter(header) != null;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _ReadFooter(header) is { Format: { } format } footer && footer.Width > 0 && footer.Height > 0
      ? new(footer.Width, footer.Height, PicaTextureCodec.BitsPerPixel(format), "RGBA", format.ToString())
      : null;

  public static BclimFile FromSpan(ReadOnlySpan<byte> data) {
    var footer = _ReadFooter(data) ?? throw new InvalidDataException("Not a BCLIM file: no CLIM footer with an imag section at the end.");
    if (footer.Format is not { } format)
      throw new InvalidDataException($"BCLIM format {footer.FormatCode} is not one of the PICA texture formats.");
    if (footer.Width is <= 0 or > MaxDimension || footer.Height is <= 0 or > MaxDimension)
      throw new InvalidDataException($"BCLIM dimensions {footer.Width}x{footer.Height} are outside 1..{MaxDimension}.");

    var storedWidth = PicaTextureCodec.StoredDimension(footer.Width);
    var storedHeight = PicaTextureCodec.StoredDimension(footer.Height);
    var size = PicaTextureCodec.DataSize(storedWidth, storedHeight, format);
    var available = data.Length - FooterSize;
    if (size > available)
      throw new InvalidDataException($"BCLIM {format} texture of {storedWidth}x{storedHeight} needs {size} bytes but only {available} precede the footer.");

    return new() {
      Width = footer.Width,
      Height = footer.Height,
      Format = format,
      FormatCode = (byte)footer.FormatCode,
      Version = footer.Version,
      TexelData = data[..(int)size].ToArray(),
    };
  }

  public static byte[] ToBytes(BclimFile file) {
    _Validate(file);
    var texels = file.TexelData;
    var output = new byte[texels.Length + FooterSize];
    texels.CopyTo(output, 0);

    var footer = output.AsSpan(texels.Length);
    "CLIM"u8.CopyTo(footer);
    BinaryPrimitives.WriteUInt16LittleEndian(footer[0x04..], 0xFEFF);
    BinaryPrimitives.WriteUInt16LittleEndian(footer[0x06..], 0x14);
    BinaryPrimitives.WriteUInt32LittleEndian(footer[0x08..], file.Version == 0 ? DefaultVersion : file.Version);
    BinaryPrimitives.WriteUInt32LittleEndian(footer[0x0C..], (uint)output.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(footer[0x10..], 1);
    "imag"u8.CopyTo(footer[0x14..]);
    BinaryPrimitives.WriteUInt32LittleEndian(footer[0x18..], 0x10);
    BinaryPrimitives.WriteUInt16LittleEndian(footer[0x1C..], (ushort)file.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(footer[0x1E..], (ushort)file.Height);
    BinaryPrimitives.WriteUInt32LittleEndian(footer[0x20..], _StoredCode(file));
    BinaryPrimitives.WriteUInt32LittleEndian(footer[0x24..], (uint)texels.Length);
    return output;
  }

  private static uint _StoredCode(BclimFile file)
    => file.FormatCode == 0x13 && file.Format == PicaTextureFormat.Etc1 ? 0x13u : CodeFromFormat(file.Format);

  private static void _Validate(BclimFile file) {
    if (file.Width is <= 0 or > MaxDimension || file.Height is <= 0 or > MaxDimension)
      throw new InvalidOperationException($"BCLIM dimensions {file.Width}x{file.Height} are outside 1..{MaxDimension}.");
    if (!PicaTextureCodec.IsDefined(file.Format))
      throw new InvalidOperationException($"{file.Format} is not a PICA texture format.");

    var size = PicaTextureCodec.DataSize(file.StoredWidth, file.StoredHeight, file.Format);
    if (file.TexelData == null || file.TexelData.Length != size)
      throw new InvalidOperationException($"BCLIM {file.Format} texture of {file.StoredWidth}x{file.StoredHeight} needs exactly {size} bytes of texel data.");
  }

  public static RawImage ToRawImage(BclimFile file) {
    var rgba = PicaTextureCodec.Decode(file.TexelData, file.StoredWidth, file.StoredHeight, file.Format);
    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = PixelFormat.Rgba32,
      PixelData = PicaTextureCodec.Crop(rgba, file.StoredWidth, file.Width, file.Height),
    };
  }

  /// <summary>Encodes a picture as RGBA8, or RGB8 when it has no alpha; both are lossless.</summary>
  public static BclimFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    return FromRawImage(image, PicaTextureCodec.LosslessFormat(image));
  }

  /// <summary>Encodes a picture in a chosen uncompressed PICA format.</summary>
  public static BclimFile FromRawImage(RawImage image, PicaTextureFormat format) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > MaxDimension || image.Height is <= 0 or > MaxDimension)
      throw new ArgumentException($"BCLIM holds 1..{MaxDimension} pixels per side, not {image.Width}x{image.Height}.", nameof(image));

    var storedWidth = PicaTextureCodec.StoredDimension(image.Width);
    var storedHeight = PicaTextureCodec.StoredDimension(image.Height);
    var padded = PicaTextureCodec.Pad(image.ToRgba32(), image.Width, image.Height, storedWidth, storedHeight);
    return new() {
      Width = image.Width,
      Height = image.Height,
      Format = format,
      FormatCode = CodeFromFormat(format),
      Version = DefaultVersion,
      TexelData = PicaTextureCodec.Encode(padded, storedWidth, storedHeight, format),
    };
  }
}
