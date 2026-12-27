using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Pes;

namespace FileFormat.MachineEmbroidery;

/// <summary>Draws a stitch list, the way the DST and PES renderers draw theirs.</summary>
/// <remarks>
/// Each sewing move is a one-pixel line on white from where the needle was to where it went, in the
/// current thread, and nothing else leaves a mark. A sequin drop is a needle penetration too and is
/// drawn like a stitch.
/// <para/>
/// The first stitch after a trim, a stop, a thread change or the start of the design marks only its
/// own point: the frame moved there with the thread cut, so no thread lies along the way. That is
/// pyembroidery's reading (its encoder's "trimmed" state, which every format it writes inherits),
/// and it is what the PES it converts a design to draws.
/// <para/>
/// A colour change moves to the next thread. A needle selection switches to the thread on that
/// needle: needle <c>n</c> carries the <c>n</c>-th thread the design names, so a design that comes
/// back to a needle comes back to its colour. Where a design names fewer threads than it uses, the
/// rest come from a fixed palette: the named Brother chart without its first entry, black, which
/// would read as an outline.
/// <para/>
/// The canvas is the extent of the stitch list together with the start point, the origin every
/// move is counted from.
/// </remarks>
internal static class EmbroideryRenderer {

  /// <summary>
  /// The largest canvas, in pixels, a stitch list may need before drawing it is refused rather than
  /// attempted. Sixteen times the area of a 400 mm square hoop at 0.1 mm per pixel.
  /// </summary>
  public const long MaximumCanvasPixels = 1L << 28;

  /// <summary>How many of <see cref="PesThreadChart.Colors"/> are real, named threads.</summary>
  public const int NamedThreadCount = 65;

  /// <summary>A position in whole units, rounded half to even as pyembroidery's writers round.</summary>
  public static int Unit(double value) => (int)Math.Round(value, MidpointRounding.ToEven);

  /// <summary>Whether the list sews anything at all.</summary>
  public static bool Sews(IReadOnlyList<EmbroideryStitch> stitches) {
    foreach (var stitch in stitches)
      if (stitch.Command is EmbroideryCommand.Stitch or EmbroideryCommand.SequinEject)
        return true;

    return false;
  }

  /// <summary>The frame the stitch list needs: its extent together with the start point.</summary>
  public static (int MinX, int MinY, int MaxX, int MaxY) Bounds(IReadOnlyList<EmbroideryStitch> stitches) {
    var minX = 0;
    var minY = 0;
    var maxX = 0;
    var maxY = 0;
    foreach (var stitch in stitches) {
      minX = Math.Min(minX, Unit(stitch.X));
      minY = Math.Min(minY, Unit(stitch.Y));
      maxX = Math.Max(maxX, Unit(stitch.X));
      maxY = Math.Max(maxY, Unit(stitch.Y));
    }

    return (minX, minY, maxX, maxY);
  }

  /// <summary>The colour of palette entry <paramref name="index"/> for a design that names no thread there.</summary>
  public static int FallbackColor(int index)
    => PesThreadChart.Colors[1 + (int)((uint)index % (NamedThreadCount - 1))];

  /// <summary>The colour thread <paramref name="index"/> is drawn in, packed 0xRRGGBB.</summary>
  public static int ThreadColor(IReadOnlyList<EmbroideryThread> threads, int index)
    => index < threads.Count ? threads[index].Color & 0xFFFFFF : FallbackColor(index);

  /// <summary>Draws <paramref name="stitches"/> in <paramref name="threads"/>.</summary>
  /// <param name="stitches">The needle path.</param>
  /// <param name="threads">The threads the design names, in the order it uses them.</param>
  /// <param name="formatName">The format's name, for the messages.</param>
  public static RawImage Render(IReadOnlyList<EmbroideryStitch> stitches, IReadOnlyList<EmbroideryThread> threads, string formatName) {
    ArgumentNullException.ThrowIfNull(stitches);
    ArgumentNullException.ThrowIfNull(threads);
    if (!Sews(stitches))
      throw new ArgumentException($"{formatName} design carries no stitches.", nameof(stitches));

    var (minX, minY, maxX, maxY) = Bounds(stitches);
    var width = (long)maxX - minX + 1;
    var height = (long)maxY - minY + 1;
    if (width * height > MaximumCanvasPixels)
      throw new ArgumentException($"{formatName} design needs a {width}x{height} canvas, more than the {MaximumCanvasPixels} pixels this reader draws.", nameof(stitches));

    var w = (int)width;
    var h = (int)height;
    var pixels = new byte[checked(w * h * 3)];
    pixels.AsSpan().Fill(0xFF);

    var thread = 0;
    var color = ThreadColor(threads, thread);
    var x = 0;
    var y = 0;
    var cut = true;

    foreach (var stitch in stitches) {
      var sx = Unit(stitch.X);
      var sy = Unit(stitch.Y);
      switch (stitch.Command) {
        case EmbroideryCommand.Stitch or EmbroideryCommand.SequinEject:
          if (cut)
            _Line(pixels, w, h, sx - minX, sy - minY, sx - minX, sy - minY, color);
          else
            _Line(pixels, w, h, x - minX, y - minY, sx - minX, sy - minY, color);
          cut = false;
          break;
        case EmbroideryCommand.Trim or EmbroideryCommand.Stop or EmbroideryCommand.End:
          cut = true;
          break;
        case EmbroideryCommand.ColorChange:
          color = ThreadColor(threads, ++thread);
          cut = true;
          break;
        case EmbroideryCommand.NeedleSet:
          if (stitch.Needle > 0) {
            thread = stitch.Needle - 1;
            color = ThreadColor(threads, thread);
          }
          cut = true;
          break;
      }

      x = sx;
      y = sy;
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
