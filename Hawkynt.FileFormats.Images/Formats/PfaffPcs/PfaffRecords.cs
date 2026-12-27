using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Dst;

namespace FileFormat.PfaffPcs;

/// <summary>
/// The nine-byte absolute stitch records Pfaff's PCS, PCD, PCQ and PCM share, and how pyembroidery
/// reads them.
/// </summary>
/// <remarks>
/// Each record holds a 24-bit signed X and Y, each with a byte beside it, and a control byte. PCS
/// stores the side byte first and the coordinate little-endian; PCM stores the coordinate big-endian
/// and the side byte after it. The side byte of a coordinate is a fraction in every sample and is
/// ignored, as pyembroidery and libembroidery ignore it; the side byte of X in a colour-change record
/// says which colour follows. Control 0 sews to the point, bit 0 changes colour without moving and
/// bit 2 moves without sewing; anything else ends the design, as does the end of the file.
/// <para/>
/// Coordinates stay in the file's own unit, one sixth of a millimetre (pyembroidery scales them by
/// 5/3 into tenths), with Y turned to point down. Drawing them in that unit makes one pixel one
/// unit, which is what lets a picture written here come back pixel for pixel.
/// </remarks>
internal static class PfaffRecords {

  public const int RecordSize = 9;

  /// <summary>The control byte the samples use for a colour change.</summary>
  public const byte ColorChangeControl = 0x03;

  public const byte JumpControl = 0x04;

  /// <summary>The largest coordinate magnitude 24 signed bits hold.</summary>
  public const int MaximumCoordinate = (1 << 23) - 1;

  /// <summary>
  /// Reads records from <paramref name="at"/> to the end of the file. Returns the stitch list and,
  /// for each colour change, its colour byte.
  /// </summary>
  public static (List<DstStitch> Stitches, List<byte> Colors) Read(ReadOnlySpan<byte> data, int at, bool bigEndian, string format) {
    var stitches = new List<DstStitch>();
    var colors = new List<byte>();
    var x = 0;
    var y = 0;
    for (; at + RecordSize <= data.Length; at += RecordSize) {
      var record = data.Slice(at, RecordSize);
      int rawX, rawY;
      byte side;
      if (bigEndian) {
        rawX = _Signed24(record[0] << 16 | record[1] << 8 | record[2]);
        side = record[3];
        rawY = _Signed24(record[4] << 16 | record[5] << 8 | record[6]);
      } else {
        side = record[0];
        rawX = _Signed24(record[1] | record[2] << 8 | record[3] << 16);
        rawY = _Signed24(record[5] | record[6] << 8 | record[7] << 16);
      }

      var control = record[8];
      if (control == 0) {
        x = rawX;
        y = -rawY;
        stitches.Add(new(x, y, DstCommand.Stitch));
        continue;
      }

      if ((control & 0x01) != 0) {
        stitches.Add(new(x, y, DstCommand.ColorChange));
        colors.Add(side);
        continue;
      }

      if ((control & 0x04) != 0) {
        x = rawX;
        y = -rawY;
        stitches.Add(new(x, y, DstCommand.Jump));
        continue;
      }

      break;
    }

    stitches.Add(new(x, y, DstCommand.End));
    if (!DstRenderer.Sews(stitches))
      throw new InvalidDataException($"{format} carries no stitches.");

    StitchPicture.RequireDrawable(stitches, format);
    return (stitches, colors);
  }

  /// <summary>
  /// Encodes a stitch list as records: a colour change before the first stitch, as every sample opens
  /// with — unless the list already opens with one, as a list read from a file does — then one record
  /// per entry. Returns the records and their count.
  /// </summary>
  /// <param name="colorOf">The colour byte a change to block <c>n</c> records.</param>
  public static (byte[] Records, int Count) Write(IReadOnlyList<DstStitch> stitches, Func<int, byte> colorOf, bool bigEndian, string format) {
    var output = new List<byte>();
    var count = 0;
    var x = 0;
    var y = 0;

    void Record(int rx, int ry, byte side, byte control) {
      if (Math.Abs(rx) > MaximumCoordinate || Math.Abs(ry) > MaximumCoordinate)
        throw new ArgumentException($"{format} coordinates reach beyond 24 bits.", nameof(stitches));

      var yStored = -ry;
      if (bigEndian) {
        output.Add((byte)(rx >> 16)); output.Add((byte)(rx >> 8)); output.Add((byte)rx); output.Add(side);
        output.Add((byte)(yStored >> 16)); output.Add((byte)(yStored >> 8)); output.Add((byte)yStored); output.Add(0);
      } else {
        output.Add(side); output.Add((byte)rx); output.Add((byte)(rx >> 8)); output.Add((byte)(rx >> 16));
        output.Add(0); output.Add((byte)yStored); output.Add((byte)(yStored >> 8)); output.Add((byte)(yStored >> 16));
      }

      output.Add(control);
      ++count;
    }

    var block = 0;
    if (stitches.Count == 0 || stitches[0].Command != DstCommand.ColorChange)
      Record(0, 0, colorOf(0), ColorChangeControl);

    foreach (var stitch in stitches) {
      switch (stitch.Command) {
        case DstCommand.Stitch:
          x = stitch.X;
          y = stitch.Y;
          Record(x, y, 0, 0);
          break;
        case DstCommand.Jump:
          x = stitch.X;
          y = stitch.Y;
          Record(x, y, 0, JumpControl);
          break;
        case DstCommand.ColorChange:
          if (stitch.X != x || stitch.Y != y) {
            x = stitch.X;
            y = stitch.Y;
            Record(x, y, 0, JumpControl);
          }

          Record(0, 0, colorOf(++block), ColorChangeControl);
          break;
        case DstCommand.End:
          if (stitch.X != x || stitch.Y != y)
            Record(stitch.X, stitch.Y, 0, JumpControl);
          return ([.. output], count);
        default:
          throw new ArgumentException($"{format} has no record for a {stitch.Command} command.", nameof(stitches));
      }
    }

    return ([.. output], count);
  }

  /// <summary>How many colour changes a list makes.</summary>
  public static int ColorChanges(IReadOnlyList<DstStitch> stitches) {
    var changes = 0;
    foreach (var stitch in stitches)
      if (stitch.Command == DstCommand.ColorChange)
        ++changes;
    return changes;
  }

  private static int _Signed24(int value) => (value & 0x800000) != 0 ? value - 0x1000000 : value;
}
