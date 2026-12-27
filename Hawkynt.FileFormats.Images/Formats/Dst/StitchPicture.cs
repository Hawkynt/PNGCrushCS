using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Dst;

/// <summary>
/// What every embroidery format that holds its design in the DST stitch model shares: the frame a
/// stitch list is drawn on, drawing it, digitizing a picture into one, and the small steps a long
/// move is cut into for formats whose records reach only so far.
/// </summary>
/// <remarks>
/// The model is <see cref="DstStitch"/>, <see cref="DstCommand"/> and <see cref="DstThread"/>:
/// absolute positions with Y pointing down and pyembroidery's command numbers. The formats that use
/// this helper keep their own header fields and encode the list in their own record syntax; how the
/// list is drawn and where a picture's stitches go is the same for all of them, and the same as DST.
/// </remarks>
internal static class StitchPicture {

  /// <summary>
  /// The largest canvas, in pixels, a stitch list may need before drawing it is refused rather than
  /// attempted. The same bound DST draws under.
  /// </summary>
  public const long MaximumCanvasPixels = DstFile.MaximumCanvasPixels;

  /// <summary>The frame a list is drawn on: its extent together with the origin every format counts from.</summary>
  public static (int MinX, int MinY, int MaxX, int MaxY) Frame(IReadOnlyList<DstStitch> stitches) {
    var minX = 0;
    var minY = 0;
    var maxX = 0;
    var maxY = 0;
    foreach (var stitch in stitches) {
      minX = Math.Min(minX, stitch.X);
      minY = Math.Min(minY, stitch.Y);
      maxX = Math.Max(maxX, stitch.X);
      maxY = Math.Max(maxY, stitch.Y);
    }

    return (minX, minY, maxX, maxY);
  }

  /// <summary>The canvas size <see cref="Frame"/> needs.</summary>
  public static (long Width, long Height) Size(IReadOnlyList<DstStitch> stitches) {
    var (minX, minY, maxX, maxY) = Frame(stitches);
    return ((long)maxX - minX + 1, (long)maxY - minY + 1);
  }

  /// <summary>Throws when the list would need a canvas larger than <see cref="MaximumCanvasPixels"/>.</summary>
  public static void RequireDrawable(IReadOnlyList<DstStitch> stitches, string format) {
    var (width, height) = Size(stitches);
    if (width * height > MaximumCanvasPixels)
      throw new InvalidDataException($"{format} design needs a {width}x{height} canvas, more than the {MaximumCanvasPixels} pixels this reader draws.");
  }

  /// <summary>Draws a list the way DST and PES are drawn: one-pixel thread on white, jumps leave no mark.</summary>
  public static RawImage ToRawImage(IReadOnlyList<DstStitch> stitches, IReadOnlyList<DstThread> threads, string format) {
    ArgumentNullException.ThrowIfNull(stitches);
    ArgumentNullException.ThrowIfNull(threads);
    if (!DstRenderer.Sews(stitches))
      throw new ArgumentException($"{format} file carries no stitches.");

    var (minX, minY, maxX, maxY) = Frame(stitches);
    var width = (long)maxX - minX + 1;
    var height = (long)maxY - minY + 1;
    if (width * height > MaximumCanvasPixels)
      throw new ArgumentException($"{format} design needs a {width}x{height} canvas, more than the {MaximumCanvasPixels} pixels this reader draws.");

    return new RawImage {
      Width = (int)width,
      Height = (int)height,
      Format = PixelFormat.Rgb24,
      PixelData = DstRenderer.Render(stitches, threads, minX, minY, (int)width, (int)height),
    };
  }

  /// <summary>Header-only image information for a frame a format states in its header.</summary>
  public static ImageInfo? Info(long width, long height)
    => width <= 0 || height <= 0 || width * height > MaximumCanvasPixels
      ? null
      : new ImageInfo((int)width, (int)height, 24, "Rgb24", "None");

  /// <summary>Digitizes a picture exactly as the DST and PES writers do.</summary>
  /// <remarks>
  /// The design starts at the picture's top-left corner and ends with a jump to its bottom-right one,
  /// so drawing the result gives back a canvas the size of the picture. Each thread is the exact
  /// colour of its pixels where the picture has few enough colours; see <see cref="DstRasterDigitizer"/>.
  /// </remarks>
  public static (List<DstStitch> Stitches, List<DstThread> Threads) Digitize(RawImage image) {
    var design = DstRasterDigitizer.FromRawImage(image);
    return ([.. design.Stitches], [.. design.Threads]);
  }

