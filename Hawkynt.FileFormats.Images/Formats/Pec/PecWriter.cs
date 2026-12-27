using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Embroidery;

namespace FileFormat.Pec;

/// <summary>Writes a stand-alone Brother PEC embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1 <c>PecWriter.py</c> and <c>PecGraphics.py</c> (MIT, see
/// THIRD-PARTY-NOTICE.pyembroidery.txt): the same header, record syntax and icons. What
/// pyembroidery's normalisation pass does before its writer runs is done here: a move longer than
/// one record is split, a stop becomes a colour change repeating the thread, and a trim rides on the
/// jump after it.
/// </remarks>
public static class PecWriter {

  private const int _MaximumStep = 2047;

  /// <summary>The 64 named chart colours, entries 1 to 64.</summary>
  internal static IReadOnlyList<int> NamedChart { get; } = PecThreadChart.Colors[1..];

  public static byte[] ToBytes(PecFile file) {
    ArgumentNullException.ThrowIfNull(file);
    using var output = new MemoryStream();
    output.Write(PecFile.Signature);
    WriteSection(output, file.Label, file.Stitches, file.Threads, file.ColorIndices, file.Icons);
    return output.ToArray();
  }

  /// <summary>Writes the PEC section for a stitch list.</summary>
  internal static void WriteSection(Stream output, string label, IReadOnlyList<EmbroideryStitch> stitches, IReadOnlyList<EmbroideryThread> threads, IReadOnlyList<byte> storedIndices, IReadOnlyList<byte[]> storedIcons) {
    if (!EmbroideryCanvas.Sews(stitches))
      throw new ArgumentException("PEC requires at least one stitch.", nameof(stitches));

    var records = Encode(stitches, out var blockCount);
    var indices = _Indices(stitches, threads, storedIndices, blockCount);

    var (minX, minY, maxX, maxY) = _Bounds(stitches);
    var width = EmbroideryCanvas.Round(maxX - minX);
    var height = EmbroideryCanvas.Round(maxY - minY);
    if (width > ushort.MaxValue || height > ushort.MaxValue)
      throw new ArgumentException("PEC stitch extents may not exceed 65535 units per axis.", nameof(stitches));

    // Icons a file came with are kept; those it lacks (some writers store only the design's) are
    // drawn, so that the section always carries one per block and one for the design.
    var icons = DrawIcons(stitches, (minX, minY, maxX, maxY)).ToArray();
    if (storedIcons.Count <= blockCount + 1 && _AllIconSized(storedIcons))
      for (var i = 0; i < storedIcons.Count; ++i)
        icons[i] = storedIcons[i];

    PecSection.Write(output, label, indices, records, width, height, icons);
  }

  private static bool _AllIconSized(IReadOnlyList<byte[]> icons) {
    foreach (var icon in icons)
      if (icon.Length != PecSection.IconSize)
        return false;
    return true;
  }

  /// <summary>The stitch records, end marker included, and how many colour blocks they make.</summary>
  internal static byte[] Encode(IReadOnlyList<EmbroideryStitch> stitches, out int blockCount) {
    using var stream = new MemoryStream(stitches.Count * 2 + 2);
    var x = 0;
    var y = 0;
    var pendingTrim = false;
    var colorTwo = true;
    blockCount = 1;

    void FlushTrim(MemoryStream s) {
      if (!pendingTrim)
        return;
      _WriteLong(s, 0, 0x20);
      _WriteLong(s, 0, 0x20);
      pendingTrim = false;
    }

    foreach (var stitch in stitches) {
      var tx = EmbroideryCanvas.Round(stitch.X);
      var ty = EmbroideryCanvas.Round(stitch.Y);
      switch (stitch.Command) {
        case EmbroideryCommand.Stitch:
          FlushTrim(stream);
          _Move(stream, ref x, ref y, tx, ty, jump: false, trim: false);
          break;
        case EmbroideryCommand.Jump or EmbroideryCommand.SequinEject:
          _Move(stream, ref x, ref y, tx, ty, jump: true, trim: pendingTrim);
          pendingTrim = false;
          break;
        case EmbroideryCommand.Trim:
          pendingTrim = true;
          break;
        case EmbroideryCommand.ColorChange or EmbroideryCommand.Stop:
          FlushTrim(stream);
          stream.WriteByte(0xFE);
          stream.WriteByte(0xB0);
          stream.WriteByte(colorTwo ? (byte)2 : (byte)1);
          colorTwo = !colorTwo;
          ++blockCount;
          break;
        case EmbroideryCommand.End:
          FlushTrim(stream);
          goto done;
      }
    }

    done:
    if (blockCount > PecSection.MaximumBlocks)
      throw new ArgumentException($"PEC holds at most {PecSection.MaximumBlocks} colour blocks.", nameof(stitches));

    stream.WriteByte(0xFF);
    stream.WriteByte(0x00);
    return stream.ToArray();
  }

