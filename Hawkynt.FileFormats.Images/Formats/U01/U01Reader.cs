using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.MachineEmbroidery;

namespace FileFormat.U01;

/// <summary>Reads the stitches out of a Barudan U01 embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>U01Reader.py</c> (MIT, see THIRD-PARTY-NOTICE.pyembroidery.txt),
/// so the stitch list read here is the one pyembroidery reads from the same bytes. It is stricter
/// where pyembroidery would turn a broken file into a plausible design: the header has to open with
/// its ASCII-zero filler, and the records have to finish with an end function rather than run out.
/// The records are shared with Barudan DAT, whose reader calls <see cref="ReadRecords"/>.
/// </remarks>
public static class U01Reader {

  /// <summary>The function that ends the design.</summary>
  internal const int EndFunction = 0x18;

  public static U01File FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("U01 file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static U01File FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static U01File FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static U01File FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < U01File.HeaderSize)
      throw new InvalidDataException($"Data too small for the {U01File.HeaderSize}-byte U01 header.");
    if (!HasFiller(data))
      throw new InvalidDataException("Not a U01: the header does not open with 128 ASCII zeros.");

    var stitches = ReadRecords(data[U01File.HeaderSize..], out var ended);
    if (!ended)
      throw new InvalidDataException("U01 records are truncated: they run out before an end record.");
    if (!EmbroideryRenderer.Sews(stitches))
      throw new InvalidDataException("U01 carries no stitches.");

    var header = data[U01File.FillerSize..U01File.HeaderSize];
    return new U01File {
      Stitches = stitches,
      StatedMinX = BinaryPrimitives.ReadInt16LittleEndian(header),
      StatedMinY = BinaryPrimitives.ReadInt16LittleEndian(header[2..]),
      StatedMaxX = BinaryPrimitives.ReadInt16LittleEndian(header[4..]),
      StatedMaxY = BinaryPrimitives.ReadInt16LittleEndian(header[6..]),
      StatedRecordCount = BinaryPrimitives.ReadInt32LittleEndian(header[12..]),
      StatedEndX = BinaryPrimitives.ReadInt16LittleEndian(header[16..]),
      StatedEndY = BinaryPrimitives.ReadInt16LittleEndian(header[18..]),
    };
  }

  /// <summary>Whether the bytes open with the filler: 128 ASCII zeros, or all of them if fewer are given.</summary>
  /// <remarks>At least 32 are required, so a short run of zeros in some other file does not count.</remarks>
  internal static bool HasFiller(ReadOnlySpan<byte> data) {
    var length = Math.Min(data.Length, U01File.FillerSize);
    if (length < 32)
      return false;

    foreach (var b in data[..length])
      if (b != (byte)'0')
        return false;

    return true;
  }

  /// <summary>Decodes three-byte records the way pyembroidery's <c>read_u01_stitches</c> does.</summary>
  /// <param name="records">The bytes from the first record on.</param>
  /// <param name="ended">Whether an end function (0x18) or an unknown one stopped the reading, rather than the data running out.</param>
  /// <param name="requireHighBit">Refuse a control byte without bit 7, as Barudan DAT does.</param>
  /// <returns>The stitch list with an end entry appended, as pyembroidery appends one.</returns>
  internal static List<EmbroideryStitch> ReadRecords(ReadOnlySpan<byte> records, out bool ended, bool requireHighBit = false) {
    var stitches = new List<EmbroideryStitch>();
    var x = 0;
    var y = 0;
    ended = false;

    void Add(EmbroideryCommand command, int dx, int dy, int needle = 0) {
      x += dx;
      y += dy;
      stitches.Add(new(x, y, command, needle));
    }

    for (var at = 0; at + 3 <= records.Length; at += 3) {
      var control = records[at];
      if (requireHighBit && (control & 0x80) == 0)
        throw new InvalidDataException($"Record {at / 3} lacks the control bit 7 every Barudan record carries.");

      var dy = -records[at + 1];
      var dx = (int)records[at + 2];
      if ((control & 0x20) != 0)
        dx = -dx;
      if ((control & 0x40) != 0)
        dy = -dy;

      var moves = dx != 0 || dy != 0;
      var function = control & 0x1F;
      switch (function) {
        case 0x00:
          Add(EmbroideryCommand.Stitch, dx, dy);
          continue;
        case 0x01:
          Add(EmbroideryCommand.Jump, dx, dy);
          continue;
        case 0x02 or 0x03 or 0x04 or 0x05: {
          Add(function <= 0x03 ? EmbroideryCommand.Fast : EmbroideryCommand.Slow, 0, 0);
          if (moves)
            Add((function & 1) == 0 ? EmbroideryCommand.Stitch : EmbroideryCommand.Jump, dx, dy);
          continue;
        }
        case 0x06 or 0x07:
          // T1 top-thread trim and T2 bobbin trim both read as a trim.
          Add(EmbroideryCommand.Trim, 0, 0);
          break;
        case 0x08:
          Add(EmbroideryCommand.Stop, 0, 0);
          break;
        case >= 0x09 and <= 0x17:
          Add(EmbroideryCommand.NeedleSet, 0, 0, function - 0x08);
          break;
        default:
          // 0x18 ends the design. pyembroidery stops at anything else too, which includes the
          // 0x2B postfix some machines append; neither is read further.
          ended = true;
          break;
      }

      if (ended)
        break;

      if (moves)
        Add(EmbroideryCommand.Jump, dx, dy);
    }

    Add(EmbroideryCommand.End, 0, 0);
    return stitches;
  }
}
