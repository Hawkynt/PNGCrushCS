using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Dst;

namespace FileFormat.Ksm;

/// <summary>Reads Pfaff KSM embroidery files.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>KsmReader.py</c> (MIT), whose stitch list it reproduces entry for
/// entry. A record's move is made before its command: as a jump while trimmed, as a stitch otherwise.
/// Command 0x07, 0x13 or 0x1D trims (after the first stitch) and holds the needle up; 0x17–0x19 and
/// 0x1B let it sew again; 0x0B–0x12 select needle 1–8 and hold it up; 0x05 stops; 0x08 and every
/// command not listed end the design.
/// </remarks>
public static class KsmReader {

  public static KsmFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("KSM file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static KsmFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static KsmFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>A header of spaces and zeros, then at least one record.</summary>
  internal static bool LooksLikeHeader(ReadOnlySpan<byte> data)
    => data.Length >= KsmFile.HeaderSize + 3 && IsBlank(data[..KsmFile.HeaderSize]);

  /// <summary>Whether every byte is a space or a zero.</summary>
  internal static bool IsBlank(ReadOnlySpan<byte> data) {
    foreach (var b in data)
      if (b is not (0x20 or 0x00))
        return false;

    return true;
  }

  public static KsmFile FromSpan(ReadOnlySpan<byte> data) {
    if (!LooksLikeHeader(data))
      throw new InvalidDataException("Not a KSM: the file does not start with a 512-byte header of spaces and zeros.");

    var stitches = new List<DstStitch>();
    var needles = new List<int>();
    var trimmed = false;
    var stitchedYet = false;
    var x = 0;
    var y = 0;

    for (var at = KsmFile.HeaderSize; at + 3 <= data.Length; at += 3) {
      int dy = -data[at];
      int dx = data[at + 1];
      var control = data[at + 2];
      if ((control & 0x40) != 0)
        dx = -dx;
      if ((control & 0x20) != 0)
        dy = -dy;

      control &= 0x1F;
      if (dx != 0 || dy != 0) {
        x += dx;
        y += dy;
        if (trimmed) {
          stitches.Add(new(x, y, DstCommand.Jump));
        } else {
          stitches.Add(new(x, y, DstCommand.Stitch));
          stitchedYet = true;
        }
      }

      if (control == 0x00)
        continue;

      if (control is 0x07 or 0x13 or 0x1D) {
        if (stitchedYet)
          stitches.Add(new(x, y, DstCommand.Trim));
        trimmed = true;
        continue;
      }

      if (control is >= 0x17 and <= 0x19 or 0x1B) {
        trimmed = false;
        continue;
      }

      if (control is >= 0x0B and <= 0x12) {
        needles.Add(control - 0x0A);
        stitches.Add(new(x, y, DstCommand.NeedleSet));
        trimmed = true;
        continue;
      }

      if (control == 0x05) {
        stitches.Add(new(x, y, DstCommand.Stop));
        continue;
      }

      break;
    }

    stitches.Add(new(x, y, DstCommand.End));
    if (!DstRenderer.Sews(stitches))
      throw new InvalidDataException("KSM carries no stitches.");

    StitchPicture.RequireDrawable(stitches, "KSM");
    return new KsmFile { Stitches = stitches, Needles = needles };
  }
}
