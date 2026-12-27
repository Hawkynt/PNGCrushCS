using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Dst;

namespace FileFormat.Embroidery;

/// <summary>How a stitch list moves from one thread to the next.</summary>
internal enum EmbroideryThreadChange {

  /// <summary>A <see cref="EmbroideryCommand.ColorChange"/> between blocks.</summary>
  ColorChange,

  /// <summary>A <see cref="EmbroideryCommand.NeedleSet"/> in front of every block, block <c>n</c> on needle <c>n + 1</c>.</summary>
  NeedleSet,
}

/// <summary>Turns a raster into the simple, deterministic stitch plan every embroidery writer here uses.</summary>
/// <remarks>
/// The PES writer's rule: transparent pixels are skipped, partly transparent ones are composited
/// onto the white cloth the renderer assumes, each same-colour horizontal run becomes one sewn
/// segment reached by a jump, and the runs of one thread are gathered into one colour block, blocks
/// in the order their colour first appears. One pixel is one unit (0.1 mm).
/// <para/>
/// Colours are kept exactly while there are no more of them than the format can name; otherwise
/// each is mapped to the nearest entry of a thread chart, and if that still leaves more threads than
/// the format holds, the least-used one is folded into its nearest remaining neighbour until the rest
/// fit.
/// </remarks>
internal static class EmbroideryDigitizer {

  /// <summary>One sewn segment: from (<paramref name="Start"/>, <paramref name="Y"/>) to (<paramref name="End"/>, <paramref name="Y"/>).</summary>
  internal readonly record struct Run(int Start, int End, int Y);

  /// <summary>One colour block of the plan.</summary>
  /// <param name="Color">The thread colour, 0xRRGGBB.</param>
  /// <param name="ChartIndex">The index into the chart the colour came from, or -1 when kept exactly.</param>
  /// <param name="Runs">The segments, top to bottom, left to right.</param>
  internal sealed record Block(int Color, int ChartIndex, IReadOnlyList<Run> Runs);

  /// <summary>What a picture becomes.</summary>
  internal sealed record Plan(int Width, int Height, IReadOnlyList<Block> Blocks) {

    /// <summary>The plan as a stitch list: a jump to the origin, the blocks, a jump to the far corner, the end.</summary>
    /// <remarks>
    /// The design starts at the top-left corner, so the closing jump to the bottom-right one carries
    /// the picture's size when its last rows or columns are transparent.
    /// </remarks>
    public List<EmbroideryStitch> ToStitches() {
      var stitches = new List<EmbroideryStitch> { new(0, 0, EmbroideryCommand.Jump) };
      for (var block = 0; block < this.Blocks.Count; ++block) {
        if (block != 0) {
          var at = stitches[^1];
          stitches.Add(at with { Command = EmbroideryCommand.ColorChange });
        }

        foreach (var (start, end, y) in this.Blocks[block].Runs) {
          stitches.Add(new(start, y, EmbroideryCommand.Jump));
          stitches.Add(new(end, y, EmbroideryCommand.Stitch));
        }
      }

      stitches.Add(new(this.Width - 1, this.Height - 1, EmbroideryCommand.Jump));
      stitches.Add(new(this.Width - 1, this.Height - 1, EmbroideryCommand.End));
      return stitches;
    }

    /// <summary>
    /// The plan as a stitch list for the pyembroidery-encoder drawing rule
    /// (<see cref="EmbroideryRendering.CutAfterBreak"/>): each block opens with its thread change, and
    /// its first run with a needle-down stitch where it starts, since the first stitch after a thread
    /// change only puts the needle down.
    /// </summary>
    public List<EmbroideryStitch> ToNeedlePath(EmbroideryThreadChange threadChange) {
      var stitches = new List<EmbroideryStitch>();
      for (var block = 0; block < this.Blocks.Count; ++block) {
        var at = stitches.Count == 0 ? new EmbroideryStitch(0, 0, EmbroideryCommand.Jump) : stitches[^1];
        if (threadChange == EmbroideryThreadChange.NeedleSet)
          stitches.Add(new(at.X, at.Y, EmbroideryCommand.NeedleSet, block + 1));
        else if (block != 0)
          stitches.Add(at with { Command = EmbroideryCommand.ColorChange, Needle = 0 });

        // A one-pixel run becomes a zero-length stitch: the renderer and a machine both mark it.
        var first = true;
        foreach (var (start, end, y) in this.Blocks[block].Runs) {
          stitches.Add(new(start, y, EmbroideryCommand.Jump));
          if (first && end != start)
            stitches.Add(new(start, y, EmbroideryCommand.Stitch));
          stitches.Add(new(end, y, EmbroideryCommand.Stitch));
          first = false;
        }
      }

      stitches.Add(new(this.Width - 1, this.Height - 1, EmbroideryCommand.Jump));
      stitches.Add(new(this.Width - 1, this.Height - 1, EmbroideryCommand.End));
      return stitches;
    }

