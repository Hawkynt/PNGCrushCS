using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Embroidery;

namespace FileFormat.Jef;

/// <summary>Writes a Janome JEF embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1 <c>JefWriter.py</c> and the nearest-colour rule of
/// <c>EmbThread.py</c> (MIT, see THIRD-PARTY-NOTICE.pyembroidery.txt). What pyembroidery's
/// normalisation pass does first is done here: moves are split into steps of at most 127 units, and
/// a colour change that is not where the needle is gets a jump to it.
/// </remarks>
public static class JefWriter {

  private const int _MaximumStep = 127;
  private const string _DefaultDate = "20000101000000";

  public static byte[] ToBytes(JefFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!EmbroideryCanvas.Sews(file.Stitches))
      throw new ArgumentException("JEF requires at least one stitch.", nameof(file));

    var date = file.Date ?? _DefaultDate;
    if (date.Length != 14 || Encoding.ASCII.GetByteCount(date) != 14)
      throw new ArgumentException("The JEF date field holds exactly 14 ASCII characters.", nameof(file));

    var (records, pointCount) = _Records(file.Stitches);
    var palette = _Palette(file);
    var colorCount = palette.Length;

    var (minX, minY, maxX, maxY) = _Bounds(file.Stitches);
    var designWidth = EmbroideryCanvas.Round(maxX - minX);
    var designHeight = EmbroideryCanvas.Round(maxY - minY);
    var halfWidth = EmbroideryCanvas.Round(designWidth / 2.0);
    var halfHeight = EmbroideryCanvas.Round(designHeight / 2.0);

    var header = new byte[JefFile.HeaderSize + colorCount * 8];
    var span = header.AsSpan();
    BinaryPrimitives.WriteInt32LittleEndian(span, header.Length);
    BinaryPrimitives.WriteInt32LittleEndian(span[4..], file.Flags);
    Encoding.ASCII.GetBytes(date, span.Slice(8, 14));
    BinaryPrimitives.WriteInt32LittleEndian(span[24..], colorCount);
    BinaryPrimitives.WriteInt32LittleEndian(span[28..], pointCount);
    BinaryPrimitives.WriteInt32LittleEndian(span[32..], file.HoopCode ?? HoopCode(designWidth, designHeight));

    var extents = file.Extents is { Count: 4 } stated ? stated : [halfWidth, halfHeight, halfWidth, halfHeight];
    for (var i = 0; i < 4; ++i)
      BinaryPrimitives.WriteInt32LittleEndian(span[(36 + i * 4)..], extents[i]);

    var edges = file.HoopEdges is { Count: 16 } kept ? kept : _HoopEdges(halfWidth, halfHeight);
    for (var i = 0; i < 16; ++i)
      BinaryPrimitives.WriteInt32LittleEndian(span[(52 + i * 4)..], edges[i]);

    for (var i = 0; i < colorCount; ++i) {
      BinaryPrimitives.WriteInt32LittleEndian(span[(JefFile.HeaderSize + i * 4)..], palette[i]);
      var type = file.ThreadTypes.Count == colorCount ? file.ThreadTypes[i] : 0x0D;
      BinaryPrimitives.WriteInt32LittleEndian(span[(JefFile.HeaderSize + (colorCount + i) * 4)..], type);
    }

