using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.MachineEmbroidery;

namespace FileFormat.Sew;

/// <summary>Reads the stitches out of a Janome SEW embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>SewReader.py</c> (MIT, see THIRD-PARTY-NOTICE.pyembroidery.txt),
/// so the stitch list read here is the one pyembroidery reads from the same bytes. The records have
/// no end that pyembroidery insists on: an escape with nothing after it (the <c>80 10</c> every
/// sample but one ends with) or the end of the file both finish them. It is stricter in that a colour
/// table running into the stitch area, or a file shorter than the stitch offset, is refused.
/// </remarks>
public static class SewReader {

  public static SewFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("SEW file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static SewFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static SewFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static SewFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < SewFile.StitchOffset)
      throw new InvalidDataException($"Data too small for a SEW: its stitches start at 0x{SewFile.StitchOffset:X}.");

    var count = BinaryPrimitives.ReadUInt16LittleEndian(data);
    if (2 + count * 2 > SewFile.StitchOffset)
      throw new InvalidDataException($"SEW colour table of {count} entries runs into the stitch area.");

    var indices = new int[count];
    var threads = new EmbroideryThread[count];
    for (var i = 0; i < count; ++i) {
      indices[i] = BinaryPrimitives.ReadUInt16LittleEndian(data[(2 + i * 2)..]);
      threads[i] = SewThreadChart.Threads[indices[i] % SewThreadChart.Threads.Length];
    }

    var stitches = ReadRecords(data[SewFile.StitchOffset..]);
    if (!EmbroideryRenderer.Sews(stitches))
      throw new InvalidDataException("SEW carries no stitches.");

    return new SewFile { Stitches = stitches, ThreadIndices = indices, Threads = threads };
  }

  /// <summary>Whether the bytes are a SEW with an end that says so.</summary>
  /// <remarks>
  /// Two signed bytes per stitch match almost anything, so a whole file is claimed only when its
  /// colour table indexes the chart without wrapping and either the stitches open with an escape,
  /// as every sample's do, or the file ends with the <c>80 10</c> escape most writers end with.
  /// </remarks>
  internal static bool Recognises(ReadOnlySpan<byte> data) {
    if (data.Length < SewFile.StitchOffset + 4)
      return false;

    var count = BinaryPrimitives.ReadUInt16LittleEndian(data);
    if (count is 0 or > 256)
      return false;

    for (var i = 0; i < count; ++i)
      if (BinaryPrimitives.ReadUInt16LittleEndian(data[(2 + i * 2)..]) >= SewThreadChart.Threads.Length)
        return false;

    var opensWithEscape = data[SewFile.StitchOffset] == 0x80 && data[SewFile.StitchOffset + 1] is 0x01 or 0x02 or 0x04;
    var endsWithEscape = data[^2] == 0x80 && data[^1] == 0x10;
    if (!opensWithEscape && !endsWithEscape)
      return false;

    try {
      return EmbroideryRenderer.Sews(FromSpan(data).Stitches);
    } catch (InvalidDataException) {
      return false;
    }
  }

  /// <summary>pyembroidery's <c>read_sew_stitches</c>.</summary>
  internal static List<EmbroideryStitch> ReadRecords(ReadOnlySpan<byte> records) {
    var stitches = new List<EmbroideryStitch>();
    var x = 0;
    var y = 0;

    void Add(EmbroideryCommand command, int dx, int dy) {
      x += dx;
      y += dy;
      stitches.Add(new(x, y, command));
    }

    for (var at = 0; at + 2 <= records.Length;) {
      if (records[at] != 0x80) {
        Add(EmbroideryCommand.Stitch, (sbyte)records[at], -(sbyte)records[at + 1]);
        at += 2;
        continue;
      }

      var control = records[at + 1];
      at += 2;
      if (at + 2 > records.Length)
        break;

      var dx = (sbyte)records[at];
      var dy = -(sbyte)records[at + 1];
      at += 2;
      if ((control & 1) != 0)
        Add(EmbroideryCommand.ColorChange, 0, 0);
      else if (control is 0x02 or 0x04)
        Add(EmbroideryCommand.Jump, dx, dy);
      else if (control == 0x10)
        Add(EmbroideryCommand.Stitch, dx, dy);
      else
        break;
    }

    Add(EmbroideryCommand.End, 0, 0);
    return stitches;
  }
}