    /// <summary>One thread per block, in block order.</summary>
    public EmbroideryThread[] Threads() {
      var threads = new EmbroideryThread[this.Blocks.Count];
      for (var i = 0; i < threads.Length; ++i)
        threads[i] = new(this.Blocks[i].Color);
      return threads;
    }
  }

  /// <summary>The 65 named Brother chart threads, the chart pictures with too many colours are mapped to by default.</summary>
  public static IReadOnlyList<int> BrotherChart { get; } = FileFormat.Pes.PesThreadChart.Colors[..EmbroideryCanvas.BrotherNamedThreadCount];

  /// <summary>
  /// Digitizes <paramref name="image"/> for a format drawn by the pyembroidery-encoder rule: colours
  /// exact up to <paramref name="maximumThreads"/>, otherwise the Brother chart, then folded.
  /// </summary>
  public static (List<EmbroideryStitch> Stitches, EmbroideryThread[] Threads) ToNeedlePath(
    RawImage image, int maximumThreads, int maximumDimension, EmbroideryThreadChange threadChange, string formatName) {
    ArgumentNullException.ThrowIfNull(image);
    ArgumentOutOfRangeException.ThrowIfLessThan(maximumThreads, 1);
    var plan = Digitize(image, formatName, maximumDimension, maximumThreads, BrotherChart, maximumThreads);
    return (plan.ToNeedlePath(threadChange), plan.Threads());
  }

  /// <summary>
  /// Digitizes <paramref name="image"/> by the DST writer's rule (<see cref="DstRasterDigitizer"/>):
  /// one sewn segment per same-colour run, one colour block per thread. With
  /// <paramref name="needles"/>, a format that changes colour by needle gets a needle change to
  /// needle n before the n-th block, the first included.
  /// </summary>
  public static EmbroideryPattern FromRawImage(RawImage image, bool needles) {
    var dst = DstRasterDigitizer.FromRawImage(image);
    var threads = new List<EmbroideryThread>(dst.Threads.Count);
    foreach (var thread in dst.Threads)
      threads.Add(new(thread.Color, thread.Description, thread.Catalog));

    var stitches = new List<EmbroideryStitch>(dst.Stitches.Count + 1);
    var needle = 1;
    if (needles)
      stitches.Add(new(0, 0, EmbroideryCommand.NeedleSet, needle));

    foreach (var stitch in dst.Stitches)
      stitches.Add(needles && stitch.Command == DstCommand.ColorChange
        ? new(stitch.X, stitch.Y, EmbroideryCommand.NeedleSet, ++needle)
        : new(stitch.X, stitch.Y, (EmbroideryCommand)(int)stitch.Command));

    return new EmbroideryPattern { Label = dst.Label, Stitches = stitches, Threads = threads };
  }

  /// <summary>The pattern as a DST stitch list: needle changes and stops become colour changes.</summary>
  public static DstFile ToDst(EmbroideryPattern pattern) {
    ArgumentNullException.ThrowIfNull(pattern);
    var stitches = new List<DstStitch>(pattern.Stitches.Count);
    var first = true;
    foreach (var stitch in pattern.Stitches) {
      var command = stitch.Command switch {
        EmbroideryCommand.Stitch => DstCommand.Stitch,
        EmbroideryCommand.Jump => DstCommand.Jump,
        EmbroideryCommand.Trim => DstCommand.Trim,
        EmbroideryCommand.End => DstCommand.End,
        EmbroideryCommand.SequinMode => DstCommand.SequinMode,
        EmbroideryCommand.SequinEject => DstCommand.SequinEject,
        EmbroideryCommand.ColorChange or EmbroideryCommand.Stop or EmbroideryCommand.NeedleSet => DstCommand.ColorChange,
        _ => throw new ArgumentException($"Stitch command {stitch.Command} has no DST record.", nameof(pattern)),
      };

      // A needle change before anything is sewn picks the first thread; it is not a change.
      if (first && stitch.Command == EmbroideryCommand.NeedleSet)
        continue;
      if (stitch.Command is EmbroideryCommand.Stitch or EmbroideryCommand.SequinEject)
        first = false;

      stitches.Add(new(EmbroideryCanvas.Round(stitch.X), EmbroideryCanvas.Round(stitch.Y), command));
    }

    var threads = new List<DstThread>(pattern.Threads.Count);
    foreach (var thread in pattern.Threads)
      threads.Add(new(thread.Color, thread.Description, thread.Catalog));

    return new DstFile { Label = pattern.Label, Stitches = stitches, Threads = threads };
  }