  private static void _Move(Stream stream, ref int x, ref int y, int tx, int ty, bool jump, bool trim) {
    var first = true;
    do {
      var dx = Math.Clamp(tx - x, -_MaximumStep, _MaximumStep);
      var dy = Math.Clamp(ty - y, -_MaximumStep, _MaximumStep);
      if (jump) {
        var flag = trim && first ? 0x20 : 0x10;
        _WriteLong(stream, dx, flag);
        _WriteLong(stream, dy, flag);
      } else {
        _WriteValue(stream, dx);
        _WriteValue(stream, dy);
      }

      x += dx;
      y += dy;
      first = false;
    } while (x != tx || y != ty);
  }

  private static void _WriteValue(Stream stream, int value) {
    if (value is > -64 and < 63)
      stream.WriteByte((byte)(value & 0x7F));
    else
      _WriteLong(stream, value, 0);
  }

  private static void _WriteLong(Stream stream, int value, int flag) {
    var encoded = (value & 0x0FFF) | 0x8000 | (flag << 8);
    stream.WriteByte((byte)(encoded >> 8));
    stream.WriteByte((byte)encoded);
  }

  /// <summary>The chart index of every block: as stored where the count still fits, else the nearest chart thread.</summary>
  private static byte[] _Indices(IReadOnlyList<EmbroideryStitch> stitches, IReadOnlyList<EmbroideryThread> threads, IReadOnlyList<byte> stored, int blockCount) {
    var indices = new byte[blockCount];
    if (stored.Count == blockCount) {
      for (var i = 0; i < blockCount; ++i)
        indices[i] = stored[i];
      return indices;
    }

    var thread = 0;
    var block = 0;
    indices[0] = _Nearest(EmbroideryCanvas.ThreadColor(threads, 0));
    foreach (var stitch in stitches) {
      if (stitch.Command == EmbroideryCommand.End)
        break;
      if (stitch.Command == EmbroideryCommand.ColorChange)
        indices[++block] = _Nearest(EmbroideryCanvas.ThreadColor(threads, ++thread));
      else if (stitch.Command == EmbroideryCommand.Stop) {
        ++block;
        indices[block] = indices[block - 1];
      }
    }

    return indices;
  }

  private static byte _Nearest(int color) {
    var best = 1;
    var bestDistance = long.MaxValue;
    for (var i = 1; i < PecThreadChart.Count; ++i) {
      var c = PecThreadChart.Colors[i];
      long dr = ((color >> 16) & 0xFF) - ((c >> 16) & 0xFF);
      long dg = ((color >> 8) & 0xFF) - ((c >> 8) & 0xFF);
      long db = (color & 0xFF) - (c & 0xFF);
      var distance = dr * dr + dg * dg + db * db;
      if (distance >= bestDistance)
        continue;
      bestDistance = distance;
      best = i;
    }

    return (byte)best;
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

  /// <summary>The icons pyembroidery draws: every stitch in the design icon, then each block's stitches.</summary>
  internal static IReadOnlyList<byte[]> DrawIcons(IReadOnlyList<EmbroideryStitch> stitches, (double MinX, double MinY, double MaxX, double MaxY) bounds) {
    var design = PecSection.BlankIcon();
    var blocks = new List<List<(double, double)>> { new() };
    var all = new List<(double, double)>();
    foreach (var s in stitches) {
      if (s.Command == EmbroideryCommand.End)
        break;
      if (s.Command == EmbroideryCommand.Stitch) {
        all.Add((s.X, s.Y));
        blocks[^1].Add((s.X, s.Y));
      } else if (s.Command is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
        blocks.Add([]);
    }

    PecSection.DrawScaled(bounds, all, design, 4);
    var icons = new List<byte[]> { design };
    foreach (var block in blocks) {
      var icon = PecSection.BlankIcon();
      PecSection.DrawScaled(bounds, block, icon, 5);
      icons.Add(icon);
    }

    return icons;
  }
}
