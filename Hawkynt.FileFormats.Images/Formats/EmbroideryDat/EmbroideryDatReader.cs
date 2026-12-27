using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.MachineEmbroidery;
using FileFormat.U01;

namespace FileFormat.EmbroideryDat;

/// <summary>Reads the stitches out of a Barudan or Sunstar DAT embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>DatReader.py</c> (MIT, see THIRD-PARTY-NOTICE.pyembroidery.txt).
/// pyembroidery tries Barudan first, U01 records from offset 0 with bit 7 required on every control
/// byte, and falls back to Sunstar from offset 0x100. It differs from pyembroidery in four places:
/// <list type="bullet">
/// <item>a Barudan needle selection is read as one; pyembroidery calls a method its pattern does
/// not have (<c>needle_out</c>) and fails;</item>
/// <item>when a Barudan reading fails part-way, pyembroidery keeps the stitches read so far in front
/// of the Sunstar ones; here the Sunstar reading starts afresh;</item>
/// <item>a Sunstar control byte pyembroidery does not know ends its reading; here it refuses the
/// file, since nothing else in a DAT tells it from another format;</item>
/// <item>both layouts have to finish with their end record rather than run out.</item>
/// </list>
/// </remarks>
public static class EmbroideryDatReader {

  public static EmbroideryDatFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("DAT file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static EmbroideryDatFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static EmbroideryDatFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static EmbroideryDatFile FromSpan(ReadOnlySpan<byte> data)
    => TryRead(data, out var file, out var problem) ? file! : throw new InvalidDataException(problem);

  /// <summary>Reads a file as Barudan, then as Sunstar, saying why neither worked if neither did.</summary>
  internal static bool TryRead(ReadOnlySpan<byte> data, out EmbroideryDatFile? file, out string problem)
    => TryRead(data, out file, out problem, out _);

  private static bool TryRead(ReadOnlySpan<byte> data, out EmbroideryDatFile? file, out string problem, out int trailing) {
    file = null;
    trailing = 0;
    string barudanProblem;
    try {
      var stitches = U01Reader.ReadRecords(data, out var ended, requireHighBit: true);
      if (!ended)
        barudanProblem = "its records are truncated: they run out before an end record";
      else if (!EmbroideryRenderer.Sews(stitches))
        barudanProblem = "it carries no stitches";
      else {
        file = new EmbroideryDatFile { Variant = EmbroideryDatVariant.Barudan, Stitches = stitches };
        problem = string.Empty;
        return true;
      }
    } catch (InvalidDataException error) {
      barudanProblem = error.Message;
    }

    var sunstarProblem = _ReadSunstar(data, out var sunstar, out trailing);
    if (sunstarProblem == null) {
      file = new EmbroideryDatFile { Variant = EmbroideryDatVariant.Sunstar, Stitches = sunstar! };
      problem = string.Empty;
      return true;
    }

    problem = $"Not a Barudan or Sunstar DAT. As Barudan, {barudanProblem}. As Sunstar, {sunstarProblem}.";
    return false;
  }

  /// <summary>Whether the bytes are a DAT: all of them parse, or a prefix holds at least eight Barudan records.</summary>
  /// <remarks>
  /// A detection peek of 64 bytes cannot reach a Sunstar file's records, so Sunstar is recognised
  /// only from the whole file. A Barudan file is recognised from its prefix: 21 records in a row
  /// with bit 7 set and a known function are not something another format produces by chance.
  /// <para/>
  /// A whole file is held to more than the reader holds it to: a Barudan one to at least eight
  /// records before its end, a Sunstar one, whose only structure is a control byte in every third
  /// position, to at least eight stitches and no more than eight records' worth of bytes after the
  /// end record.
  /// </remarks>
  internal static bool Recognises(ReadOnlySpan<byte> data) {
    if (TryRead(data, out var file, out _, out var trailing))
      return file!.Variant == EmbroideryDatVariant.Barudan
        ? file.Stitches.Count > _MinimumRecords
        : (trailing <= 24 && file.Stitches.Count(static s => s.Command == EmbroideryCommand.Stitch) >= _SunstarMinimumStitches);

    var records = data.Length / 3;
    if (records < _MinimumRecords || data.Length > 4096)
      return false;

    for (var i = 0; i < records; ++i) {
      var control = data[i * 3];
      if ((control & 0x80) == 0 || (control & 0x1F) > U01Reader.EndFunction)
        return false;
      if ((control & 0x1F) == U01Reader.EndFunction)
        return i > 0;
    }

    return true;
  }

  private const int _SunstarMinimumStitches = 8;

  /// <summary>How many Barudan records in a row it takes to claim a file.</summary>
  private const int _MinimumRecords = 8;

  /// <summary>pyembroidery's <c>read_sunstar_dat_stitches</c> from offset 0x100; null when it worked, else why not.</summary>
  private static string? _ReadSunstar(ReadOnlySpan<byte> data, out List<EmbroideryStitch>? result, out int trailing) {
    result = null;
    trailing = 0;
    if (data.Length < EmbroideryDatFile.SunstarHeaderSize)
      return $"the file is shorter than the {EmbroideryDatFile.SunstarHeaderSize}-byte header";

    var records = data[EmbroideryDatFile.SunstarHeaderSize..];
    var stitches = new List<EmbroideryStitch>();
    var x = 0;
    var y = 0;
    var ended = false;

    void Add(EmbroideryCommand command, int dx, int dy) {
      x += dx;
      y += dy;
      stitches.Add(new(x, y, command));
    }

    for (var at = 0; at + 3 <= records.Length && !ended; at += 3) {
      var dx = records[at] & 0x7F;
      var dy = records[at + 1] & 0x7F;
      if ((records[at] & 0x80) != 0)
        dx = -dx;
      if ((records[at + 1] & 0x80) == 0)
        dy = -dy;

      var moves = dx != 0 || dy != 0;
      switch (records[at + 2]) {
        case 0x07 or 0x84:
          // 0x84 is the "initialised" record some files start with; pyembroidery sews it.
          Add(EmbroideryCommand.Stitch, dx, dy);
          break;
        case 0x04:
          Add(EmbroideryCommand.Jump, dx, dy);
          break;
        case 0x80:
          Add(EmbroideryCommand.Trim, 0, 0);
          if (moves)
            Add(EmbroideryCommand.Jump, dx, dy);
          break;
        case 0x87:
          Add(EmbroideryCommand.ColorChange, 0, 0);
          if (moves)
            Add(EmbroideryCommand.Jump, dx, dy);
          break;
        case 0x00:
          ended = true;
          trailing = records.Length - at - 3;
          break;
        default:
          return $"record {at / 3} has the unknown control byte 0x{records[at + 2]:X2}";
      }
    }

    if (!ended)
      return "its records are truncated: they run out before an end record";

    Add(EmbroideryCommand.End, 0, 0);
    if (!EmbroideryRenderer.Sews(stitches))
      return "it carries no stitches";

    result = stitches;
    return null;
  }
}