    var output = new byte[header.Length + records.Length];
    header.CopyTo(output, 0);
    records.CopyTo(output, header.Length);
    return output;
  }

  /// <summary>pyembroidery's hoop choice for a design of this size.</summary>
  internal static int HoopCode(int width, int height) {
    if (width < 500 && height < 500)
      return 1;
    if (width < 1260 && height < 1100)
      return 3;
    if (width < 1400 && height < 2000)
      return 2;
    if (width < 2000 && height < 2000)
      return 4;
    return 0;
  }

  private static int[] _HoopEdges(int halfWidth, int halfHeight) {
    var edges = new int[16];
    var hoops = new[] { (550, 550), (250, 250), (700, 1000), (700, 1000) };
    for (var i = 0; i < 4; ++i) {
      var x = hoops[i].Item1 - halfWidth;
      var y = hoops[i].Item2 - halfHeight;
      var fits = Math.Min(x, y) >= 0;
      edges[i * 4] = fits ? x : -1;
      edges[i * 4 + 1] = fits ? y : -1;
      edges[i * 4 + 2] = fits ? x : -1;
      edges[i * 4 + 3] = fits ? y : -1;
    }

    return edges;
  }

  private static (byte[] Records, int PointCount) _Records(IReadOnlyList<EmbroideryStitch> stitches) {
    using var stream = new MemoryStream(stitches.Count * 2 + 2);
    var x = 0;
    var y = 0;
    var points = 1; // the end record

    void Move(int tx, int ty, bool jump) {
      do {
        var dx = Math.Clamp(tx - x, -_MaximumStep, _MaximumStep);
        var dy = Math.Clamp(ty - y, -_MaximumStep, _MaximumStep);
        if (jump) {
          stream.WriteByte(0x80);
          stream.WriteByte(0x02);
          points += 2;
        } else
          ++points;

        stream.WriteByte((byte)(sbyte)dx);
        stream.WriteByte((byte)(sbyte)-dy);
        x += dx;
        y += dy;
      } while (x != tx || y != ty);
    }

    foreach (var stitch in stitches) {
      var tx = EmbroideryCanvas.Round(stitch.X);
      var ty = EmbroideryCanvas.Round(stitch.Y);
      switch (stitch.Command) {
        case EmbroideryCommand.Stitch:
          Move(tx, ty, jump: false);
          break;
        case EmbroideryCommand.Jump or EmbroideryCommand.SequinEject:
          Move(tx, ty, jump: true);
          break;
        case EmbroideryCommand.ColorChange or EmbroideryCommand.Stop:
          if (tx != x || ty != y)
            Move(tx, ty, jump: true);
          stream.Write([0x80, 0x01, 0x00, 0x00]);
          points += 2;
          break;
        case EmbroideryCommand.End:
          goto done;
      }
    }

    done:
    stream.Write([0x80, 0x10]);
    return (stream.ToArray(), points);
  }

  /// <summary>One chart index per colour block, stops included, as pyembroidery chooses them.</summary>
  private static int[] _Palette(JefFile file) {
    var chart = new int?[JefThreadChart.Count];
    for (var i = 1; i < chart.Length; ++i)
      chart[i] = JefThreadChart.Colors[i];

    var palette = new List<int>();
    var threadIndex = 0;
    int? lastIndex = null;
    EmbroideryThread? lastThread = null;
    var toggled = false;
    foreach (var stitch in file.Stitches) {
      if (stitch.Command == EmbroideryCommand.End)
        break;

      if (stitch.Command == EmbroideryCommand.ColorChange || threadIndex == 0) {
        var thread = threadIndex < file.Threads.Count && file.Threads[threadIndex] is { } named
          ? named
          : new EmbroideryThread(EmbroideryCanvas.ThreadColor(file.Threads, threadIndex));
        ++threadIndex;
        var index = _Nearest(thread.Color, chart);
        if (lastIndex == index && lastThread != thread) {
          // Two different threads landing on the same chart entry: the second takes the runner-up.
          var repeated = chart[index];
          chart[index] = null;
          index = _Nearest(thread.Color, chart);
          chart[lastIndex.Value] = repeated;
        }

        palette.Add(index);
        lastIndex = index;
        lastThread = thread;
        toggled = false;
      }

      if (stitch.Command == EmbroideryCommand.Stop) {
        toggled = !toggled;
        palette.Add(toggled ? 0 : lastIndex ?? 0);
      }
    }

    if (palette.Count == 0)
      palette.Add(_Nearest(EmbroideryCanvas.ThreadColor(file.Threads, 0), chart));

    if (file.ColorIndices.Count == palette.Count)
      for (var i = 0; i < palette.Count; ++i)
        palette[i] = file.ColorIndices[i];

    return [.. palette];
  }

  /// <summary>pyembroidery's find_nearest_color_index: red-mean distance, the later entry winning a tie.</summary>
  private static int _Nearest(int color, int?[] chart) {
    var r1 = (color >> 16) & 0xFF;
    var g1 = (color >> 8) & 0xFF;
    var b1 = color & 0xFF;
    var best = 0;
    var bestDistance = long.MaxValue;
    for (var i = 0; i < chart.Length; ++i) {
      if (chart[i] is not { } candidate)
        continue;

      var r2 = (candidate >> 16) & 0xFF;
      var g2 = (candidate >> 8) & 0xFF;
      var b2 = candidate & 0xFF;
      var redMean = (int)Math.Round((r1 + r2) / 2.0, MidpointRounding.ToEven);
      long r = r1 - r2, g = g1 - g2, b = b1 - b2;
      var distance = (((512 + redMean) * r * r) >> 8) + 4 * g * g + (((767 - redMean) * b * b) >> 8);
      if (distance > bestDistance)
        continue;

      bestDistance = distance;
      best = i;
    }

    return best;
  }

  private static (double MinX, double MinY, double MaxX, double MaxY) _Bounds(IReadOnlyList<EmbroideryStitch> stitches) {
    double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
    double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
    foreach (var s in stitches) {
      minX = Math.Min(minX, s.X);
      minY = Math.Min(minY, s.Y);
      maxX = Math.Max(maxX, s.X);
      maxY = Math.Max(maxY, s.Y);
    }

    return (minX, minY, maxX, maxY);
  }
}
