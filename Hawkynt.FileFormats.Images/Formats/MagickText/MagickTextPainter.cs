using System;
using System.Buffers.Binary;
using FileFormat.Core;

namespace FileFormat.MagickText;

/// <summary>Turns the samples of a pixel enumeration into pixels in sRGB, and pixels into samples.</summary>
internal static class MagickTextPainter {

  public static RawImage Draw(MagickTextImage image) {
    var samples = image.Samples;
    var channels = image.Channels;
    var colors = image.ColorChannels;
    var drawn = image.DrawnChannels;
    var drawnColors = image.HasAlpha ? drawn - 1 : drawn;
    var pixels = new byte[checked(image.Width * image.Height * drawn * (image.IsDeep ? 2 : 1))];
    var isStored = MagickTextColors.IsSrgb(image.ColorSpace);
    var scale = 1.0 / image.Maximum;

    Span<double> color = stackalloc double[4];
    ReadOnlySpan<uint> last = default;
    var target = 0;
    for (var i = 0; i < samples.Length; i += channels) {
      // Neighbours are often alike, and some spaces take a while to convert.
      var source = samples.AsSpan(i, colors);
      if (last.IsEmpty || !source.SequenceEqual(last)) {
        for (var c = 0; c < colors; ++c)
          color[c] = source[c] * scale;
        if (!isStored)
          MagickTextColors.ToSrgb(image.ColorSpace, color);
        last = source;
      }

      for (var c = 0; c < drawnColors; ++c)
        _Put(pixels, ref target, color[c], image.IsDeep);
      if (image.HasAlpha)
        _Put(pixels, ref target, samples[i + colors] * scale, image.IsDeep);
    }

    return new() {
      Width = image.Width,
      Height = image.Height,
      Format = (drawn, image.IsDeep) switch {
        (1, false) => PixelFormat.Gray8,
        (1, true) => PixelFormat.Gray16,
        (2, false) => PixelFormat.GrayAlpha16,
        (2, true) => PixelFormat.GrayAlpha32,
        (3, false) => PixelFormat.Rgb24,
        (3, true) => PixelFormat.Rgb48,
        (_, false) => PixelFormat.Rgba32,
        (_, true) => PixelFormat.Rgba64,
      },
      PixelData = pixels,
    };
  }

  private static void _Put(byte[] pixels, ref int target, double value, bool isDeep) {
    // What is no number comes out as 0, as from ImageMagick.
    var limited = value > 0 ? Math.Min(value, 1) : 0;
    if (!isDeep) {
      pixels[target++] = (byte)(limited * byte.MaxValue + 0.5);
      return;
    }

    BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(target), (ushort)(limited * ushort.MaxValue + 0.5));
    target += 2;
  }

  public static MagickTextImage Make(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    image = image.EnsureFormat(_Nearest(image));
    var traits = RawPixelFormats.Get(image.Format);
    var isDeep = traits.ComponentBitDepth > 8;
    var hasAlpha = traits.Alpha == RawPixelAlphaKind.Channel;
    var channels = traits.BytesPerPixel / (isDeep ? 2 : 1);

    var samples = new uint[checked(image.Width * image.Height * channels)];
    for (var i = 0; i < samples.Length; ++i)
      samples[i] = isDeep ? BinaryPrimitives.ReadUInt16BigEndian(image.PixelData.AsSpan(2 * i)) : image.PixelData[i];

    return new() {
      Width = image.Width,
      Height = image.Height,
      Depth = isDeep ? 16 : 8,
      ColorSpace = channels <= 2 ? MagickTextColorSpace.Gray : MagickTextColorSpace.Srgb,
      HasAlpha = hasAlpha,
      Samples = samples,
    };
  }

  /// <summary>The layout that keeps what the picture has: grey, alpha and more than 8 bits.</summary>
  private static PixelFormat _Nearest(RawImage image) => image.Format switch {
    PixelFormat.Gray8 or PixelFormat.GrayAlpha16 or PixelFormat.Gray16 or PixelFormat.GrayAlpha32 => image.Format,
    PixelFormat.Gray10 or PixelFormat.GrayF16 or PixelFormat.GrayF32 => PixelFormat.Gray16,
    PixelFormat.GrayAlphaF16 or PixelFormat.GrayAlphaF32 => PixelFormat.GrayAlpha32,
    _ => (RawPixelFormats.Get(image.Format) is { IsIndexed: false, ComponentBitDepth: > 8 }, image.HasAlpha) switch {
      (false, false) => PixelFormat.Rgb24,
      (false, true) => PixelFormat.Rgba32,
      (true, false) => PixelFormat.Rgb48,
      (true, true) => PixelFormat.Rgba64,
    },
  };
}
