using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Bmp;
using FileFormat.Core;
using FileFormat.Png;

namespace FileFormat.Ico;

/// <summary>In-memory representation of an ICO file.</summary>
[FormatMagicBytes([0x00, 0x00, 0x01, 0x00])]
[FormatMimeType("image/vnd.microsoft.icon", "image/x-icon", "image/icon")]
[VerifiedBy(ConformanceOracle.ImageMagick, ConformanceOracle.XnView, ConformanceOracle.IrfanView, ConformanceOracle.FFmpeg)]
public sealed class IcoFile : IImageFormatReader<IcoFile>, IImageToRawImage<IcoFile>, IImageFromRawImage<IcoFile>, IImageFormatWriter<IcoFile>, IMultiImageFileFormat<IcoFile> {

  static string IImageFormatMetadata<IcoFile>.PrimaryExtension => ".ico";
  static string[] IImageFormatMetadata<IcoFile>.FileExtensions => [".ico"];
  static IcoFile IImageFormatReader<IcoFile>.FromSpan(ReadOnlySpan<byte> data) => IcoReader.FromSpan(data);
  static FormatCapability IImageFormatMetadata<IcoFile>.Capabilities => FormatCapability.HasDedicatedOptimizer | FormatCapability.MultiImage;

  /// <summary>Any size up to 256 a side, which is the largest a directory entry can state.</summary>
  static VideoMode[] IImageFormatMetadata<IcoFile>.VideoModes => [
    new("Icon", [(new IntegerRange(1, IcoDib.MaximumSide), new IntegerRange(1, IcoDib.MaximumSide))])
  ];
  static byte[] IImageFormatWriter<IcoFile>.ToBytes(IcoFile file) => IcoWriter.ToBytes(file);
  public IReadOnlyList<IcoImage> Images { get; init; } = [];

  /// <summary>Builds a one-entry icon holding the picture at its own size.</summary>
  public static IcoFile FromRawImage(RawImage image) => new() { Images = [IcoDib.FromRawImage(image)] };

  /// <summary>Returns the number of image entries in this ICO file.</summary>
  public static int ImageCount(IcoFile file) => file.Images.Count;

  /// <summary>Converts the image entry at the given index to a <see cref="RawImage"/>.</summary>
  public static RawImage ToRawImage(IcoFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if ((uint)index >= (uint)file.Images.Count)
      throw new ArgumentOutOfRangeException(nameof(index));

    var entry = file.Images[index];
    return entry.Format == IcoImageFormat.Png
      ? PngFile.ToRawImage(PngReader.FromBytes(entry.Data))
      : _DecodeDib(entry);
  }

  /// <summary>Converts the largest image entry of an ICO file to a <see cref="RawImage"/>.</summary>
  public static RawImage ToRawImage(IcoFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Images.Count == 0)
      throw new ArgumentException("ICO file contains no images.", nameof(file));

    var best = file.Images
      .OrderByDescending(i => i.Width * i.Height)
      .ThenByDescending(i => i.BitsPerPixel)
      .First();

