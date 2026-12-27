using System;
using System.Collections.Generic;
using FileFormat.Dst;

namespace FileFormat.PfaffPcs;

/// <summary>Writes Pfaff PCM embroidery files.</summary>
/// <remarks>
/// The layout of the Wilcom and Embroidermodder samples: version <c>'2'</c>, the hoop, sixteen
/// colour slots naming table entries (the threads' entries in order, then the rest of the table),
/// the stitch count, then big-endian records, opening with the colour change that selects the first
/// thread; each change carries its table entry in its side byte, as in the samples. No other writer
/// exists; pyembroidery reads what this writes as the reader here does (see the tests).
/// </remarks>
public static class PfaffPcmWriter {

  public static byte[] ToBytes(PfaffPcmFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var changes = PfaffRecords.ColorChanges(file.Stitches);
    if (file.Threads.Count < changes + 1)
      throw new ArgumentException($"PCM design has {changes + 1} colour blocks but names {file.Threads.Count} threads.", nameof(file));

    var entryOf = new int[changes + 1];
    var slots = new List<int>();
    for (var block = 0; block <= changes; ++block) {
      entryOf[block] = StitchPicture.Nearest(file.Threads[block].Color, PfaffPcmFile.Table);
      if (!slots.Contains(entryOf[block]))
        slots.Add(entryOf[block]);
    }

    for (var entry = 0; slots.Count < PfaffPcmFile.Table.Count; ++entry)
      if (!slots.Contains(entry))
        slots.Add(entry);

    var (records, count) = PfaffRecords.Write(file.Stitches, block => (byte)entryOf[block], bigEndian: true, "PCM");
    if (count > ushort.MaxValue)
      throw new ArgumentException($"PCM counts stitches in 16 bits; this design needs {count} records.", nameof(file));

    var output = new byte[4 + slots.Count * 2 + 2 + records.Length];
    output[0] = file.Version;
    output[1] = file.Hoop;
    output[3] = (byte)slots.Count;
    for (var i = 0; i < slots.Count; ++i)
      output[4 + i * 2 + 1] = (byte)slots[i];

    var countAt = 4 + slots.Count * 2;
    output[countAt] = (byte)(count >> 8);
    output[countAt + 1] = (byte)count;
    records.CopyTo(output, countAt + 2);
    return output;
  }
}
