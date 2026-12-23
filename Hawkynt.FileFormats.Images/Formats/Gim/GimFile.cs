using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Codecs.ConsoleTextures;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Gim;

/// <summary>A Sony GIM picture file, the PSP SDK's texture container (and its big-endian PS3 form).</summary>
/// <remarks>
/// Chunk tree, pixel and palette formats and the PSP swizzle follow PuyoTools (MIT); see SPEC.md.
/// </remarks>
[FormatMagicBytes([0x4D, 0x49, 0x47, 0x2E, 0x30, 0x30, 0x2E, 0x31])]
[FormatMagicBytes([0x2E, 0x47, 0x49, 0x4D, 0x31, 0x2E, 0x30, 0x30])]
public readonly record struct GimFile :
  IImageFormatReader<GimFile>, IImageToRawImage<GimFile>, IImageFromRawImage<GimFile>, IImageFormatWriter<GimFile>,
  IMultiImageFileFormat<GimFile>, IImageInfoReader<GimFile> {

  static string IImageFormatMetadata<GimFile>.PrimaryExtension => ".gim";
  static string[] IImageFormatMetadata<GimFile>.FileExtensions => [".gim"];
  static GimFile IImageFormatReader<GimFile>.FromSpan(ReadOnlySpan<byte> data) => GimReader.FromSpan(data);
  static byte[] IImageFormatWriter<GimFile>.ToBytes(GimFile file) => GimWriter.ToBytes(file);

  /// <summary>Whether the file is the big-endian PS3 form (<c>.GIM1.00</c>) rather than the PSP one (<c>MIG.00.1</c>).</summary>
  public bool BigEndian { get; init; }

  /// <summary>Every picture block in file order.</summary>
  public IReadOnlyList<GimPicture> Pictures { get; init; }

  /// <summary>The file-info block's original file name, or <see langword="null"/> without one.</summary>
  public string? OriginalName { get; init; }

  /// <summary>The file-info block's user name.</summary>
  public string? User { get; init; }

  /// <summary>The file-info block's time stamp, as the tool wrote it.</summary>
  public string? Timestamp { get; init; }

  /// <summary>The file-info block's program name.</summary>
  public string? Program { get; init; }

  public int Width => this.Pictures is { Count: > 0 } p ? p[0].Width : 0;
  public int Height => this.Pictures is { Count: > 0 } p ? p[0].Height : 0;

  public static GimFile FromSpan(ReadOnlySpan<byte> data) => GimReader.FromSpan(data);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = GimReader.FromSpan(header);
      if (file.Pictures.Count == 0)
        return null;

      var first = file.Pictures[0];
      var mode = GimPicture.IsIndexed(first.PixelFormat) ? "Indexed" : GimPicture.IsDxt(first.PixelFormat) ? "RGBA (block)" : "RGBA";
      return new(first.Width, first.Height, first.BitsPerPixel, mode, first.PixelFormat.ToString(), file.Pictures.Count);
    } catch (Exception ex) when (ex is System.IO.InvalidDataException or NotSupportedException or ArgumentException) {
      return null;
    }
  }

  public static int ImageCount(GimFile file) => file.Pictures.Count;

  public static RawImage ToRawImage(GimFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(GimFile file, int index) {
    if (file.Pictures is not { Count: > 0 })
      throw new InvalidOperationException("The GIM file holds no picture.");
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Pictures.Count);

    return DecodePicture(file.Pictures[index]);
  }

  /// <summary>Wraps any picture as one unswizzled RGBA8888 picture: the format's lossless choice.</summary>
  public static GimFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > ushort.MaxValue || image.Height is <= 0 or > ushort.MaxValue)
      throw new ArgumentException($"A GIM picture is 1 to {ushort.MaxValue} pixels on a side, not {image.Width}×{image.Height}.", nameof(image));

    var rgba = image.ToRgba32();
    var picture = new GimPicture {
      PixelFormat = GimPixelFormat.Rgba8888, Width = image.Width, Height = image.Height,
      PitchAlignment = 16, HeightAlignment = 1,
    };
    var stride = picture.Stride;
    var stored = new byte[stride * picture.StoredRows];
    for (var y = 0; y < image.Height; ++y)
      rgba.AsSpan(y * image.Width * 4, image.Width * 4).CopyTo(stored.AsSpan(y * stride));

    return new() { Pictures = [picture with { PixelData = stored }] };
  }

  /// <summary>Decodes one picture to RGBA32.</summary>
  internal static RawImage DecodePicture(GimPicture picture) {
    var format = picture.PixelFormat;
    if (!GimPicture.IsKnown(format))
      throw new NotSupportedException($"GIM pixel format 0x{(ushort)format:X4} is not decoded.");

    int width = picture.Width, height = picture.Height;
    if (width <= 0 || height <= 0)
      throw new System.IO.InvalidDataException($"The GIM picture has no area ({width}×{height}).");

    var stride = picture.Stride;
    var rows = GimPicture.IsDxt(format) ? GimPicture.RoundUp(picture.StoredRows, 4) : picture.StoredRows;
    var needed = (long)stride * rows;
    if (picture.PixelData.Length < needed)
      throw new System.IO.InvalidDataException($"The GIM picture needs {needed} bytes of pixels but holds {picture.PixelData.Length}.");

    ReadOnlySpan<byte> pixels = picture.PixelData.AsSpan(0, (int)needed);
    if (picture.Swizzled) {
      if (GimPicture.IsDxt(format))
        throw new NotSupportedException("Swizzled DXT GIM pictures are not decoded: no source describes how the PSP swizzle meets DXT blocks.");

      // The swizzle needs whole blocks; a malformed alignment that leaves partial ones is refused.
      if (stride % TextureSwizzle.PspBlockStride != 0 || rows % TextureSwizzle.PspBlockRows != 0)
        throw new System.IO.InvalidDataException($"A swizzled GIM picture must be stored in whole 16-byte × 8-row blocks ({stride}×{rows}).");

      var linear = new byte[needed];
      TextureSwizzle.PspUnswizzle(pixels, linear, stride, rows);
      pixels = linear;
    }

    var output = new byte[checked(width * height * 4)];
    if (GimPicture.IsDxt(format))
      _DecodeDxt(pixels, stride, width, height, format, output);
    else if (GimPicture.IsIndexed(format))
      _DecodeIndexed(pixels, stride, width, height, format, _DecodePalette(picture), output);
    else
      for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        _DecodeColor(format, pixels[(y * stride + x * picture.BitsPerPixel / 8)..], output.AsSpan((y * width + x) * 4, 4));

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = output };
  }

  private static byte[] _DecodePalette(GimPicture picture) {
    var format = picture.PaletteFormat;
    if (format is not (GimPixelFormat.Rgba5650 or GimPixelFormat.Rgba5551 or GimPixelFormat.Rgba4444 or GimPixelFormat.Rgba8888))
      throw new NotSupportedException($"GIM palette format 0x{(ushort)format:X4} is not decoded.");
    if (picture.Palette.Length == 0)
      throw new System.IO.InvalidDataException("An indexed GIM picture has no palette block.");

    var size = GimPicture.BitsOf(format) / 8;
    var count = picture.Palette.Length / size;
    var palette = new byte[count * 4];
    for (var i = 0; i < count; ++i)
      _DecodeColor(format, picture.Palette.AsSpan(i * size), palette.AsSpan(i * 4, 4));
    return palette;
  }

  private static void _DecodeIndexed(ReadOnlySpan<byte> pixels, int stride, int width, int height, GimPixelFormat format, byte[] palette, byte[] output) {
    var entries = palette.Length / 4;
    for (var y = 0; y < height; ++y) {
      var row = pixels[(y * stride)..];
      for (var x = 0; x < width; ++x) {
        var index = format switch {
          GimPixelFormat.Index4 => (uint)(row[x >> 1] >> ((x & 1) * 4) & 0xF),
          GimPixelFormat.Index8 => row[x],
          GimPixelFormat.Index16 => BinaryPrimitives.ReadUInt16LittleEndian(row[(x * 2)..]),
          _ => BinaryPrimitives.ReadUInt32LittleEndian(row[(x * 4)..]),
        };

        // An index past the palette's end is drawn transparent black, as the GE reads zeros there.
        if (index < entries)
          palette.AsSpan((int)index * 4, 4).CopyTo(output.AsSpan((y * width + x) * 4));
      }
    }
  }

  /// <summary>Expands one stored colour to RGBA; channels widen as PuyoTools does (<c>v × 255 / max</c>).</summary>
  private static void _DecodeColor(GimPixelFormat format, ReadOnlySpan<byte> source, Span<byte> rgba) {
    switch (format) {
      case GimPixelFormat.Rgba8888:
        source[..4].CopyTo(rgba);
        return;
      case GimPixelFormat.Rgba5650: {
        var v = BinaryPrimitives.ReadUInt16LittleEndian(source);
        rgba[0] = (byte)((v & 0x1F) * 255 / 31);
        rgba[1] = (byte)((v >> 5 & 0x3F) * 255 / 63);
        rgba[2] = (byte)((v >> 11 & 0x1F) * 255 / 31);
        rgba[3] = 255;
        return;
      }
      case GimPixelFormat.Rgba5551: {
        var v = BinaryPrimitives.ReadUInt16LittleEndian(source);
        rgba[0] = (byte)((v & 0x1F) * 255 / 31);
        rgba[1] = (byte)((v >> 5 & 0x1F) * 255 / 31);
        rgba[2] = (byte)((v >> 10 & 0x1F) * 255 / 31);
        rgba[3] = (byte)((v >> 15) * 255);
        return;
      }
      case GimPixelFormat.Rgba4444: {
        var v = BinaryPrimitives.ReadUInt16LittleEndian(source);
        rgba[0] = (byte)((v & 0xF) * 17);
        rgba[1] = (byte)((v >> 4 & 0xF) * 17);
        rgba[2] = (byte)((v >> 8 & 0xF) * 17);
        rgba[3] = (byte)((v >> 12 & 0xF) * 17);
        return;
      }
      default:
        throw new NotSupportedException($"GIM colour format {format} is not a direct colour format.");
    }
  }

  /// <summary>Puts PSP DXT blocks back into PC order and hands them to the shared BC decoders.</summary>
  /// <remarks>
  /// A PSP DXT1 block stores its four index bytes before the two endpoints; DXT3 and DXT5 store
  /// that colour half first and the alpha half after, and DXT5 keeps its two alpha endpoints after
  /// the six alpha-index bytes. PuyoTools reads them at exactly these offsets, and PPSSPP's block
  /// structures agree; Scarlet's DXT5 reader puts the endpoints first and is the odd one out.
  /// </remarks>
  private static void _DecodeDxt(ReadOnlySpan<byte> pixels, int stride, int width, int height, GimPixelFormat format, byte[] output) {
    var blockSize = GimPicture.BitsOf(format) == 4 ? 8 : 16;
    var blockRowBytes = stride * 4;
    var blocksPerRow = blockRowBytes / blockSize;
    Span<byte> block = stackalloc byte[16];
    Span<byte> decoded = stackalloc byte[64];
    for (var by = 0; by < (height + 3) / 4; ++by)
    for (var bx = 0; bx < Math.Min(blocksPerRow, (width + 3) / 4); ++bx) {
      var psp = pixels.Slice(by * blockRowBytes + bx * blockSize, blockSize);
      switch (format) {
        case GimPixelFormat.Dxt1 or GimPixelFormat.Dxt1Ext:
          psp[4..8].CopyTo(block);
          psp[..4].CopyTo(block[4..]);
          Bc1Decoder.DecodeBlock(block[..8], decoded);
          break;
        case GimPixelFormat.Dxt3 or GimPixelFormat.Dxt3Ext:
          psp[8..16].CopyTo(block);
          psp[4..8].CopyTo(block[8..]);
          psp[..4].CopyTo(block[12..]);
          Bc2Decoder.DecodeBlock(block, decoded);
          break;
        default:
          block[0] = psp[14];
          block[1] = psp[15];
          psp[8..14].CopyTo(block[2..]);
          psp[4..8].CopyTo(block[8..]);
          psp[..4].CopyTo(block[12..]);
          Bc3Decoder.DecodeBlock(block, decoded);
          break;
      }

      for (var py = 0; py < 4; ++py) {
        var y = by * 4 + py;
        if (y >= height)
          break;
        for (var px = 0; px < 4; ++px) {
          var x = bx * 4 + px;
          if (x < width)
            decoded.Slice((py * 4 + px) * 4, 4).CopyTo(output.AsSpan((y * width + x) * 4));
        }
      }
    }
  }
}