    return best.Format == IcoImageFormat.Png
      ? PngFile.ToRawImage(PngReader.FromBytes(best.Data))
      : _DecodeDib(best);
  }

  /// <summary>
  /// Reads the colour table that follows the information header.
  /// </summary>
  /// <remarks>
  /// Both header shapes store blue, green and red in that order and differ only in whether a
  /// fourth, unused byte follows each entry. Read at the wrong stride the first colour still comes
  /// out right and every later one drifts, taking part of one neighbour and part of the next — a
  /// wrong picture rather than a refusal, which is why the stride has to come from the header.
  /// </remarks>
  private static byte[] _ReadPalette(byte[] dib, int paletteOffset, int paletteCount, int paletteEntrySize) {
    var palette = new byte[paletteCount * 3];
    for (var i = 0; i < paletteCount && paletteOffset + i * paletteEntrySize + 2 < dib.Length; ++i) {
      var off = paletteOffset + i * paletteEntrySize;
      palette[i * 3] = dib[off + 2];     // R
      palette[i * 3 + 1] = dib[off + 1]; // G
      palette[i * 3 + 2] = dib[off];     // B
    }

    return palette;
  }

  /// <summary>Refuses a bitmap whose rows end past its bytes, before room is made for the picture.</summary>
  private static void _RequireRows(byte[] dib, long dataOffset, int width, int height, int bitsPerPixel, long tolerated = 0) {
    var stride = ((long)width * bitsPerPixel + 31) / 32 * 4;
    if (width < 0 || height < 0 || dataOffset < 0 || dataOffset + (Int128)stride * height > dib.Length + tolerated)
      throw new InvalidDataException($"The bitmap states {width} x {height} pixels of {bitsPerPixel} bits, more than its {dib.Length} bytes hold.");
  }

  /// <summary>Turns one bitmap entry into the picture it draws.</summary>
  /// <remarks>
  /// Every row an icon stores starts on a four-byte boundary, whatever the depth. Above a byte a
  /// pixel that is only a matter of copying the row and leaving the padding behind; below one the
  /// row has to be taken apart, because an <c>Indexed1</c> or <c>Indexed4</c>
  /// <see cref="RawImage"/> runs its indices straight on across the picture with nothing between
  /// the rows. The padding was previously carried over as if it were picture, which costs nothing
  /// on the first row and slides every row after it — a two by two monochrome icon came out with
  /// its second row six pixels late.
  /// </remarks>
  private static RawImage _DecodeDib(IcoImage entry) {
    var dib = entry.Data;

    if (dib.Length < 40)
      throw new InvalidOperationException("BMP DIB data too small for BITMAPINFOHEADER.");

    // Which of the two information headers this is decides where the depth sits, how wide a palette
    // entry is, and whether there is a colour count to read at all — so it is asked before any of
    // those fields is taken.
    var isCoreHeader = IcoDib.IsCoreHeader(dib);

    var biSize = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(0));
    var biBitCount = IcoDib.ReadBitCount(dib);
    var paletteEntrySize = IcoDib.PaletteEntrySize(dib);

    // biClrUsed is a BITMAPINFOHEADER field; the older header has no such thing and offset 32 is
    // already past its end.
    var biClrUsed = isCoreHeader ? 0 : BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(32));

    var width = entry.Width;
    var height = entry.Height;

    switch (biBitCount) {
      case 32: {
        var dataOffset = biSize;
        var stride = width * 4;
        _RequireRows(dib, dataOffset, width, height, biBitCount);
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; ++y)
          dib.AsSpan(dataOffset + (height - 1 - y) * stride, stride).CopyTo(pixels.AsSpan(y * stride));

        return new RawImage {
          Width = width,
          Height = height,
          Format = PixelFormat.Bgra32,
          PixelData = pixels,
        };
      }
      case 24: {
        var dataOffset = biSize;
        _RequireRows(dib, dataOffset, width, height, biBitCount);
        var srcStride = ((width * 3 + 3) / 4) * 4;
        var dstStride = width * 3;
        var pixels = new byte[dstStride * height];
        for (var y = 0; y < height; ++y)
          dib.AsSpan(dataOffset + (height - 1 - y) * srcStride, dstStride).CopyTo(pixels.AsSpan(y * dstStride));

        return new RawImage {
          Width = width,
          Height = height,
          Format = PixelFormat.Bgr24,
          PixelData = pixels,
        };
      }
      case 8: {
        var paletteCount = 256;
        _RequireRows(dib, biSize + (long)paletteCount * paletteEntrySize, width, height, biBitCount);
        var paletteOffset = biSize;
        var palette = _ReadPalette(dib, paletteOffset, paletteCount, paletteEntrySize);

        var dataOffset = biSize + paletteCount * paletteEntrySize;
        var srcStride = ((width + 3) / 4) * 4;
        var pixels = new byte[width * height];
        for (var y = 0; y < height; ++y)
          dib.AsSpan(dataOffset + (height - 1 - y) * srcStride, width).CopyTo(pixels.AsSpan(y * width));

        return new RawImage {
          Width = width,
          Height = height,
          Format = PixelFormat.Indexed8,
          PixelData = pixels,
          Palette = palette,
          PaletteCount = paletteCount,
        };
      }
      case 4: {
        var paletteCount = biClrUsed > 0 ? biClrUsed : 16;
        _RequireRows(dib, biSize + (long)paletteCount * paletteEntrySize, width, height, biBitCount);
        var paletteOffset = biSize;
        var palette = _ReadPalette(dib, paletteOffset, paletteCount, paletteEntrySize);

        var dataOffset = biSize + paletteCount * paletteEntrySize;
        var srcStride = ((width * 4 + 31) / 32) * 4;
        var dstStride = (width + 1) / 2;
        var packed = new byte[dstStride * height];
        for (var y = 0; y < height; ++y)
          dib.AsSpan(dataOffset + (height - 1 - y) * srcStride, dstStride).CopyTo(packed.AsSpan(y * dstStride));

        return new RawImage {
          Width = width,
          Height = height,
          Format = PixelFormat.Indexed4,
          PixelData = PackedRows.DropRowPadding(packed, width, height, 4),
          Palette = palette,
          PaletteCount = paletteCount,
        };
      }
      case 1: {
        // The oldest icons and nearly every classic cursor are two colours, which was refused here
        // outright — so a plain black-and-white arrow could not be opened at all.
        // Rows cut off at the end stay blank, so only a size far beyond the entry is refused.
        var paletteCount = biClrUsed > 0 ? biClrUsed : 2;
        _RequireRows(dib, biSize + (long)paletteCount * paletteEntrySize, width, height, biBitCount, dib.Length + 65536L);
        var palette = _ReadPalette(dib, biSize, paletteCount, paletteEntrySize);

        var dataOffset = biSize + paletteCount * paletteEntrySize;
        var srcStride = (width + 31) / 32 * 4;
        var dstStride = (width + 7) / 8;
        var packed = new byte[dstStride * height];
        for (var y = 0; y < height; ++y) {
          var from = dataOffset + (height - 1 - y) * srcStride;
          if (from + dstStride <= dib.Length)
            dib.AsSpan(from, dstStride).CopyTo(packed.AsSpan(y * dstStride));
        }

        return new RawImage {
          Width = width,
          Height = height,
          Format = PixelFormat.Indexed1,
          PixelData = PackedRows.DropRowPadding(packed, width, height, 1),
          Palette = palette,
          PaletteCount = paletteCount,
        };
      }
      default:
        throw new NotSupportedException($"ICO BMP DIB with {biBitCount} bits per pixel is not supported.");
    }
  }
}