  /// <summary>
  /// Digitizes a picture as <see cref="Digitize(RawImage)"/> does, with at most
  /// <paramref name="maximumThreads"/> threads.
  /// </summary>
  /// <remarks>
  /// A picture with no more opaque colours than that keeps them exactly. One with more is first
  /// mapped to the 65 named Brother threads where it has more than 256 colours, then its least-used
  /// colour is folded into its nearest remaining one until few enough are left, the rule the DST
  /// digitizer folds by.
  /// </remarks>
  public static (List<DstStitch> Stitches, List<DstThread> Threads) Digitize(RawImage image, int maximumThreads) {
    ArgumentNullException.ThrowIfNull(image);
    ArgumentOutOfRangeException.ThrowIfLessThan(maximumThreads, 1);
    if (image.Width <= 0 || image.Height <= 0 || !image.HasEnoughPixelData)
      return Digitize(image);

    var colors = _Composite(image);
    var usage = new Dictionary<int, long>();
    foreach (var color in colors)
      if (color >= 0)
        usage[color] = usage.GetValueOrDefault(color) + 1;

    if (usage.Count <= maximumThreads)
      return Digitize(image);

    var mapping = new Dictionary<int, int>();
    if (usage.Count > 256) {
      var chart = new int[DstRasterDigitizer.NamedThreadCount];
      Array.Copy(Pes.PesThreadChart.Colors, chart, chart.Length);
      var charted = new Dictionary<int, long>();
      foreach (var (color, count) in usage) {
        var to = chart[Nearest(color, chart)];
        mapping[color] = to;
        charted[to] = charted.GetValueOrDefault(to) + count;
      }

      usage = charted;
    } else {
      foreach (var color in usage.Keys)
        mapping[color] = color;
    }

    var redirect = new Dictionary<int, int>();
    var remaining = new List<int>(usage.Keys);
    remaining.Sort();
    while (remaining.Count > maximumThreads) {
      var victim = remaining[0];
      foreach (var color in remaining)
        if (usage[color] < usage[victim])
          victim = color;

      remaining.Remove(victim);
      var keeper = remaining[Nearest(victim, remaining)];
      usage[keeper] += usage[victim];
      redirect[victim] = keeper;
    }

    var rgba = new byte[colors.Length * 4];
    for (var i = 0; i < colors.Length; ++i) {
      if (colors[i] < 0)
        continue;

      var color = mapping[colors[i]];
      while (redirect.TryGetValue(color, out var next))
        color = next;
      rgba[i * 4] = (byte)(color >> 16);
      rgba[i * 4 + 1] = (byte)(color >> 8);
      rgba[i * 4 + 2] = (byte)color;
      rgba[i * 4 + 3] = byte.MaxValue;
    }

    return Digitize(new RawImage { Width = image.Width, Height = image.Height, Format = PixelFormat.Rgba32, PixelData = rgba });
  }

  /// <summary>Every pixel as 0xRRGGBB on white cloth, or -1 where it is fully transparent; the DST digitizer's rule.</summary>
  private static int[] _Composite(RawImage image) {
    var rgba = image.ToRgba32();
    var colors = new int[image.Width * image.Height];
    for (var i = 0; i < colors.Length; ++i) {
      var at = i * 4;
      var alpha = rgba[at + 3];
      if (alpha == 0) {
        colors[i] = -1;
        continue;
      }

      int r = rgba[at], g = rgba[at + 1], b = rgba[at + 2];
      if (alpha != byte.MaxValue) {
        var inverse = byte.MaxValue - alpha;
        r = (r * alpha + byte.MaxValue * inverse + 127) / byte.MaxValue;
        g = (g * alpha + byte.MaxValue * inverse + 127) / byte.MaxValue;
        b = (b * alpha + byte.MaxValue * inverse + 127) / byte.MaxValue;
      }

      colors[i] = (r << 16) | (g << 8) | b;
    }

    return colors;
  }

  /// <summary>The index of the entry of <paramref name="palette"/> nearest <paramref name="color"/> in RGB.</summary>
  /// <remarks>The first of equally near entries wins.</remarks>
  public static int Nearest(int color, IReadOnlyList<int> palette) {
    var r = (color >> 16) & 0xFF;
    var g = (color >> 8) & 0xFF;
    var b = color & 0xFF;
    var best = 0;
    var bestDistance = long.MaxValue;
    for (var i = 0; i < palette.Count; ++i) {
      var candidate = palette[i];
      long dr = r - ((candidate >> 16) & 0xFF);
      long dg = g - ((candidate >> 8) & 0xFF);
      long db = b - (candidate & 0xFF);
      var distance = dr * dr + dg * dg + db * db;
      if (distance >= bestDistance)
        continue;

      bestDistance = distance;
      best = i;
    }

    return best;
  }

  /// <summary>
  /// Cuts a move of (<paramref name="dx"/>, <paramref name="dy"/>) into the fewest steps of at most
  /// <paramref name="maximum"/> per axis, spread evenly along the line.
  /// </summary>
  /// <remarks>A zero move is one zero step, so a record is still written for it.</remarks>
  public static List<(int Dx, int Dy)> Steps(long dx, long dy, int maximum) {
    var count = Math.Max(1, (Math.Max(Math.Abs(dx), Math.Abs(dy)) + maximum - 1) / maximum);
    if (count > int.MaxValue / 4)
      throw new ArgumentException("A move is too long to encode.");

    var steps = new List<(int, int)>((int)count);
    long previousX = 0, previousY = 0;
    for (long i = 1; i <= count; ++i) {
      var x = dx * i / count;
      var y = dy * i / count;
      steps.Add(((int)(x - previousX), (int)(y - previousY)));
      previousX = x;
      previousY = y;
    }

    return steps;
  }
}
