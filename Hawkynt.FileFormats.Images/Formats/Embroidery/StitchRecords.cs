using System;
using System.Collections.Generic;
using FileFormat.Dst;

namespace FileFormat.Embroidery;

/// <summary>The stitch record encodings several formats share, each decoded as pyembroidery decodes it.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1 (MIT, see THIRD-PARTY-NOTICE.pyembroidery.txt):
/// <c>DstReader.dst_read_stitches</c>, <c>DszReader.z_stitch_encoding_read</c>,
/// <c>DsbReader.b_stitch_encoding_read</c> and <c>ExpReader.read_exp_stitches</c>. Like their
/// sources they stop at the first record they cannot classify, or at the end of the data, and end
/// the list there. Bit positions, masks and control values are copied exactly.
/// </remarks>
internal static class StitchRecords {

  /// <summary>
  /// Tajima three-byte balanced-ternary records, as in DST, TAP and EXY: the
  /// <c>dst_read_stitches</c> loop followed by <c>interpolate_trims(3, None, True)</c>.
  /// </summary>
  /// <remarks>
  /// Unlike <see cref="DstReader.ReadRecords"/>, which refuses a record without DST's two set bits
  /// and a list without an end record, this is as lenient as pyembroidery: TAP files from Wilcom
  /// begin with all-zero records, and that is still the design.
  /// </remarks>
  public static List<EmbroideryStitch> ReadTajima(ReadOnlySpan<byte> data) {
    var stitches = new List<DstStitch>(data.Length / 3 + 1);
    long x = 0, y = 0;
    var sequinMode = false;

    for (var at = 0; at + 3 <= data.Length; at += 3) {
      var b0 = data[at];
      var b1 = data[at + 1];
      var b2 = data[at + 2];
      if ((b2 & 0b1111_0011) == 0b1111_0011)
        break;

      x += DstReader.DecodeDx(b0, b1, b2);
      y += DstReader.DecodeDy(b0, b1, b2);
      _CheckRange(x, y);

      DstCommand command;
      if ((b2 & 0b1100_0011) == 0b1100_0011)
        command = DstCommand.ColorChange;
      else if ((b2 & 0b0100_0011) == 0b0100_0011) {
        command = DstCommand.SequinMode;
        sequinMode = !sequinMode;
      } else if ((b2 & 0b1000_0011) == 0b1000_0011)
        command = sequinMode ? DstCommand.SequinEject : DstCommand.Jump;
      else
        command = DstCommand.Stitch;

      stitches.Add(new((int)x, (int)y, command));
    }

    stitches.Add(new((int)x, (int)y, DstCommand.End));
    DstReader.InterpolateTrims(stitches);

    var result = new List<EmbroideryStitch>(stitches.Count);
    foreach (var stitch in stitches)
      result.Add(new(stitch.X, stitch.Y, (EmbroideryCommand)(int)stitch.Command));

    return result;
  }

  /// <summary>
  /// ZSK's three-byte "Z" records, <c>y, x, control</c>, as in DSZ, FXY and Gold Thread GT.
  /// </summary>
  public static List<EmbroideryStitch> ReadZ(ReadOnlySpan<byte> data) {
    var output = new StitchListBuilder();
    for (var at = 0; at + 3 <= data.Length; at += 3) {
      long y = -data[at];
      long x = data[at + 1];
      var control = data[at + 2];
      if ((control & 0x40) != 0)
        x = -x;
      if ((control & 0x20) != 0)
        y = -y;

      if ((control & 0b1_1111) == 0) {
        output.Stitch(x, y);
        continue;
      }

      if ((control & 0b1_1111) == 1) {
        output.Move(x, y);
        continue;
      }

      if (control == 0x82) {
        output.Stop();
        continue;
      }

      if (control == 0x9B) {
        output.Trim();
        continue;
      }

      if (control is >= 0x83 and <= 0x9A) {
        output.NeedleChange((control - 0x83) >> 1);
        continue;
      }

      break;
    }

    output.End();
    return output.Stitches;
  }

  /// <summary>ZSK's three-byte "B" records, <c>control, y, x</c>, as in DSB.</summary>
  /// <remarks>
  /// pyembroidery tests the control byte whole: <c>0xE7</c> trim, <c>0xE8</c> stop,
  /// <c>0xE9</c>–<c>0xF7</c> needles, <c>0xF8</c> end. Those are the low five bits 7, 8, 9–23 and 24
  /// with both sign bits set, and the sign bits mean nothing on a record that does not move. The
  /// files ending <c>-me.dsb</c> in the EmbroidePy samples write the same controls with the sign
  /// bits clear (<c>0x89</c>–<c>0x8F</c>, <c>0x98</c>) and pyembroidery stops at the first of them,
  /// keeping 7–18 of some 250 entries; read by the low five bits they draw the same design as the
  /// DSZ of the same name. So this reads them by the low five bits. A low-five value of 2, seen only
  /// in those files, is read as a move. That one is a hypothesis: a move is the reading under which
  /// those files and their DSZ twins agree, and nothing else documents it.
  /// </remarks>
  public static List<EmbroideryStitch> ReadB(ReadOnlySpan<byte> data) {
    var output = new StitchListBuilder();
    for (var at = 0; at + 3 <= data.Length; at += 3) {
      var control = data[at];
      long y = -data[at + 1];
      long x = data[at + 2];
      if ((control & 0x40) != 0)
        y = -y;
      if ((control & 0x20) != 0)
        x = -x;

      var low = control & 0b1_1111;
      switch (low) {
        case 0:
          output.Stitch(x, y);
          continue;
        case 1 or 2:
          output.Move(x, y);
          continue;
        case 0x18:
          goto end;
        case 7:
          output.Trim();
          continue;
        case 8:
          output.Stop();
          continue;
        case >= 9 and < 0x18:
          output.NeedleChange(low - 8);
          continue;
        default:
          goto end;
      }
    }

  end:
    output.End();
    return output.Stitches;
  }

  /// <summary>Melco's two-byte "expanded" records with <c>0x80</c> escapes, as in EXP and Data Stitch STX.</summary>
  public static List<EmbroideryStitch> ReadExpanded(ReadOnlySpan<byte> data) {
    var output = new StitchListBuilder();
    var at = 0;
    while (at + 2 <= data.Length) {
      var b0 = data[at];
      var b1 = data[at + 1];
      at += 2;
      if (b0 != 0x80) {
        output.Stitch((sbyte)b0, -(sbyte)b1);
        continue;
      }

      var control = b1;
      if (at + 2 > data.Length)
        break;

      long x = (sbyte)data[at];
      long y = -(sbyte)data[at + 1];
      at += 2;
      if (control == 0x80) {
        output.Trim();
        continue;
      }

      if (control == 0x02) {
        output.Stitch(x, y);
        continue;
      }

      if (control == 0x04) {
        output.Move(x, y);
        continue;
      }

      if (control == 0x01) {
        output.ColorChange();
        if (x != 0 || y != 0)
          output.Move(x, y);
        continue;
      }

      break;
    }

    output.End();
    return output.Stitches;
  }

  private static void _CheckRange(long x, long y) {
    if (x is < int.MinValue or > int.MaxValue || y is < int.MinValue or > int.MaxValue)
      throw new System.IO.InvalidDataException("Stitch coordinates overflow the supported integer range.");
  }
}
