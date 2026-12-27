using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Embroidery;

namespace FileFormat.Exp;

/// <summary>Reads a Melco Expanded (EXP) embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1 <c>ExpReader.py</c> (MIT, see THIRD-PARTY-NOTICE.pyembroidery.txt),
/// so that the stitch list agrees with pyembroidery's entry for entry. Where pyembroidery stops
/// quietly (an odd trailing byte, an unknown escape) this reader refuses the file.
/// </remarks>
public static class ExpReader {

  /// <summary>The widest design the reader accepts: one metre.</summary>
  public const int MaximumExtent = 10_000;

  public static ExpFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("EXP file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static ExpFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static ExpFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static ExpFile FromSpan(ReadOnlySpan<byte> data) {
    var stitches = ReadStitches(data);
    if (!EmbroideryCanvas.Sews(stitches))
      throw new InvalidDataException("EXP carries no stitches.");

    // Without a header, the size of the design is the one thing that tells EXP records from other
    // bytes: no machine sews a design larger than a metre.
    var (minX, minY, maxX, maxY) = EmbroideryCanvas.Frame(stitches);
    if (maxX - minX > MaximumExtent || maxY - minY > MaximumExtent)
      throw new InvalidDataException($"EXP design would be {maxX - minX + 1}x{maxY - minY + 1} units (0.1 mm), larger than any hoop: not EXP records.");

    return new ExpFile { Stitches = stitches };
  }

  /// <summary>Openings of files that are certainly not EXP even though their bytes decode as records.</summary>
  /// <remarks>
  /// EXP has no header, so a small file of another kind can decode as a short, plausible design. These
  /// are the magic numbers of the files most likely to arrive under the name by mistake; an EXP
  /// opening with one of them would have to start with that exact run of stitches.
  /// </remarks>
  private static readonly byte[][] _ForeignOpenings = [
    [0xFF, 0xD8, 0xFF],                                  // JPEG
    [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A], // PNG
    "GIF8"u8.ToArray(), "II*\0"u8.ToArray(), "MM\0*"u8.ToArray(), "RIFF"u8.ToArray(),
    "PK\u0003\u0004"u8.ToArray(), "%PDF"u8.ToArray(), "#PES"u8.ToArray(), "#PEC"u8.ToArray(),
    "%vsm%"u8.ToArray(), "%Vp4%"u8.ToArray(), "LA:"u8.ToArray(),
  ];

  private static bool _OpensAsAnotherFormat(ReadOnlySpan<byte> data) {
    foreach (var opening in _ForeignOpenings)
      if (data.StartsWith(opening))
        return true;

    // A Windows bitmap: "BM" and the file's own length.
    return data.Length >= 6 && data[0] == (byte)'B' && data[1] == (byte)'M'
           && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[2..]) == (uint)data.Length;
  }

  /// <summary>Decodes Melco expanded records, the stitch block of EXP and of Data Stitch STX.</summary>
  /// <param name="data">The records.</param>
  /// <param name="lenient">
  /// Read as pyembroidery's <c>read_exp_stitches</c> does for a record block inside another
  /// container: stop without complaint at a cut record or an escape the format does not define,
  /// and skip the checks that tell a headerless EXP file from other bytes.
  /// </param>
  internal static List<EmbroideryStitch> ReadStitches(ReadOnlySpan<byte> data, bool lenient = false) {
    if (!lenient && (data.Length & 1) != 0)
      throw new InvalidDataException("EXP is cut inside a record: its length is odd.");
    if (!lenient && _OpensAsAnotherFormat(data))
      throw new InvalidDataException("Not EXP: the file opens with another format's signature.");

    var stitches = new List<EmbroideryStitch>(data.Length / 2 + 1);
    var x = 0L;
    var y = 0L;
    for (var at = 0; at + 1 < data.Length; at += 2) {
      if (data[at] != 0x80) {
        x += (sbyte)data[at];
        y -= (sbyte)data[at + 1];
        stitches.Add(new(x, y, EmbroideryCommand.Stitch));
        continue;
      }

      var control = data[at + 1];
      at += 2;
      if (at + 1 >= data.Length) {
        if (lenient)
          break;
        throw new InvalidDataException($"EXP escape 80 {control:X2} at the end of the file has no move.");
      }

      var dx = (sbyte)data[at];
      var dy = -(sbyte)data[at + 1];
      switch (control) {
        case 0x80:
          stitches.Add(new(x, y, EmbroideryCommand.Trim));
          break;
        case 0x02:
          x += dx;
          y += dy;
          stitches.Add(new(x, y, EmbroideryCommand.Stitch));
          break;
        case 0x04:
          x += dx;
          y += dy;
          stitches.Add(new(x, y, EmbroideryCommand.Jump));
          break;
        case 0x01:
          stitches.Add(new(x, y, EmbroideryCommand.ColorChange));
          if (dx != 0 || dy != 0) {
            x += dx;
            y += dy;
            stitches.Add(new(x, y, EmbroideryCommand.Jump));
          }

          break;
        default:
          if (lenient)
            goto end;
          throw new InvalidDataException($"EXP escape 80 {control:X2} at byte {at - 2} is not one the format defines.");
      }
    }

  end:

    stitches.Add(new(x, y, EmbroideryCommand.End));
    return stitches;
  }

  /// <summary>Whether the bytes are plausibly EXP records; the format has no magic.</summary>
  /// <remarks>
  /// The bytes may be the first few of a file, so a record cut at their end is left out. Plain
  /// stitch records are any byte pairs at all, so a jump (<c>80 02</c> or <c>80 04</c>) must be
  /// among the first four records: every EXP seen (real files and pyembroidery's) jumps to its
  /// start there, and headerless pictures and fonts of other formats would otherwise read as stitches.
  /// </remarks>
  internal static bool LooksLikeRecords(ReadOnlySpan<byte> data) {
    var whole = 0;
    var records = 0;
    var jumpsEarly = false;
    while (whole + 2 <= data.Length) {
      var size = data[whole] == 0x80 ? 4 : 2;
      if (whole + size > data.Length)
        break;
      if (size == 4 && records < 4 && data[whole + 1] is 0x02 or 0x04)
        jumpsEarly = true;
      whole += size;
      ++records;
    }

    if (records < 4 || !jumpsEarly)
      return false;

    try {
      FromSpan(data[..whole]);
      return true;
    } catch (InvalidDataException) {
      return false;
    }
  }
}
