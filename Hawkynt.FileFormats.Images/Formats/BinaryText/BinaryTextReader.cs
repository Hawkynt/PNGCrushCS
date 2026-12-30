using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.TextMode;

namespace FileFormat.BinaryText;

/// <summary>Reads the memory of text screens.</summary>
public static class BinaryTextReader {

  private const string _Name = "Binary Text";

  public static BinaryTextFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Binary Text file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static BinaryTextFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static BinaryTextFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static BinaryTextFile FromSpan(ReadOnlySpan<byte> data) {
    var sauce = SauceRecord.Detach(data, out var content);
    var stated = StatedColumns(sauce);

    // An end-of-file byte looks like half a cell, and some editors leave more behind the cells than that.
    var cells = _WholeCells(SauceRecord.WithoutEndOfFile(content));
    if (!_IsWhole(cells.Length, stated))
      cells = _WholeCells(content);
    if (!_IsWhole(cells.Length, stated) && sauce is { FileSize: var size } && size < content.Length)
      cells = _WholeCells(content[..(int)size]);

    var columns = stated ?? ImpliedColumns(cells.Length);
    TextScreenPainter.CountRows(cells.Length, columns, _Name);
    if (sauce == null && !_LooksLikeText(cells))
      throw new InvalidDataException("Binary Text: nothing says that this is a text screen, and it does not look like one.");

    return new() { ColumnCount = columns, Cells = cells.ToArray(), Sauce = sauce };
  }

  /// <summary>Cells in a row as SAUCE states them for binary text, or null.</summary>
  internal static int? StatedColumns(SauceRecord? sauce) => sauce is not { DataType: SauceRecord.BinaryTextDataType, FileType: > 0 }
    ? null
    : sauce.FileType == 1 && sauce.TInfo1 > 0
      ? sauce.TInfo1 * 2
      : sauce.FileType * 2;

  /// <summary>Cells in a row where nothing states them: 160, or 80 where only these make whole rows.</summary>
  internal static int ImpliedColumns(int length)
    => length % (BinaryTextFile.DefaultColumnCount * 2) != 0 && length % BinaryTextFile.DefaultColumnCount == 0
      ? BinaryTextFile.DefaultColumnCount / 2
      : BinaryTextFile.DefaultColumnCount;

  private static bool _IsWhole(int length, int? columns) => length > 0 && length % ((columns ?? ImpliedColumns(length)) * 2) == 0;

  private static ReadOnlySpan<byte> _WholeCells(ReadOnlySpan<byte> bytes) => bytes[..(bytes.Length & ~1)];

  /// <summary>Whether cells keep their attribute for a while, as text does and programs and packed data do not.</summary>
  private static bool _LooksLikeText(ReadOnlySpan<byte> cells) {
    if (cells.StartsWith("BM"u8) && cells.Length > 6 && BinaryPrimitives.ReadUInt32LittleEndian(cells[2..]) is var size && size >= cells.Length && size <= cells.Length + 1)
      return false;

    var (kept, repeated) = (0, 0);
    for (var i = 0; i < cells.Length; i += 2) {
      if (i > 0 && cells[i + 1] == cells[i - 1])
        ++kept;
      if (cells[i] == cells[i + 1])
        ++repeated;
    }

    var count = cells.Length / 2;
    return kept * 5L >= (count - 1) * 2L && repeated * 2L <= count;
  }
}
