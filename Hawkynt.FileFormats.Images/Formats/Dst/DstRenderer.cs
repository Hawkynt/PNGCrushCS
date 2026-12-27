using System;
using System.Collections.Generic;
using FileFormat.Pes;

namespace FileFormat.Dst;

/// <summary>Draws a DST's needle path.</summary>
/// <remarks>
/// Drawn the way the PES renderer draws: each sewing move is a one-pixel line on white from where
/// the needle was to where it went, in the current thread, and nothing else leaves a mark. A sequin
/// drop is a needle penetration too and is drawn like a stitch. Each colour change moves to the
/// next thread: the one the extended header names where it names one, and otherwise the next entry
/// of a fixed palette, since a plain DST says nothing about colour.
/// </remarks>
internal static class DstRenderer {

  /// <summary>Whether the list sews anything at all.</summary>
  public static bool Sews(IReadOnlyList<DstStitch> stitches) {
    foreach (var stitch in stitches)
      if (stitch.Command is DstCommand.Stitch or DstCommand.SequinEject)
        return true;

    return false;
  }

  public static bool Sews(DstFile file) => Sews(file.Stitches);

  /// <summary>The colour thread <paramref name="index"/> is drawn in, packed 0xRRGGBB.</summary>
  public static int ThreadColor(DstFile file, int index) => ThreadColor(file.Threads, index);

  /// <summary>The colour thread <paramref name="index"/> of <paramref name="threads"/> is drawn in, packed 0xRRGGBB.</summary>
  public static int ThreadColor(IReadOnlyList<DstThread> threads, int index)
    => index < threads.Count
      ? threads[index].Color & 0xFFFFFF
      // The named Brother chart without its first entry, black, which would read as an outline.
      : PesThreadChart.Colors[1 + index % (DstRasterDigitizer.NamedThreadCount - 1)];

  public static byte[] Render(DstFile file)
    => Render(file.Stitches, file.Threads, file.MinX, file.MinY, file.Width, file.Height);

  /// <summary>Draws any stitch list in this model on a canvas whose top-left is (<paramref name="minX"/>, <paramref name="minY"/>).</summary>
  /// <remarks>
  /// A stop and a needle change move to the next thread just as a colour change does: each is where
  /// the operator or the machine puts on the next thread of the list.
  /// </remarks>
  public static byte[] Render(IReadOnlyList<DstStitch> stitches, IReadOnlyList<DstThread> threads, int minX, int minY, int width, int height) {
    var pixels = new byte[checked(width * height * 3)];
    pixels.AsSpan().Fill(0xFF);

    var thread = 0;
    var color = ThreadColor(threads, thread);
    var x = 0;
    var y = 0;

    foreach (var stitch in stitches) {
      switch (stitch.Command) {
        case DstCommand.Stitch or DstCommand.SequinEject:
          _Line(pixels, width, height, x - minX, y - minY, stitch.X - minX, stitch.Y - minY, color);
          break;
        case DstCommand.ColorChange or DstCommand.Stop or DstCommand.NeedleSet:
          color = ThreadColor(threads, ++thread);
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
