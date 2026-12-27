using System;
using System.IO;
using FileFormat.Embroidery;

namespace FileFormat.Exp;

/// <summary>Writes a Melco Expanded (EXP) embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1 <c>ExpWriter.py</c> (MIT, see THIRD-PARTY-NOTICE.pyembroidery.txt).
/// What pyembroidery's normalisation pass does first is done here: moves are split into steps of at
/// most 127 units, and a colour change that is not where the needle is gets a jump to it.
/// </remarks>
public static class ExpWriter {

  private const int _MaximumStep = 127;

  public static byte[] ToBytes(ExpFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!EmbroideryCanvas.Sews(file.Stitches))
      throw new ArgumentException("EXP requires at least one stitch.", nameof(file));

    using var stream = new MemoryStream(file.Stitches.Count * 2);
    var x = 0;
    var y = 0;
    foreach (var stitch in file.Stitches) {
      var tx = EmbroideryCanvas.Round(stitch.X);
      var ty = EmbroideryCanvas.Round(stitch.Y);
      switch (stitch.Command) {
        case EmbroideryCommand.Stitch:
          Move(stream, ref x, ref y, tx, ty, null);
          break;
        case EmbroideryCommand.Jump or EmbroideryCommand.SequinEject:
          Move(stream, ref x, ref y, tx, ty, 0x04);
          break;
        case EmbroideryCommand.Trim:
          stream.Write([0x80, 0x80, 0x07, 0x00]);
          break;
        case EmbroideryCommand.ColorChange or EmbroideryCommand.Stop:
          if (tx != x || ty != y)
            Move(stream, ref x, ref y, tx, ty, 0x04);
          stream.Write([0x80, 0x01, 0x00, 0x00]);
          break;
        case EmbroideryCommand.End:
          return stream.ToArray();
      }
    }

    return stream.ToArray();
  }

  /// <summary>Writes a move as records of at most 127 units; <paramref name="escape"/> null for stitches.</summary>
  internal static void Move(Stream stream, ref int x, ref int y, int tx, int ty, byte? escape) {
    do {
      var dx = Math.Clamp(tx - x, -_MaximumStep, _MaximumStep);
      var dy = Math.Clamp(ty - y, -_MaximumStep, _MaximumStep);
      if (escape is { } code) {
        stream.WriteByte(0x80);
        stream.WriteByte(code);
      }

      stream.WriteByte((byte)(sbyte)dx);
      stream.WriteByte((byte)(sbyte)-dy);
      x += dx;
      y += dy;
    } while (x != tx || y != ty);
  }
}
