using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.EmbeddedPicture;
using FileFormat.Emf;
using FileFormat.Pdf;
using FileFormat.Svg;
using FileFormat.Tiff;
using FileFormat.WebP;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>Reads the pictures in a drawing and changes their colours the way a style asks for.</summary>
internal static class OdgPicture {

  /// <summary>The picture, or null where it is of a kind that is not read here.</summary>
  public static RawImage? Read(byte[] data) {
    try {
      if (EmbeddedPictureReader.IsRecognised(data))
        return EmbeddedPictureReader.Decode(data);
      if (data.Length >= 44 && data.AsSpan(40, 4).SequenceEqual(" EMF"u8))
        return EmfFile.ToRawImage(EmfReader.FromSpan(data));
      if (data.AsSpan().StartsWith("II*\0"u8) || data.AsSpan().StartsWith("MM\0*"u8))
        return TiffFile.ToRawImage(TiffReader.FromSpan(data));
      if (data.Length >= 12 && data.AsSpan().StartsWith("RIFF"u8) && data.AsSpan(8, 4).SequenceEqual("WEBP"u8))
        return WebPFile.ToRawImage(WebPReader.FromSpan(data));
      if (data.AsSpan().StartsWith("%PDF"u8)) {
        // Twice as fine as the page, so that small letters stay legible when the picture is enlarged.
        const double resolution = 192;
        var page = PdfFile.RenderPage(PdfReader.FromSpan(data), 0, new() { Resolution = resolution, UseSystemFonts = false }).Image;
        return new() { Width = page.Width, Height = page.Height, Format = page.Format, PixelData = page.PixelData, Palette = page.Palette, PaletteCount = page.PaletteCount, Metadata = new() { DpiX = resolution, DpiY = resolution } };
      }

      if (data.AsSpan(0, Math.Min(data.Length, 4096)).IndexOf("<svg"u8) >= 0)
        return SvgFile.ToRawImage(SvgReader.FromSpan(data));
    } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException or ArgumentException or OverflowException or IndexOutOfRangeException) {
      // A broken picture leaves its place empty, like one of an unknown kind.
    }

    return null;
  }

  /// <summary>The size a picture has by itself, in hundredths of a millimetre.</summary>
  public static (double Width, double Height) SizeOf(RawImage picture) => (
    picture.Width * (picture.Metadata?.DpiX is > 1 and var across ? OdgUnits.PerInch / across : OdgUnits.PerPixel),
    picture.Height * (picture.Metadata?.DpiY is > 1 and var down ? OdgUnits.PerInch / down : OdgUnits.PerPixel)
  );

  /// <summary>Whether a style leaves the colours of a picture as they are.</summary>
  public static bool KeepsColours(OdgStyle style) => _Mode(style) == null && _Changes(style) is (0, 0, 0, 0, 0, 1);

  private static string? _Mode(OdgStyle style) => style.Graphic.GetValueOrDefault("draw:color-mode") is { } mode and not "standard" ? mode : null;

  private static (double Red, double Green, double Blue, double Luminance, double Contrast, double Gamma) _Changes(OdgStyle style) {
    return (Share("red"), Share("green"), Share("blue"), Share("luminance"), Share("contrast"), Gamma());

    double Share(string name) => Math.Clamp(OdgUnits.Percent(style.Graphic.GetValueOrDefault("draw:" + name), 0), -1, 1);
    double Gamma() => style.Graphic.GetValueOrDefault("draw:gamma") is { } value ? Math.Clamp(OdgUnits.Percent(value) ?? OdgUnits.Number(value) ?? 1, 0.01, 10) : 1;
  }

  /// <summary>The picture in <see cref="PixelFormat.Rgba32"/> with the colours the style asks for.</summary>
  public static RawImage Adjusted(RawImage picture, OdgStyle style) {
    var source = picture.Format == PixelFormat.Rgba32 ? picture : PixelConverter.Convert(picture, PixelFormat.Rgba32);
    if (KeepsColours(style))
      return source;

    var mode = _Mode(style);
    var (red, green, blue, luminance, contrast, gamma) = _Changes(style);
    if (mode == "watermark")
      (luminance, contrast, mode) = (Math.Clamp(luminance + 0.5, -1, 1), Math.Clamp(contrast - 0.7, -1, 1), null);

    // The slope turns about the middle grey.
    var slope = contrast >= 0 ? 128 / (128 - contrast * 127) : (128 + contrast * 127) / 128;
    var offset = luminance + (128 - slope * 128) / 255;
    var tables = new[] { Table(red), Table(green), Table(blue) };
    var pixels = source.PixelData[..];
    for (var i = 0; i + 3 < pixels.Length; i += 4) {
      if (mode is "greyscale" or "mono") {
        var grey = (byte)((pixels[i] * 77 + pixels[i + 1] * 151 + pixels[i + 2] * 28) >> 8);
        pixels[i] = pixels[i + 1] = pixels[i + 2] = mode == "greyscale" ? grey : grey >= 128 ? (byte)255 : (byte)0;
      }

      for (var channel = 0; channel < 3; ++channel)
        pixels[i + channel] = tables[channel][pixels[i + channel]];
    }

    return new() { Width = source.Width, Height = source.Height, Format = PixelFormat.Rgba32, PixelData = pixels };

    byte[] Table(double share) {
      var table = new byte[256];
      for (var i = 0; i < 256; ++i)
        table[i] = (byte)Math.Round(255 * Math.Clamp(Math.Pow(Math.Clamp(i / 255.0 * slope + offset + share, 0, 1), 1 / gamma), 0, 1));
      return table;
    }
  }
}
