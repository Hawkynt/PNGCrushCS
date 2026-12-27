using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Embroidery;

namespace FileFormat.Pec;

/// <summary>Reads a stand-alone Brother PEC embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1 <c>PecReader.py</c> (MIT, see THIRD-PARTY-NOTICE.pyembroidery.txt),
/// so that the stitch list and threads agree with pyembroidery's entry for entry.
/// </remarks>
public static class PecReader {

  public static PecFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PEC file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static PecFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static PecFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static PecFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 8 || !data[..8].SequenceEqual(PecFile.Signature))
      throw new InvalidDataException("Not a PEC: the file does not begin with #PEC0001.");

    var header = PecSection.Parse(data, 8, "PEC");
    var records = PecSection.Decode(data, header.StitchStart, header.StitchEnd, "PEC");
    var stitches = ToStitches(records);
    if (!EmbroideryCanvas.Sews(stitches))
      throw new InvalidDataException("PEC carries no stitches.");

    var threads = new List<EmbroideryThread>(header.ColorIndices.Length);
    foreach (var index in header.ColorIndices)
      threads.Add(ChartThread(index));
    EmbroideryInterpolation.InterpolateDuplicateColorAsStop(stitches, threads);

    return new PecFile {
      Label = header.Label.Trim(),
      Stitches = stitches,
      Threads = threads,
      ColorIndices = header.ColorIndices,
      Icons = header.Icons,
      IconStride = header.IconStride,
      IconHeight = header.IconHeight,
      StatedWidth = header.Width,
      StatedHeight = header.Height,
    };
  }

  /// <summary>The thread a chart index names: the entry modulo 65, entry 0 an unnamed black.</summary>
  internal static EmbroideryThread ChartThread(int index) {
    var entry = index % PecThreadChart.Count;
    return entry == 0
      ? new EmbroideryThread(0)
      : new EmbroideryThread(PecThreadChart.Colors[entry], PecThreadChart.Names[entry], entry.ToString(System.Globalization.CultureInfo.InvariantCulture), "Brother");
  }

  /// <summary>Turns decoded records into a stitch list the way pyembroidery's PEC reader does.</summary>
  internal static List<EmbroideryStitch> ToStitches(IReadOnlyList<PecSection.Record> records) {
    var stitches = new List<EmbroideryStitch>(records.Count);
    var x = 0L;
    var y = 0L;
    foreach (var record in records) {
      switch (record.Kind) {
        case PecSection.RecordKind.ColorChange:
          stitches.Add(new(x, y, EmbroideryCommand.ColorChange));
          continue;
        case PecSection.RecordKind.End:
          stitches.Add(new(x, y, EmbroideryCommand.End));
          continue;
      }

      var nx = x + record.Dx;
      var ny = y + record.Dy;
      if (record.Jump)
        stitches.Add(new(nx, ny, EmbroideryCommand.Jump));
      else if (record.Trim) {
        stitches.Add(new(x, y, EmbroideryCommand.Trim));
        stitches.Add(new(nx, ny, EmbroideryCommand.Jump));
      } else
        stitches.Add(new(nx, ny, EmbroideryCommand.Stitch));

      x = nx;
      y = ny;
    }

    return stitches;
  }
}
