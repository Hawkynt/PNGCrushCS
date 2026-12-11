using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Pes;

namespace FileFormat.Dst;

/// <summary>Turns a raster into a simple, deterministic DST stitch plan.</summary>
/// <remarks>
/// The same rule the PES writer digitizes by: transparent pixels are skipped, partly transparent
/// ones are composited onto the white cloth the renderer assumes, each same-colour horizontal run
/// becomes one sewn segment reached by a jump, and the runs of one thread are gathered into one
/// colour block, blocks in the order their colour first appears.
/// <para/>
/// What differs is where the colours go. A DST names its threads, if at all, in <c>TC:</c> lines of
/// the 512-byte header, and that has room for <see cref="MaximumThreads"/> of them. A picture with
/// no more opaque colours than that keeps them exactly, which makes the round trip lossless for it.
/// One with more is mapped to the nearest of the 65 named Brother chart threads, as PES is, and if
/// that still leaves too many, the least-used thread is folded into its nearest remaining neighbour
/// until the rest fit.
/// </remarks>
internal static class DstRasterDigitizer {

  /// <summary>How many of <see cref="PesThreadChart.Colors"/> are real, named threads.</summary>
  public const int NamedThreadCount = 65;

  /// <summary>The label the digitizer gives a design, pyembroidery's default name.</summary>
  public const string Label = "Untitled";

  /// <summary>How many <c>TC:</c> lines fit beside the standard fields under <see cref="Label"/>.</summary>
  public static int MaximumThreads { get; } = DstWriter.ThreadCapacity(Label);

  /// <summary>The largest canvas side: the header states extents in five digits.</summary>
  public const int MaximumDimension = 100_000;

  public static DstFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);

    if (image.Width <= 0 || image.Height <= 0 || !image.HasEnoughPixelData)
      throw new ArgumentException("DST requires a non-empty image with a complete pixel buffer.", nameof(image));
    if (image.Width > MaximumDimension || image.Height > MaximumDimension)
      throw new ArgumentOutOfRangeException(nameof(image), $"DST dimensions may not exceed {MaximumDimension}x{MaximumDimension}: the header states extents in five digits.");

    var colors = _Composite(image);
    var (threadOfPixel, threadColors) = _ChooseThreads(colors);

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
      throw new ArgumentException("DST cannot represent a fully transparent image because it contains no stitches.", nameof(image));

    // A DST has no canvas field: its frame is the start point plus whatever the needle reaches.
    // The design starts at the top-left corner, so a jump to the bottom-right one after the last
    // stitch carries the picture's size when its last rows or columns are transparent.
    var stitches = new List<DstStitch> { new(0, 0, DstCommand.Jump) };
    var threads = new DstThread[order.Count];
    for (var block = 0; block < order.Count; ++block) {
      var thread = order[block];
      threads[block] = new DstThread(threadColors[thread]);

      if (block != 0) {
        var at = stitches[^1];
        stitches.Add(at with { Command = DstCommand.ColorChange });
      }

      // Reposition without sewing, then sew the run. A one-pixel run becomes a zero-length stitch:
      // the renderer and a machine both mark it.
      foreach (var (start, end, y) in perThread[thread]!) {
        stitches.Add(new(start, y, DstCommand.Jump));
        stitches.Add(new(end, y, DstCommand.Stitch));
      }
    }

    stitches.Add(new(width - 1, height - 1, DstCommand.Jump));
    stitches.Add(new(width - 1, height - 1, DstCommand.End));

    return new DstFile {
      Label = Label,
      Stitches = stitches,
      Threads = threads,
    };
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
  private static (int[] ThreadOfPixel, int[] ThreadColors) _ChooseThreads(int[] colors) {
    var threadOfPixel = new int[colors.Length];
    Dictionary<int, int>? exact = new();
    foreach (var color in colors) {
      if (color < 0 || exact.ContainsKey(color))
        continue;

      if (exact.Count == MaximumThreads) {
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

    // Too many colours to name: the chart, then folding until the header has room.
    var usage = new long[NamedThreadCount];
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

    var mergedInto = new int[NamedThreadCount];
    for (var i = 0; i < mergedInto.Length; ++i)
      mergedInto[i] = i;

    var used = 0;
    foreach (var count in usage)
      if (count != 0)
        ++used;

    while (used > MaximumThreads) {
      var victim = -1;
      for (var i = 0; i < NamedThreadCount; ++i)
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

    var chartColors = new int[NamedThreadCount];
    Array.Copy(PesThreadChart.Colors, chartColors, NamedThreadCount);
    return (threadOfPixel, chartColors);
  }

  private static int _Nearest(int color, Func<int, bool> allowed) {
    var r = (color >> 16) & 0xFF;
    var g = (color >> 8) & 0xFF;
    var b = color & 0xFF;
    var bestIndex = -1;
    var bestDistance = int.MaxValue;

    for (var i = 0; i < NamedThreadCount; ++i) {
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
