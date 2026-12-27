using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Dst;

namespace FileFormat.Hus;

/// <summary>
/// The three parallel streams HUS and VIP keep a design in: one attribute byte, one X byte and one
/// Y byte per record, each stream compressed on its own.
/// </summary>
/// <remarks>
/// Converted from pyembroidery's <c>HusReader.py</c> (MIT). Every record moves relatively by a signed
/// byte per axis, Y stored pointing up. The attribute says what happens on arriving:
/// <c>0x80</c> stitch, <c>0x81</c> jump, <c>0x84</c> colour change, <c>0x88</c> trim (after moving,
/// if the record moves) and <c>0x90</c> the end. Any other attribute ends the design too, as it does
/// in pyembroidery.
/// </remarks>
internal static class HusStitchStreams {

  public const byte Stitch = 0x80;
  public const byte Jump = 0x81;
  public const byte ColorChange = 0x84;
  public const byte Trim = 0x88;
  public const byte End = 0x90;

  /// <summary>The longest move one record makes along either axis.</summary>
  public const int MaximumStep = 127;

  /// <summary>The most records a file may state; far beyond any machine's memory, and a bound on what is allocated.</summary>
  public const int MaximumRecords = 1 << 22;

  /// <summary>Expands the three streams and reads the records into the stitch model.</summary>
  public static List<DstStitch> Decode(ReadOnlySpan<byte> attributes, ReadOnlySpan<byte> xs, ReadOnlySpan<byte> ys, int recordCount, string format) {
    if (recordCount is < 0 or > MaximumRecords)
      throw new InvalidDataException($"{format} states {recordCount} stitch records.");

    return Replay(
      HusCompression.Expand(attributes, recordCount),
      HusCompression.Expand(xs, recordCount),
      HusCompression.Expand(ys, recordCount));
  }

  /// <summary>Reads expanded streams into the stitch model, as many records as all three hold.</summary>
  public static List<DstStitch> Replay(byte[] a, byte[] x, byte[] y) {
    var count = Math.Min(a.Length, Math.Min(x.Length, y.Length));
    var stitches = new List<DstStitch>(count + 1);
    var atX = 0;
    var atY = 0;
    for (var i = 0; i < count; ++i) {
      var command = a[i];
      if (command is not (Stitch or Jump or ColorChange or Trim))
        break;

      var dx = (sbyte)x[i];
      var dy = -(sbyte)y[i];
      atX += dx;
      atY += dy;
      switch (command) {
        case Stitch:
          stitches.Add(new(atX, atY, DstCommand.Stitch));
          break;
        case Jump:
          stitches.Add(new(atX, atY, DstCommand.Jump));
          break;
        case ColorChange:
          stitches.Add(new(atX, atY, DstCommand.ColorChange));
          break;
        default:
          if (dx != 0 || dy != 0)
            stitches.Add(new(atX, atY, DstCommand.Jump));
          stitches.Add(new(atX, atY, DstCommand.Trim));
          break;
      }
    }

    stitches.Add(new(atX, atY, DstCommand.End));
    return stitches;
  }

  /// <summary>Encodes a stitch list as the three uncompressed streams, an end record last.</summary>
  /// <exception cref="ArgumentException">The list holds a command the format cannot store.</exception>
  public static (byte[] Attributes, byte[] Xs, byte[] Ys) Encode(IReadOnlyList<DstStitch> stitches, string format) {
    var attributes = new List<byte>();
    var xs = new List<byte>();
    var ys = new List<byte>();
    var atX = 0L;
    var atY = 0L;

    void Record(byte attribute, int dx, int dy) {
      attributes.Add(attribute);
      xs.Add((byte)(sbyte)dx);
      ys.Add((byte)(sbyte)-dy);
      atX += dx;
      atY += dy;
    }

    // Moves there by jumps, all but the last part of the move, and lets the caller write the last.
    (int Dx, int Dy) ApproachBy(DstStitch target) {
      var steps = StitchPicture.Steps(target.X - atX, target.Y - atY, MaximumStep);
      for (var i = 0; i < steps.Count - 1; ++i)
        Record(Jump, steps[i].Dx, steps[i].Dy);
      return steps[^1];
    }

    var ended = false;
    foreach (var stitch in stitches) {
      switch (stitch.Command) {
        case DstCommand.Stitch:
          foreach (var (dx, dy) in StitchPicture.Steps(stitch.X - atX, stitch.Y - atY, MaximumStep))
            Record(Stitch, dx, dy);
          break;
        case DstCommand.Jump:
          foreach (var (dx, dy) in StitchPicture.Steps(stitch.X - atX, stitch.Y - atY, MaximumStep))
            Record(Jump, dx, dy);
          break;
        case DstCommand.Trim: {
          var (dx, dy) = ApproachBy(stitch);
          Record(Trim, dx, dy);
          break;
        }
        case DstCommand.ColorChange: {
          var (dx, dy) = ApproachBy(stitch);
          Record(ColorChange, dx, dy);
          break;
        }
        case DstCommand.End: {
          if (stitch.X != atX || stitch.Y != atY)
            foreach (var (dx, dy) in StitchPicture.Steps(stitch.X - atX, stitch.Y - atY, MaximumStep))
              Record(Jump, dx, dy);
          Record(End, 0, 0);
          ended = true;
          break;
        }
        default:
          throw new ArgumentException($"{format} has no record for a {stitch.Command} command.", nameof(stitches));
      }

      if (ended)
        break;
    }

    if (!ended)
      Record(End, 0, 0);

    if (attributes.Count > MaximumRecords)
      throw new ArgumentException($"{format} cannot hold {attributes.Count} records.", nameof(stitches));

    return ([.. attributes], [.. xs], [.. ys]);
  }

  /// <summary>The header extents: furthest right, up, left and down that the records reach, Y up.</summary>
  public static (short PositiveX, short PositiveY, short NegativeX, short NegativeY) Extents(IReadOnlyList<DstStitch> readBack) {
    if (readBack.Count == 0)
      return (0, 0, 0, 0);

    int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
    foreach (var s in readBack) {
      minX = Math.Min(minX, s.X);
      minY = Math.Min(minY, s.Y);
      maxX = Math.Max(maxX, s.X);
      maxY = Math.Max(maxY, s.Y);
    }

    return (_Short(maxX), _Short(-minY), _Short(minX), _Short(-maxY));
  }

  private static short _Short(int value)
    => value is < short.MinValue or > short.MaxValue
      ? throw new ArgumentException("The design reaches further than the header's 16-bit extents can state.")
      : (short)value;

  /// <summary>The canvas a header's extents describe, the origin included, as <see cref="StitchPicture.Frame"/> draws it.</summary>
  public static (long Width, long Height) FrameOf(short positiveX, short positiveY, short negativeX, short negativeY) {
    // Y up in the header; down on the canvas.
    long maxX = Math.Max(0, (int)positiveX), minX = Math.Min(0, (int)negativeX);
    long maxY = Math.Max(0, -negativeY), minY = Math.Min(0, -positiveY);
    return (maxX - minX + 1, maxY - minY + 1);
  }
}
