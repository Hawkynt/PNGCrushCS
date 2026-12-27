using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Embroidery;

namespace FileFormat.Jef;

/// <summary>Reads a Janome JEF embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1 <c>JefReader.py</c> (MIT, see THIRD-PARTY-NOTICE.pyembroidery.txt),
/// so that the stitch list and threads agree with pyembroidery's entry for entry. Where pyembroidery
/// stops quietly (an unknown escape, the file ending before the end record) this reader refuses.
/// </remarks>
public static class JefReader {

  /// <summary>pyembroidery's trim distance, 3 mm, in 0.1 mm units.</summary>
  private const double _TrimDistance = 30;

  /// <summary>More colour blocks than any file plausibly has; detection refuses beyond it.</summary>
  private const int _MaximumDetectedColors = 4096;

  public static JefFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("JEF file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static JefFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static JefFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static JefFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < JefFile.HeaderSize)
      throw new InvalidDataException("Data too small for a JEF header.");

    var stitchOffset = BinaryPrimitives.ReadInt32LittleEndian(data);
    var colorCount = BinaryPrimitives.ReadInt32LittleEndian(data[24..]);
    if (colorCount < 0 || colorCount > (data.Length - JefFile.HeaderSize) / 8)
      throw new InvalidDataException($"JEF states {colorCount} colours, more than the file has room for.");
    if (stitchOffset < JefFile.HeaderSize + colorCount * 4 || stitchOffset > data.Length)
      throw new InvalidDataException($"JEF stitch offset {stitchOffset} lies outside the file.");

    var indices = new int[colorCount];
    var threads = new List<EmbroideryThread?>(colorCount);
    for (var i = 0; i < colorCount; ++i) {
      indices[i] = BinaryPrimitives.ReadInt32LittleEndian(data[(JefFile.HeaderSize + i * 4)..]);
      var index = (int)Math.Abs((long)indices[i]) % JefThreadChart.Count;
      threads.Add(index == 0 && indices[i] == 0 ? null : ChartThread(index));
    }

    var types = new List<int>();
    for (var i = 0; i < colorCount && JefFile.HeaderSize + (colorCount + i + 1) * 4 <= stitchOffset; ++i)
      types.Add(BinaryPrimitives.ReadInt32LittleEndian(data[(JefFile.HeaderSize + (colorCount + i) * 4)..]));

    var stitches = _ReadStitches(data, stitchOffset, threads);
    EmbroideryInterpolation.InterpolateTrims(stitches, null, _TrimDistance, clipping: true);
    if (!EmbroideryCanvas.Sews(stitches))
      throw new InvalidDataException("JEF carries no stitches.");

    var extents = new int[4];
    for (var i = 0; i < 4; ++i)
      extents[i] = BinaryPrimitives.ReadInt32LittleEndian(data[(36 + i * 4)..]);
    var edges = new int[16];
    for (var i = 0; i < 16; ++i)
      edges[i] = BinaryPrimitives.ReadInt32LittleEndian(data[(52 + i * 4)..]);

    return new JefFile {
      Stitches = stitches,
      Threads = threads,
      ColorIndices = indices,
      ThreadTypes = types,
      Flags = BinaryPrimitives.ReadInt32LittleEndian(data[4..]),
      Date = System.Text.Encoding.ASCII.GetString(data.Slice(8, 14)),
      StatedPointCount = BinaryPrimitives.ReadInt32LittleEndian(data[28..]),
      HoopCode = BinaryPrimitives.ReadInt32LittleEndian(data[32..]),
      Extents = extents,
      HoopEdges = edges,
    };
  }

  /// <summary>The thread a chart index names.</summary>
  internal static EmbroideryThread ChartThread(int index) {
    var entry = index % JefThreadChart.Count;
    // pyembroidery's chart has no thread at entry 0; an index that lands there is an unnamed black.
    return entry == 0
      ? new(0)
      : new(JefThreadChart.Colors[entry], JefThreadChart.Names[entry], JefThreadChart.Catalog[entry], "Jef");
  }

  private static List<EmbroideryStitch> _ReadStitches(ReadOnlySpan<byte> data, int at, List<EmbroideryThread?> threads) {
    var stitches = new List<EmbroideryStitch>((data.Length - at) / 2 + 1);
    var x = 0L;
    var y = 0L;
    var colorIndex = 1;
    while (true) {
      if (at + 2 > data.Length)
        throw new InvalidDataException("JEF stitch data has no end record.");

      if (data[at] != 0x80) {
        x += (sbyte)data[at];
        y -= (sbyte)data[at + 1];
        stitches.Add(new(x, y, EmbroideryCommand.Stitch));
        at += 2;
        continue;
      }

      var control = data[at + 1];
      at += 2;
      if (control == 0x10)
        break;
      if (at + 2 > data.Length)
        throw new InvalidDataException($"JEF escape 80 {control:X2} at the end of the file has no move.");

      var dx = (sbyte)data[at];
      var dy = -(sbyte)data[at + 1];
      at += 2;
      switch (control) {
        case 0x02:
          x += dx;
          y += dy;
          stitches.Add(new(x, y, EmbroideryCommand.Jump));
          break;
        case 0x01:
          // pyembroidery ignores the move of a colour change, and reads one to chart entry 0 as a stop.
          if (colorIndex < threads.Count && threads[colorIndex] is null) {
            stitches.Add(new(x, y, EmbroideryCommand.Stop));
            threads.RemoveAt(colorIndex);
          } else {
            stitches.Add(new(x, y, EmbroideryCommand.ColorChange));
            ++colorIndex;
          }

          break;
        default:
          throw new InvalidDataException($"JEF escape 80 {control:X2} at byte {at - 4} is not one the format defines.");
      }
    }

    stitches.Add(new(x, y, EmbroideryCommand.End));
    return stitches;
  }

  /// <summary>Whether the header is plausibly JEF's; the format has no magic.</summary>
  internal static bool LooksLikeHeader(ReadOnlySpan<byte> header) {
    if (header.Length < JefFile.HeaderSize)
      return false;

    var stitchOffset = BinaryPrimitives.ReadInt32LittleEndian(header);
    var colorCount = BinaryPrimitives.ReadInt32LittleEndian(header[24..]);
    if (colorCount is < 1 or > _MaximumDetectedColors || stitchOffset != JefFile.HeaderSize + colorCount * 8)
      return false;

    foreach (var c in header.Slice(8, 14))
      if (c is < (byte)'0' or > (byte)'9')
        return false;

    return true;
  }
}
