using System;
using FileFormat.Core;
using FileFormat.Dst;
using FileFormat.Pes;

namespace FileFormat.Embroidery;

/// <summary>Draws a needle path the way the DST and PES renderers do.</summary>
/// <remarks>
/// Each sewing move is a one-pixel line on white from where the needle was to where it went, in
/// the current thread, and nothing else leaves a mark. A colour change or a stop moves on to the
/// next thread, as pyembroidery's own colour blocks do. A needle change selects the thread of that
/// needle: the file's own thread list where it names one, otherwise a fixed palette.
/// </remarks>
internal static class EmbroideryRenderer {

  /// <summary>The colour thread <paramref name="index"/> is drawn in, packed 0xRRGGBB.</summary>
  public static int ThreadColor(EmbroideryPattern pattern, int index)
    => (uint)index < (uint)pattern.Threads.Count
      ? pattern.Threads[index].Color & 0xFFFFFF
      // The named Brother chart without its first entry, black, which would read as an outline.
      : PesThreadChart.Colors[1 + Math.Abs(index) % (DstRasterDigitizer.NamedThreadCount - 1)];

  /// <summary>Draws <paramref name="pattern"/>, refusing one with nothing sewn or too large a canvas.</summary>
  public static RawImage ToRawImage(EmbroideryPattern pattern, string formatName) {
    ArgumentNullException.ThrowIfNull(pattern);
    if (!pattern.Sews)
      throw new ArgumentException($"{formatName} file carries no stitches.", nameof(pattern));

    var width = pattern.Width;
    var height = pattern.Height;
    if ((long)width * height > EmbroideryPattern.MaximumCanvasPixels)
      throw new ArgumentException(
        $"{formatName} design needs a {width}x{height} canvas, more than the {EmbroideryPattern.MaximumCanvasPixels} pixels this reader draws.",
        nameof(pattern));

    return new RawImage {
      Width = width,
      Height = height,
      Format = PixelFormat.Rgb24,
      PixelData = Render(pattern),
    };
  }

  public static byte[] Render(EmbroideryPattern pattern) {
    var width = pattern.Width;
    var height = pattern.Height;
    var minX = pattern.MinX;
    var minY = pattern.MinY;
    var pixels = new byte[checked(width * height * 3)];
    pixels.AsSpan().Fill(0xFF);

    var thread = 0;
    var color = ThreadColor(pattern, thread);
    var x = 0;
    var y = 0;

    foreach (var stitch in pattern.Stitches) {
      switch (stitch.Command) {
        case EmbroideryCommand.Stitch or EmbroideryCommand.SequinEject:
          _Line(pixels, width, height, x - minX, y - minY, stitch.X - minX, stitch.Y - minY, color);
          break;
        case EmbroideryCommand.ColorChange or EmbroideryCommand.Stop:
          color = ThreadColor(pattern, ++thread);
          break;
        case EmbroideryCommand.NeedleSet:
          thread = stitch.Needle >= 1 ? stitch.Needle - 1 : thread + 1;
          color = ThreadColor(pattern, thread);
          break;
      }

      x = stitch.X;
      y = stitch.Y;
    }

    return pixels;
  }

  private static void _Line(byte[] pixels, int width, int height, int x0, int y0, int x1, int y1, int color) {
    var r = (byte)(color >> 16);
    var g = (byte)(color >> 8);
    var b = (byte)color;
    var dx = Math.Abs(x1 - x0);
    var dy = -Math.Abs(y1 - y0);
    var stepX = x0 < x1 ? 1 : -1;
    var stepY = y0 < y1 ? 1 : -1;
    var error = dx + dy;

    while (true) {
      if ((uint)x0 < (uint)width && (uint)y0 < (uint)height) {
        var at = (y0 * width + x0) * 3;
        pixels[at] = r;
        pixels[at + 1] = g;
        pixels[at + 2] = b;
      }

      if (x0 == x1 && y0 == y1)
        break;

      var doubled = error * 2;
      if (doubled >= dy) {
        error += dy;
        x0 += stepX;
      }

      if (doubled > dx)
        continue;

      error += dx;
      y0 += stepY;
    }
  }
}
