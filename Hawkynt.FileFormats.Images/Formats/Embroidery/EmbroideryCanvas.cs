using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Pes;

namespace FileFormat.Embroidery;

/// <summary>Draws a stitch list the way every embroidery reader of this package does.</summary>
/// <remarks>
/// The picture a stitch list makes is a rendering rather than something the file states. The rule
/// here is the one the DST and PES readers use and the pyembroidery oracle renderer of the tests
/// repeats: each sewing move (a stitch or a sequin drop) is a one-pixel Bresenham line on white from
/// where the needle was to where it went, in the current thread; nothing else leaves a mark. A
/// colour change moves to the next thread; a stop does not. A needle selection switches to the
/// thread on that needle: needle <c>n</c> carries the <c>n</c>-th thread. A thread the file does not
/// name is drawn from <see cref="FallbackColors"/>. <see cref="EmbroideryRendering"/> varies the
/// rule where a format's oracle draws otherwise.
/// <para/>
/// The frame is the start point (0, 0) together with every position of the list, each rounded to
/// the nearest unit with ties to even as Python's <c>round</c> does.
/// </remarks>
public static class EmbroideryCanvas {

  /// <summary>
  /// The largest canvas, in pixels, a stitch list may need before drawing it is refused rather
  /// than attempted. Sixteen times the area of a 400 mm square hoop at 0.1 mm per pixel.
  /// </summary>
  public const long MaximumCanvasPixels = 1L << 28;

  /// <summary>Colours for threads a file does not name, the pyembroidery oracle renderer's eight.</summary>
  public static IReadOnlyList<int> FallbackColors { get; } = [
    0x0E1F7C, 0x0A55A3, 0x308777, 0x4B6BAF, 0xED171F, 0xD15C00, 0x913697, 0xE49ACB,
  ];

  /// <summary>
  /// The named Brother chart without its first entry, black, which would read as an outline: the
  /// fallback the DST renderer and the pyembroidery-encoder rule use.
  /// </summary>
  public static IReadOnlyList<int> BrotherFallbackColors { get; } = PesThreadChart.Colors[1..BrotherNamedThreadCount];

  /// <summary>How many of <see cref="PesThreadChart.Colors"/> are real, named threads.</summary>
  public const int BrotherNamedThreadCount = 65;

  /// <summary>A position rounded to the pixel it is drawn on.</summary>
  public static int Round(double value) => checked((int)Math.Round(value, MidpointRounding.ToEven));

  /// <summary>Whether the list sews anything at all.</summary>
  public static bool Sews(IReadOnlyList<EmbroideryStitch> stitches) {
    foreach (var stitch in stitches)
      if (stitch.Command is EmbroideryCommand.Stitch or EmbroideryCommand.SequinEject)
        return true;

    return false;
  }

  /// <summary>The frame, inclusive, in rounded units: the start point and every position.</summary>
  public static (int MinX, int MinY, int MaxX, int MaxY) Frame(IReadOnlyList<EmbroideryStitch> stitches) {
    int minX = 0, minY = 0, maxX = 0, maxY = 0;
    foreach (var stitch in stitches) {
      var x = Round(stitch.X);
      var y = Round(stitch.Y);
      minX = Math.Min(minX, x);
      minY = Math.Min(minY, y);
      maxX = Math.Max(maxX, x);
      maxY = Math.Max(maxY, y);
    }

    return (minX, minY, maxX, maxY);
  }

  /// <summary>The canvas size <see cref="Render"/> draws on.</summary>
  public static (int Width, int Height) Size(IReadOnlyList<EmbroideryStitch> stitches) {
    var (minX, minY, maxX, maxY) = Frame(stitches);
    return (checked(maxX - minX + 1), checked(maxY - minY + 1));
  }

  /// <summary>The colour thread <paramref name="index"/> is drawn in, packed 0xRRGGBB.</summary>
  /// <remarks>A missing or null thread (JEF's chart entry 0) is drawn from <see cref="FallbackColors"/>.</remarks>
  public static int ThreadColor(IReadOnlyList<EmbroideryThread?> threads, int index)
    => ThreadColor(threads, index, FallbackColors);

  /// <summary>The colour thread <paramref name="index"/> is drawn in, from <paramref name="fallback"/> where the file names none.</summary>
  public static int ThreadColor(IReadOnlyList<EmbroideryThread?> threads, int index, IReadOnlyList<int> fallback)
    => (uint)index < (uint)threads.Count && threads[index] is { } thread
      ? thread.Color & 0xFFFFFF
      : fallback[(int)((uint)index % (uint)fallback.Count)];

  /// <summary>Draws the list as an RGB24 picture.</summary>
  /// <param name="stitches">The needle path.</param>
  /// <param name="threads">The threads of the colour blocks, in order.</param>
  /// <param name="formatName">The format's name, for messages.</param>
  /// <param name="rendering">How the rule varies for this format; <see cref="EmbroideryRendering.Default"/> when omitted.</param>
  public static RawImage Render(IReadOnlyList<EmbroideryStitch> stitches, IReadOnlyList<EmbroideryThread?> threads, string formatName, EmbroideryRendering? rendering = null) {
    ArgumentNullException.ThrowIfNull(stitches);
    ArgumentNullException.ThrowIfNull(threads);
    rendering ??= EmbroideryRendering.Default;
    var fallback = rendering.FallbackColors;
    if (!Sews(stitches))
      throw new ArgumentException($"{formatName} file carries no stitches.", nameof(stitches));

    var (minX, minY, maxX, maxY) = Frame(stitches);
    var width = (long)maxX - minX + 1;
    var height = (long)maxY - minY + 1;
    if (width * height > MaximumCanvasPixels)
      throw new ArgumentException($"{formatName} design needs a {width}x{height} canvas, more than the {MaximumCanvasPixels} pixels this reader draws.", nameof(stitches));

    var w = (int)width;
    var h = (int)height;
    var pixels = new byte[checked(w * h * 3)];
    pixels.AsSpan().Fill(0xFF);

    var thread = 0;
    var color = ThreadColor(threads, thread, fallback);
    var x = 0;
    var y = 0;
    var cut = true;
    foreach (var stitch in stitches) {
      var nx = Round(stitch.X);
      var ny = Round(stitch.Y);
      switch (stitch.Command) {
        case EmbroideryCommand.Stitch or EmbroideryCommand.SequinEject:
          if (cut && rendering.CutAfterBreak)
            _Line(pixels, w, h, nx - minX, ny - minY, nx - minX, ny - minY, color);
          else
            _Line(pixels, w, h, x - minX, y - minY, nx - minX, ny - minY, color);
          cut = false;
          break;
        case EmbroideryCommand.Trim or EmbroideryCommand.End:
          cut = true;
          break;
        case EmbroideryCommand.Stop:
          if (rendering.StopChangesThread)
            color = ThreadColor(threads, ++thread, fallback);
          cut = true;
          break;
        case EmbroideryCommand.ColorChange:
          color = ThreadColor(threads, ++thread, fallback);
          cut = true;
          break;
        case EmbroideryCommand.NeedleSet:
          thread = stitch.Needle >= 1 ? stitch.Needle - 1 : thread + 1;
          color = ThreadColor(threads, thread, fallback);
          cut = true;
          break;
      }

      x = nx;
      y = ny;
    }

    return new RawImage { Width = w, Height = h, Format = PixelFormat.Rgb24, PixelData = pixels };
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
