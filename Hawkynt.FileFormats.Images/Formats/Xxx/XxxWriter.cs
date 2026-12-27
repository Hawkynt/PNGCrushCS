using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.MachineEmbroidery;

namespace FileFormat.Xxx;

/// <summary>Writes a Singer / Compucon XXX embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>XxxWriter.py</c> (MIT, see THIRD-PARTY-NOTICE.pyembroidery.txt):
/// its "header b" layout byte for byte, the escape records, the end escape <c>7F 7F 02 14</c> and
/// the palette block. Where pyembroidery relies on its encoder, this writer splits long moves into
/// records of the same kind (so a long stitch is still sewn), reaches a command's position with
/// jumps first (a colour-change escape's own distance is ignored on reading), and writes a stop as
/// a colour change, the only halt the format has. Speed changes and needle numbers have no record
/// and are left out; sequins are refused.
/// </remarks>
public static class XxxWriter {

  public static byte[] ToBytes(XxxFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!EmbroideryRenderer.Sews(file.Stitches))
      throw new ArgumentException("XXX design carries no stitches.", nameof(file));

    using var body = new MemoryStream();
    var x = 0;
    var y = 0;
    var records = 0;
    var minX = 0;
    var minY = 0;
    var maxX = 0;
    var maxY = 0;
    var started = false;

    void Escape(byte function, int dx, int dy) {
      body.Write([0x7F, function, (byte)(sbyte)dx, (byte)(sbyte)-dy]);
      ++records;
    }

    void MoveTo(bool sew, int toX, int toY) {
      while (toX != x || toY != y || sew) {
        var dx = Math.Clamp(toX - x, -XxxFile.MaximumStep, XxxFile.MaximumStep);
        var dy = Math.Clamp(toY - y, -XxxFile.MaximumStep, XxxFile.MaximumStep);
        if (sew) {
          body.Write([(byte)(sbyte)dx, (byte)(sbyte)-dy]);
          ++records;
        } else
          Escape(0x01, dx, dy);

        x += dx;
        y += dy;
        if (x == toX && y == toY)
          return;
      }
    }

    foreach (var entry in file.Stitches) {
      var stitch = (X: EmbroideryRenderer.Unit(entry.X), Y: EmbroideryRenderer.Unit(entry.Y), entry.Command);
      if (!started) {
        (minX, minY, maxX, maxY) = (stitch.X, stitch.Y, stitch.X, stitch.Y);
        started = true;
      }

      minX = Math.Min(minX, stitch.X);
      minY = Math.Min(minY, stitch.Y);
      maxX = Math.Max(maxX, stitch.X);
      maxY = Math.Max(maxY, stitch.Y);

      switch (stitch.Command) {
        case EmbroideryCommand.Stitch:
          MoveTo(true, stitch.X, stitch.Y);
          break;
        case EmbroideryCommand.Jump or EmbroideryCommand.Fast or EmbroideryCommand.Slow:
          MoveTo(false, stitch.X, stitch.Y);
          break;
        case EmbroideryCommand.Trim:
          MoveTo(false, stitch.X, stitch.Y);
          Escape(0x03, 0, 0);
          break;
        case EmbroideryCommand.ColorChange or EmbroideryCommand.Stop or EmbroideryCommand.NeedleSet:
          MoveTo(false, stitch.X, stitch.Y);
          Escape(0x08, 0, 0);
          break;
        case EmbroideryCommand.End:
          MoveTo(false, stitch.X, stitch.Y);
          break;
        default:
          throw new ArgumentException($"XXX has no record for {stitch.Command}.", nameof(file));
      }

      if (stitch.Command == EmbroideryCommand.End)
        break;
    }

    var width = maxX - minX;
    var height = maxY - minY;
    foreach (var value in (ReadOnlySpan<int>)[width, height, x, -y, -minX, maxY])
      if (value is < short.MinValue or > ushort.MaxValue)
        throw new ArgumentException("XXX states extents in 16 bits; the design reaches further.", nameof(file));

    var threads = file.Threads;
    if (threads.Count > ushort.MaxValue)
      throw new ArgumentException("XXX counts threads in 16 bits.", nameof(file));

    var stitchesEnd = XxxFile.HeaderSize + (int)body.Length;
    var paletteEntries = Math.Max(threads.Count, XxxFile.PaletteSize);
    var output = new byte[stitchesEnd + 4 + 2 + paletteEntries * 4 + 4 + 2];
    var header = output.AsSpan();
    BinaryPrimitives.WriteInt32LittleEndian(header[0x17..], records);
    BinaryPrimitives.WriteInt32LittleEndian(header[0x27..], threads.Count);
    BinaryPrimitives.WriteUInt16LittleEndian(header[0x2D..], (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(header[0x2F..], (ushort)height);
    BinaryPrimitives.WriteUInt16LittleEndian(header[0x31..], (ushort)x);
    BinaryPrimitives.WriteUInt16LittleEndian(header[0x33..], (ushort)-y);
    BinaryPrimitives.WriteUInt16LittleEndian(header[0x35..], (ushort)-minX);
    BinaryPrimitives.WriteUInt16LittleEndian(header[0x37..], (ushort)maxY);
    BinaryPrimitives.WriteUInt16LittleEndian(header[0xF2..], 0x20);
    BinaryPrimitives.WriteInt32LittleEndian(header[0xFC..], stitchesEnd);
    body.ToArray().CopyTo(output, XxxFile.HeaderSize);

    var at = stitchesEnd;
    output[at++] = 0x7F;
    output[at++] = 0x7F;
    output[at++] = 0x02;
    output[at++] = 0x14;
    at += 2;
    foreach (var thread in threads) {
      BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(at), thread.Color & 0xFFFFFF);
      at += 4;
    }

    at += (paletteEntries - threads.Count) * 4;
    BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at), 0xFFFFFF00);
    at += 4;
    output[at] = 0x00;
    output[at + 1] = 0x01;
    return output;
  }
}
