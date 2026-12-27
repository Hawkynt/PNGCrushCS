using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Pes;

namespace FileFormat.MachineEmbroidery;

/// <summary>How a stitch list moves from one thread to the next.</summary>
internal enum EmbroideryThreadChange {

  /// <summary>A <see cref="EmbroideryCommand.ColorChange"/> between blocks.</summary>
  ColorChange,

  /// <summary>A <see cref="EmbroideryCommand.NeedleSet"/> in front of every block, block <c>n</c> on needle <c>n + 1</c>.</summary>
  NeedleSet,
}

/// <summary>Turns a raster into a simple, deterministic stitch plan.</summary>
/// <remarks>
/// The rule the PES and DST writers digitize by: transparent pixels are skipped, partly transparent
/// ones are composited onto the white cloth the renderer assumes, each same-colour horizontal run
/// becomes one sewn segment reached by a jump, and the runs of one thread are gathered into one
/// colour block, blocks in the order their colour first appears.
/// <para/>
/// A picture with no more opaque colours than the format has threads for keeps them exactly. One
/// with more is mapped to the nearest of the 65 named Brother chart threads, as PES is, and if that
/// still leaves too many, the least-used thread is folded into its nearest remaining neighbour until
/// the rest fit.
/// <para/>
/// The design starts at the top-left corner, which the renderer's frame always holds, and a jump to
/// the bottom-right one after the last stitch carries the picture's size when its last rows or
/// columns are transparent. Moves are absolute; splitting them into what one record can say is the
/// writer's business.
/// </remarks>
internal static class EmbroideryRasterDigitizer {

  public static (List<EmbroideryStitch> Stitches, EmbroideryThread[] Threads) FromRawImage(
    RawImage image, int maximumThreads, int maximumDimension, EmbroideryThreadChange threadChange, string formatName) {
    ArgumentNullException.ThrowIfNull(image);
    ArgumentOutOfRangeException.ThrowIfLessThan(maximumThreads, 1);

    if (image.Width <= 0 || image.Height <= 0 || !image.HasEnoughPixelData)
      throw new ArgumentException($"{formatName} requires a non-empty image with a complete pixel buffer.", nameof(image));
    if (image.Width > maximumDimension || image.Height > maximumDimension)
      throw new ArgumentOutOfRangeException(nameof(image), $"{formatName} dimensions may not exceed {maximumDimension}x{maximumDimension}.");

    var colors = _Composite(image);
    var (threadOfPixel, threadColors) = _ChooseThreads(colors, maximumThreads);

    var width = image.Width;
    var height = image.Height;
    var perThread = new List<(int Start, int End, int Y)>?[threadColors.Length];
    var order = new List<int>();

    for (var y = 0; y < height; ++y) {
      var row = y * width;
      for (var x = 0; x < width;) {
        var thread = threadOfPixel[row + x];
        if (thread < 0) {
          ++x;
          continue;
        }

        var start = x++;
        while (x < width && threadOfPixel[row + x] == thread)
          ++x;

        var runs = perThread[thread];
        if (runs is null) {
          runs = perThread[thread] = [];
          order.Add(thread);
        }

        runs.Add((start, x - 1, y));
      }
    }

    if (order.Count == 0)
      throw new ArgumentException($"{formatName} cannot represent a fully transparent image because it contains no stitches.", nameof(image));

    var stitches = new List<EmbroideryStitch>();
    var threads = new EmbroideryThread[order.Count];
    for (var block = 0; block < order.Count; ++block) {
      var thread = order[block];
      threads[block] = new EmbroideryThread(threadColors[thread]);

      var at = stitches.Count == 0 ? new EmbroideryStitch(0, 0, EmbroideryCommand.Jump) : stitches[^1];
      if (threadChange == EmbroideryThreadChange.NeedleSet)
        stitches.Add(new(at.X, at.Y, EmbroideryCommand.NeedleSet, block + 1));
      else if (block != 0)
        stitches.Add(at with { Command = EmbroideryCommand.ColorChange, Needle = 0 });

      // Reposition without sewing, then sew the run. A one-pixel run becomes a zero-length stitch:
      // the renderer and a machine both mark it. The first stitch after a thread change only puts
      // the needle down, so the block's first run starts with one where it starts.
      var first = true;
      foreach (var (start, end, y) in perThread[thread]!) {
        stitches.Add(new(start, y, EmbroideryCommand.Jump));
        if (first && end != start)
          stitches.Add(new(start, y, EmbroideryCommand.Stitch));
        stitches.Add(new(end, y, EmbroideryCommand.Stitch));
        first = false;
      }
    }

    stitches.Add(new(width - 1, height - 1, EmbroideryCommand.Jump));
    stitches.Add(new(width - 1, height - 1, EmbroideryCommand.End));
    return (stitches, threads);
  }

