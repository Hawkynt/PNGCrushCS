using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.TextMode;

namespace FileFormat.IceDraw;

/// <summary>Writes iCE Draw text screens.</summary>
public static class IceDrawWriter {

  /// <summary>From here on a run, which takes six bytes, is shorter than the cells one by one.</summary>
  private const int _ShortestRun = 4;

  public static byte[] ToBytes(IceDrawFile file) {
    ArgumentNullException.ThrowIfNull(file.Cells);
    if (file.Palette is not { Length: IceDrawFile.PaletteSize } || file.Font is not { Length: IceDrawFile.FontSize })
      throw new ArgumentException("iCE Draw has 16 colours and 256 characters of 16 rows.", nameof(file));
    if (file.Window.Left > file.Window.Right)
      throw new ArgumentException($"iCE Draw: the window goes from column {file.Window.Left} to {file.Window.Right}.", nameof(file));

    TextScreenPainter.CountRows(file.Cells.Length, file.ColumnCount, "iCE Draw");
    using MemoryStream target = new();
    Span<byte> header = [0x04, (byte)'1', (byte)'.', (byte)'4', 0, 0, 0, 0, 0, 0, 0, 0];
    BinaryPrimitives.WriteUInt16LittleEndian(header[4..], file.Window.Left);
    BinaryPrimitives.WriteUInt16LittleEndian(header[6..], file.Window.Top);
    BinaryPrimitives.WriteUInt16LittleEndian(header[8..], file.Window.Right);
    BinaryPrimitives.WriteUInt16LittleEndian(header[10..], file.Window.Bottom);
    target.Write(header);
    _Pack(file.Cells, target);
    target.Write(file.Font);
    target.Write(file.Palette);
    file.Sauce?.Append(target, target.Length);
    return target.ToArray();
  }

  private static void _Pack(ReadOnlySpan<byte> cells, Stream target) {
    while (!cells.IsEmpty) {
      var cell = cells[..2];
      var run = 1;
      while (run < byte.MaxValue && (run + 1) * 2 <= cells.Length && cells.Slice(run * 2, 2).SequenceEqual(cell))
        ++run;

      // Character 1 would be taken for a run, and FFmpeg does not show a last cell outside of one.
      if (run >= _ShortestRun || cell[0] == 1 || run * 2 == cells.Length)
        target.Write([1, 0, (byte)run, 0]);
      else
        run = 1;

      target.Write(cell);
      cells = cells[(run * 2)..];
    }
  }
}
