using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.TextMode;

namespace FileFormat.IceDraw;

/// <summary>Reads iCE Draw text screens.</summary>
public static class IceDrawReader {

  private static ReadOnlySpan<byte> _Magic => [0x04, (byte)'1', (byte)'.', (byte)'4'];

  public static IceDrawFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("iCE Draw file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static IceDrawFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static IceDrawFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static IceDrawFile FromSpan(ReadOnlySpan<byte> data) {
    const int tail = IceDrawFile.FontSize + IceDrawFile.PaletteSize;
    if (!data.StartsWith(_Magic))
      throw new InvalidDataException("iCE Draw: the file does not start with version 1.4.");

    // Every part has an even number of bytes, so an odd one is the end-of-file byte.
    var sauce = SauceRecord.Detach(data, out var content);
    if (content.Length % 2 != 0)
      content = SauceRecord.WithoutEndOfFile(content);
    if (content.Length < IceDrawFile.HeaderSize + tail || content.Length % 2 != 0)
      throw new InvalidDataException($"iCE Draw: {content.Length} bytes are not a header, cells, a font and colours.");

    var window = (
      Left: BinaryPrimitives.ReadUInt16LittleEndian(content[4..]),
      Top: BinaryPrimitives.ReadUInt16LittleEndian(content[6..]),
      Right: BinaryPrimitives.ReadUInt16LittleEndian(content[8..]),
      Bottom: BinaryPrimitives.ReadUInt16LittleEndian(content[10..]));
    if (window.Left > window.Right)
      throw new InvalidDataException($"iCE Draw: the window goes from column {window.Left} to {window.Right}.");

    var packed = content[IceDrawFile.HeaderSize..^tail];
    var count = _Unpack(packed, []);
    if (count > TextScreenPainter.MaxCells)
      throw new InvalidDataException($"iCE Draw: {count} cells are more than the {TextScreenPainter.MaxCells} that are drawn.");

    var cells = new byte[count * 2];
    _Unpack(packed, cells);

    // iCE Draw fills the cells up to a multiple of 128, which need not be whole rows.
    var filler = cells.Length % ((window.Right - window.Left + 1) * 2);
    if (!cells.AsSpan(cells.Length - filler).ContainsAnyExcept((byte)0))
      cells = cells[..^filler];

    TextScreenPainter.CountRows(cells.Length, window.Right - window.Left + 1, "iCE Draw");

    var palette = content[^IceDrawFile.PaletteSize..];
    TextScreenPainter.Widen(palette, "iCE Draw");
    return new() {
      Window = window,
      Cells = cells,
      Font = content[^tail..^IceDrawFile.PaletteSize].ToArray(),
      Palette = palette.ToArray(),
      Sauce = sauce,
    };
  }

  /// <summary>Unpacks the cells into a buffer that holds them all, or only counts them where there is none.</summary>
  private static long _Unpack(ReadOnlySpan<byte> packed, Span<byte> cells) {
    var count = 0L;
    for (var at = 0; at < packed.Length;) {
      var run = 1;
      if (packed[at] == 1 && packed[at + 1] == 0) {
        if (at + 6 > packed.Length)
          throw new InvalidDataException("iCE Draw: the last run of cells is cut off.");

        run = packed[at + 2];
        at += 4;
      }

      if (!cells.IsEmpty)
        for (var i = 0; i < run; ++i)
          packed.Slice(at, 2).CopyTo(cells[(int)(count + i << 1)..]);

      count += run;
      at += 2;
    }

    return count;
  }
}
