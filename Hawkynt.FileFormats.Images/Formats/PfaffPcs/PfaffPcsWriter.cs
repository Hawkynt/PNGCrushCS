using System;
using System.Collections.Generic;
using FileFormat.Dst;

namespace FileFormat.PfaffPcs;

/// <summary>Writes Pfaff PCS embroidery files.</summary>
/// <remarks>
/// The layout of the Wilcom and Embroidermodder samples, which libembroidery's <c>writePcs</c>
/// (zlib licence) also writes: version <c>'2'</c>, the hoop, sixteen colour slots (the threads in
/// order, unused slots black), the stitch count, then the records, opening with the colour change
/// that selects the first slot and carrying each later change's slot in its side byte.
/// </remarks>
public static class PfaffPcsWriter {

  public static byte[] ToBytes(PfaffPcsFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var changes = PfaffRecords.ColorChanges(file.Stitches);
    if (file.Threads.Count < changes + 1)
      throw new ArgumentException($"PCS design has {changes + 1} colour blocks but names {file.Threads.Count} threads.", nameof(file));

    var slots = new List<int>();
    var slotOf = new int[changes + 1];
    for (var block = 0; block <= changes; ++block) {
      var color = file.Threads[block].Color & 0xFFFFFF;
      var slot = slots.IndexOf(color);
      if (slot < 0) {
        if (slots.Count == PfaffPcsFile.ColorSlots)
          throw new ArgumentException($"PCS holds at most {PfaffPcsFile.ColorSlots} colours.", nameof(file));
        slot = slots.Count;
        slots.Add(color);
      }

      slotOf[block] = slot;
    }

    var (records, count) = PfaffRecords.Write(file.Stitches, block => (byte)slotOf[block], bigEndian: false, "PCS");
    if (count > ushort.MaxValue)
      throw new ArgumentException($"PCS counts stitches in 16 bits; this design needs {count} records.", nameof(file));

    var output = new byte[4 + PfaffPcsFile.ColorSlots * 4 + 2 + records.Length];
    output[0] = file.Version;
    output[1] = file.Hoop;
    output[2] = PfaffPcsFile.ColorSlots;
    for (var i = 0; i < slots.Count; ++i) {
      output[4 + i * 4] = (byte)(slots[i] >> 16);
      output[4 + i * 4 + 1] = (byte)(slots[i] >> 8);
      output[4 + i * 4 + 2] = (byte)slots[i];
    }

    var countAt = 4 + PfaffPcsFile.ColorSlots * 4;
    output[countAt] = (byte)count;
    output[countAt + 1] = (byte)(count >> 8);
    records.CopyTo(output, countAt + 2);
    return output;
  }
}
