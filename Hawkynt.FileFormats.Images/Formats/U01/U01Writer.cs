using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.MachineEmbroidery;

namespace FileFormat.U01;

/// <summary>Writes a Barudan U01 embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>U01Writer.py</c> (MIT, see THIRD-PARTY-NOTICE.pyembroidery.txt):
/// the header fields and their order, the control-byte sign convention and the function numbers.
/// Where pyembroidery relies on its encoder to have split long moves and to have placed thread
/// changes, this writer does both itself: a move longer than one record allows becomes several
/// records of the same kind, so a long stitch is still sewn all the way; a command away from the
/// needle is reached by a jump first; a speed change gets a record of its own instead of riding on
/// the next stitch, which reads back identically and keeps a zero-length stitch after it; and a
/// colour change selects the next needle in turn.
/// </remarks>
public static class U01Writer {

  public static byte[] ToBytes(U01File file) {
    ArgumentNullException.ThrowIfNull(file);
    var stitches = file.Stitches;
    if (!EmbroideryRenderer.Sews(stitches))
      throw new ArgumentException("U01 design carries no stitches.", nameof(file));

    using var records = new MemoryStream();
    var x = 0;
    var y = 0;
    var needle = 1;
    var minX = int.MaxValue;
    var minY = int.MaxValue;
    var maxX = int.MinValue;
    var maxY = int.MinValue;
    var last = (X: 0, Y: 0);

    void Record(int function, int dx, int dy) {
      var control = 0x80 | function;
      if (dy >= 0)
        control |= 0x40;
      if (dx <= 0)
        control |= 0x20;
      records.WriteByte((byte)control);
      records.WriteByte((byte)Math.Abs(dy));
      records.WriteByte((byte)Math.Abs(dx));
    }

    void MoveTo(int function, int toX, int toY) {
      // Every step but the last is as long as a record allows along the longer axis.
      while (true) {
        var dx = Math.Clamp(toX - x, -U01File.MaximumStep, U01File.MaximumStep);
        var dy = Math.Clamp(toY - y, -U01File.MaximumStep, U01File.MaximumStep);
        Record(function, dx, dy);
        x += dx;
        y += dy;
        if (x == toX && y == toY)
          return;
      }
    }

    void Reach(int toX, int toY) {
      if (toX != x || toY != y)
        MoveTo(0x01, toX, toY);
    }

    foreach (var entry in stitches) {
      var stitch = (X: EmbroideryRenderer.Unit(entry.X), Y: EmbroideryRenderer.Unit(entry.Y), entry.Command, entry.Needle);
      if (stitch.Command != EmbroideryCommand.End) {
        minX = Math.Min(minX, stitch.X);
        minY = Math.Min(minY, stitch.Y);
        maxX = Math.Max(maxX, stitch.X);
        maxY = Math.Max(maxY, stitch.Y);
      }

      last = (stitch.X, stitch.Y);
      switch (stitch.Command) {
        case EmbroideryCommand.Stitch:
          MoveTo(0x00, stitch.X, stitch.Y);
          break;
        case EmbroideryCommand.Jump:
          Reach(stitch.X, stitch.Y);
          break;
        case EmbroideryCommand.Fast:
          Reach(stitch.X, stitch.Y);
          Record(0x02, 0, 0);
          break;
        case EmbroideryCommand.Slow:
          Reach(stitch.X, stitch.Y);
          Record(0x04, 0, 0);
          break;
        case EmbroideryCommand.Trim:
          Reach(stitch.X, stitch.Y);
          Record(0x07, 0, 0);
          break;
        case EmbroideryCommand.Stop:
          Reach(stitch.X, stitch.Y);
          Record(0x08, 0, 0);
          break;
        case EmbroideryCommand.NeedleSet:
          if (stitch.Needle is < 1 or > U01File.MaximumNeedle)
            throw new ArgumentException($"U01 selects needles 1 to {U01File.MaximumNeedle}; the design asks for needle {stitch.Needle}.", nameof(file));
          Reach(stitch.X, stitch.Y);
          Record(0x08 + stitch.Needle, 0, 0);
          needle = stitch.Needle;
          break;
        case EmbroideryCommand.ColorChange:
          Reach(stitch.X, stitch.Y);
          needle = needle % U01File.MaximumNeedle + 1;
          Record(0x08 + needle, 0, 0);
          break;
        case EmbroideryCommand.End:
          break;
        default:
          throw new ArgumentException($"U01 has no record for {stitch.Command}.", nameof(file));
      }

      if (stitch.Command == EmbroideryCommand.End)
        break;
    }

    Record(U01Reader.EndFunction, 0, 0);

    foreach (var value in (ReadOnlySpan<int>)[minX, -maxY, maxX, -minY, last.X, -last.Y])
      if (value is < short.MinValue or > short.MaxValue)
        throw new ArgumentException("U01 header states extents in 16 bits; the design reaches further.", nameof(file));

    var output = new byte[U01File.HeaderSize + records.Length];
    output.AsSpan(0, U01File.FillerSize).Fill((byte)'0');
    var header = output.AsSpan(U01File.FillerSize, U01File.HeaderSize - U01File.FillerSize);
    BinaryPrimitives.WriteInt16LittleEndian(header, (short)minX);
    BinaryPrimitives.WriteInt16LittleEndian(header[2..], (short)-maxY);
    BinaryPrimitives.WriteInt16LittleEndian(header[4..], (short)maxX);
    BinaryPrimitives.WriteInt16LittleEndian(header[6..], (short)-minY);
    BinaryPrimitives.WriteInt32LittleEndian(header[12..], checked((int)(records.Length / 3) + 1));
    BinaryPrimitives.WriteInt16LittleEndian(header[16..], (short)last.X);
    BinaryPrimitives.WriteInt16LittleEndian(header[18..], (short)-last.Y);
    records.ToArray().CopyTo(output, U01File.HeaderSize);
    return output;
  }
}