  /// <summary>Plans the stitches for <paramref name="image"/>.</summary>
  /// <param name="image">The picture.</param>
  /// <param name="formatName">The format's name, for messages.</param>
  /// <param name="maximumDimension">The widest and tallest picture the format can state.</param>
  /// <param name="exactColors">How many distinct colours are kept exactly; more go to the chart.</param>
  /// <param name="chart">The thread colours to map to, 0xRRGGBB.</param>
  /// <param name="maximumThreads">How many threads the format can name.</param>
  public static Plan Digitize(RawImage image, string formatName, int maximumDimension, int exactColors, IReadOnlyList<int> chart, int maximumThreads) {
    ArgumentNullException.ThrowIfNull(image);
    ArgumentNullException.ThrowIfNull(chart);
    if (image.Width <= 0 || image.Height <= 0 || !image.HasEnoughPixelData)
      throw new ArgumentException($"{formatName} requires a non-empty image with a complete pixel buffer.", nameof(image));
    if (image.Width > maximumDimension || image.Height > maximumDimension)
      throw new ArgumentOutOfRangeException(nameof(image), $"{formatName} dimensions may not exceed {maximumDimension}x{maximumDimension}.");

    var colors = _Composite(image);
    var (threadOfPixel, threadColors, chartIndices) = _ChooseThreads(colors, exactColors, chart, maximumThreads);

    var width = image.Width;
    var height = image.Height;
    var perThread = new List<Run>?[threadColors.Length];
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

        runs.Add(new(start, x - 1, y));
      }
    }

    if (order.Count == 0)
      throw new ArgumentException($"{formatName} cannot represent a fully transparent image because it contains no stitches.", nameof(image));

    var blocks = new Block[order.Count];
    for (var i = 0; i < blocks.Length; ++i)
      blocks[i] = new(threadColors[order[i]], chartIndices[order[i]], perThread[order[i]]!);

    return new(width, height, blocks);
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

  private static (int[] ThreadOfPixel, int[] ThreadColors, int[] ChartIndices) _ChooseThreads(int[] colors, int exactColors, IReadOnlyList<int> chart, int maximumThreads) {
    var threadOfPixel = new int[colors.Length];
    Dictionary<int, int>? exact = new();
    foreach (var color in colors) {
      if (color < 0 || exact.ContainsKey(color))
        continue;

      if (exact.Count == Math.Min(exactColors, maximumThreads)) {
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

      var none = new int[palette.Length];
      Array.Fill(none, -1);
      return (threadOfPixel, palette, none);
    }

    if (chart.Count == 0)
      throw new ArgumentException("A thread chart is needed for a picture with this many colours.", nameof(chart));

    var usage = new long[chart.Count];
    var nearestCache = new Dictionary<int, int>();
    for (var i = 0; i < colors.Length; ++i) {
      if (colors[i] < 0) {
        threadOfPixel[i] = -1;
        continue;
      }

      if (!nearestCache.TryGetValue(colors[i], out var entry))
        nearestCache[colors[i]] = entry = _Nearest(chart, colors[i], static _ => true);
      threadOfPixel[i] = entry;
      ++usage[entry];
    }

    var mergedInto = new int[chart.Count];
    for (var i = 0; i < mergedInto.Length; ++i)
      mergedInto[i] = i;

    var used = 0;
    foreach (var count in usage)
      if (count != 0)
        ++used;

    while (used > maximumThreads) {
      var victim = -1;
      for (var i = 0; i < chart.Count; ++i)
        if (usage[i] != 0 && (victim < 0 || usage[i] <= usage[victim]))
          victim = i;

      var keeper = _Nearest(chart, chart[victim], index => index != victim && usage[index] != 0);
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

    var chartColors = new int[chart.Count];
    var indices = new int[chart.Count];
    for (var i = 0; i < chart.Count; ++i) {
      chartColors[i] = chart[i];
      indices[i] = i;
    }

    return (threadOfPixel, chartColors, indices);
  }

  private static int _Nearest(IReadOnlyList<int> chart, int color, Func<int, bool> allowed) {
    var r = (color >> 16) & 0xFF;
    var g = (color >> 8) & 0xFF;
    var b = color & 0xFF;
    var bestIndex = -1;
    var bestDistance = int.MaxValue;

    for (var i = 0; i < chart.Count; ++i) {
      if (!allowed(i))
        continue;

      var candidate = chart[i];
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
