using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Xwd;

/// <summary>In-memory representation of an XWD (X Window Dump) image.</summary>
[VerifiedBy(ConformanceOracle.ImageMagick, ConformanceOracle.XnView, ConformanceOracle.FFmpeg)]
public readonly record struct XwdFile : IImageFormatReader<XwdFile>, IImageToRawImage<XwdFile>, IImageFromRawImage<XwdFile>, IImageFormatWriter<XwdFile> {

  static string IImageFormatMetadata<XwdFile>.PrimaryExtension => ".xwd";
  /// <summary>Also <c>.x11</c>, which is the same window dump under the system's name.</summary>
  static string[] IImageFormatMetadata<XwdFile>.FileExtensions => [".xwd", ".x11"];
  static XwdFile IImageFormatReader<XwdFile>.FromSpan(ReadOnlySpan<byte> data) => XwdReader.FromSpan(data);
  static byte[] IImageFormatWriter<XwdFile>.ToBytes(XwdFile file) => XwdWriter.ToBytes(file);
  public int Width { get; init; }
  public int Height { get; init; }
  public int BitsPerPixel { get; init; }
  public int BytesPerLine { get; init; }
  public XwdPixmapFormat PixmapFormat { get; init; }
  public int PixmapDepth { get; init; }
  public XwdVisualClass VisualClass { get; init; }
  public uint ByteOrder { get; init; }
  public uint BitmapUnit { get; init; }
  public uint BitmapBitOrder { get; init; }
  public uint BitmapPad { get; init; }
  public uint XOffset { get; init; }
  public uint BitsPerRgb { get; init; }
  public uint ColormapEntries { get; init; }
  public uint RedMask { get; init; }
  public uint GreenMask { get; init; }
  public uint BlueMask { get; init; }
  public int WindowX { get; init; }
  public int WindowY { get; init; }
  public uint WindowBorderWidth { get; init; }
  public string WindowName { get; init; }
  public byte[] PixelData { get; init; }

  /// <summary>Raw colormap data: 12 bytes per entry (pixel u32 BE, red u16 BE, green u16 BE, blue u16 BE, flags u8, padding u8).</summary>
  public byte[]? Colormap { get; init; }

  public static RawImage ToRawImage(XwdFile file) {

    var width = file.Width;
    var height = file.Height;
    var bytesPerLine = file.BytesPerLine;

    switch (file.BitsPerPixel) {
      case 32: {
        var rowBytes = (long)width * 4;
        var pixels = _StripRowPadding(file.PixelData, bytesPerLine, rowBytes, height);
        return new() {
          Width = width,
          Height = height,
          Format = PixelFormat.Bgra32,
          PixelData = pixels,
        };
      }
      case 24: {
        var rowBytes = (long)width * 3;
        var pixels = _StripRowPadding(file.PixelData, bytesPerLine, rowBytes, height);
        return new() {
          Width = width,
          Height = height,
          Format = PixelFormat.Rgb24,
          PixelData = pixels,
        };
      }
      case 8 when file.Colormap != null: {
        var rowBytes = width;
        var pixels = _StripRowPadding(file.PixelData, bytesPerLine, rowBytes, height);
        var palette = _ExtractPalette(file.Colormap);
        return new() {
          Width = width,
          Height = height,
          Format = PixelFormat.Indexed8,
          PixelData = pixels,
          Palette = palette,
          PaletteCount = palette.Length / 3,
        };
      }
      default:
        throw new NotSupportedException($"XWD with {file.BitsPerPixel} bits per pixel is not supported.");
    }
  }

  /// <summary>Builds a window dump, stating where in each pixel the colours are.</summary>
  /// <remarks>
  /// The masks are the point of the format: it dumps whatever the display happened to hold, so a
  /// reader learns the channel order from them rather than from a name. Leaving them zero — which is
  /// what this used to do — describes a picture whose colours are nowhere, and a reader that checks
  /// them refuses the file. The other fields the X server records about the display have to be
  /// stated for the same reason.
  /// </remarks>
  public static XwdFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    image = image.EnsureFormat(PixelFormat.Rgb24);

    return new() {
      Width = image.Width,
      Height = image.Height,
      BitsPerPixel = 24,
      BytesPerLine = image.Width * 3,
      PixmapFormat = XwdPixmapFormat.ZPixmap,
      PixmapDepth = 24,
      VisualClass = XwdVisualClass.TrueColor,
      BitsPerRgb = 8,

      // Bytes in the order they are read, which is what puts red in the top eight bits of a pixel.
      ByteOrder = 1,
      BitmapBitOrder = 1,
      BitmapUnit = 8,
      BitmapPad = 8,
      RedMask = 0xFF0000,
      GreenMask = 0x00FF00,
      BlueMask = 0x0000FF,

      PixelData = image.PixelData[..],
    };
  }

  private static byte[] _StripRowPadding(byte[] data, int srcStride, long rowBytes, int height) {
    // Held against the row first: a row has no more pixels than bytes for them, whatever width the header states.
    if (rowBytes > srcStride)
      throw new InvalidDataException($"The rows of the XWD file have {srcStride} bytes, and their pixels need {rowBytes}.");

    var dstStride = (int)rowBytes;
    if (srcStride == dstStride)
      return data[..];

    var result = new byte[dstStride * height];
    for (var y = 0; y < height; ++y)
      data.AsSpan(y * srcStride, dstStride).CopyTo(result.AsSpan(y * dstStride));
    return result;
  }

  /// <summary>Extracts an RGB palette from XWD colormap data (12 bytes per entry: u32 pixel, u16 red, u16 green, u16 blue, u8 flags, u8 pad).</summary>
  private static byte[] _ExtractPalette(byte[] colormap) {
    var entryCount = colormap.Length / 12;
    var palette = new byte[entryCount * 3];
    for (var i = 0; i < entryCount; ++i) {
      var offset = i * 12;
      palette[i * 3]     = colormap[offset + 4]; // high byte of red u16 BE
      palette[i * 3 + 1] = colormap[offset + 6]; // high byte of green u16 BE
      palette[i * 3 + 2] = colormap[offset + 8]; // high byte of blue u16 BE
    }
    return palette;
  }
}