  /// <summary>Every pixel as 0xRRGGBB on white cloth, or -1 where it is fully transparent.</summary>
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

  /// <summary>Assigns each pixel a thread and says what colour each thread is.</summary>
  private static (int[] ThreadOfPixel, int[] ThreadColors) _ChooseThreads(int[] colors, int maximumThreads) {
    var threadOfPixel = new int[colors.Length];
    Dictionary<int, int>? exact = new();
    foreach (var color in colors) {
      if (color < 0 || exact.ContainsKey(color))
        continue;

      if (exact.Count == maximumThreads) {
        exact = null;
        break;
      }

      exact.Add(color, exact.Count);
    }

    if (exact != null) {
      var palette = new int[exact.Count];
      foreach (var (color, index) in exact)
        palette[index] = color;
      for (var i = 0; i < colors.Length; ++i)
        threadOfPixel[i] = colors[i] < 0 ? -1 : exact[colors[i]];

      return (threadOfPixel, palette);
    }

    // Too many colours to keep: the chart, then folding until they fit.
    var count = EmbroideryRenderer.NamedThreadCount;
    var usage = new long[count];
    var nearestCache = new Dictionary<int, int>();
    for (var i = 0; i < colors.Length; ++i) {
      if (colors[i] < 0) {
        threadOfPixel[i] = -1;
        continue;
      }

      if (!nearestCache.TryGetValue(colors[i], out var chart))
        nearestCache[colors[i]] = chart = _Nearest(colors[i], static _ => true);
      threadOfPixel[i] = chart;
      ++usage[chart];
    }

    var mergedInto = new int[count];
    for (var i = 0; i < mergedInto.Length; ++i)
      mergedInto[i] = i;

    var used = 0;
    foreach (var n in usage)
      if (n != 0)
        ++used;

    while (used > maximumThreads) {
      var victim = -1;
      for (var i = 0; i < count; ++i)
        if (usage[i] != 0 && (victim < 0 || usage[i] <= usage[victim]))
          victim = i;

      var keeper = _Nearest(PesThreadChart.Colors[victim], index => index != victim && usage[index] != 0);
      usage[keeper] += usage[victim];
      usage[victim] = 0;
      for (var i = 0; i < mergedInto.Length; ++i)
        if (mergedInto[i] == victim)
          mergedInto[i] = keeper;
      --used;
    }

    for (var i = 0; i < threadOfPixel.Length; ++i)
      if (threadOfPixel[i] >= 0)
        threadOfPixel[i] = mergedInto[threadOfPixel[i]];

    var chartColors = new int[count];
    Array.Copy(PesThreadChart.Colors, chartColors, count);
    return (threadOfPixel, chartColors);
  }

  private static int _Nearest(int color, Func<int, bool> allowed) {
    var r = (color >> 16) & 0xFF;
    var g = (color >> 8) & 0xFF;
    var b = color & 0xFF;
    var bestIndex = -1;
    var bestDistance = int.MaxValue;

    for (var i = 0; i < EmbroideryRenderer.NamedThreadCount; ++i) {
      if (!allowed(i))
        continue;

      var candidate = PesThreadChart.Colors[i];
      var dr = r - ((candidate >> 16) & 0xFF);
      var dg = g - ((candidate >> 8) & 0xFF);
      var db = b - (candidate & 0xFF);
      var distance = dr * dr + dg * dg + db * db;
      if (distance >= bestDistance)
        continue;

      bestDistance = distance;
      bestIndex = i;
    }

    return bestIndex;
  }
}
