using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.PcScreenFont;

/// <summary>What the start of a console font states about the rest of it, whichever version it is.</summary>
internal readonly record struct PcScreenFontHeader(
  int Version, int Size, int GlyphWidth, int GlyphHeight, int GlyphCount, bool HasTable, uint Flags) {

  internal const int Version1Size = 4;
  internal const int Version2Size = 32;

  internal const byte Version1Has512 = 0x01;
  internal const byte Version1HasTable = 0x02;
  internal const byte Version1HasSequences = 0x04;
  internal const byte Version1Modes = Version1Has512 | Version1HasTable | Version1HasSequences;
  internal const uint Version2HasTable = 0x01;

  internal static ReadOnlySpan<byte> Version1Magic => [0x36, 0x04];
  internal static ReadOnlySpan<byte> Version2Magic => [0x72, 0xB5, 0x4A, 0x86];

  /// <summary>How many bytes the glyphs take.</summary>
  public long GlyphBytes => (long)BilevelRows.Stride(this.GlyphWidth) * this.GlyphHeight * this.GlyphCount;

  /// <summary>How large the glyph sheet is.</summary>
  public (int Width, int Height) SheetSize => Sheet(this.GlyphWidth, this.GlyphHeight, this.GlyphCount);

  /// <summary>How large a sheet these glyphs make.</summary>
  public static (int Width, int Height) Sheet(int glyphWidth, int glyphHeight, int glyphCount) {
    var columns = Math.Min(glyphCount, PcScreenFontFile.SheetColumns);
    var rows = (glyphCount + PcScreenFontFile.SheetColumns - 1L) / PcScreenFontFile.SheetColumns;

    return (checked(columns * glyphWidth), checked((int)(rows * glyphHeight)));
  }

  /// <summary>Whether the bytes open a console font that can be drawn.</summary>
  public static bool TryParse(ReadOnlySpan<byte> data, out PcScreenFontHeader header) {
    header = default;
    // Detection asks this of every file there is, so the ones that are plainly something else must
    // not cost an exception each.
    if (!data.StartsWith(Version1Magic) && !data.StartsWith(Version2Magic))
      return false;

    try {
      header = Parse(data);
      return true;
    } catch (InvalidDataException) {
      return false;
    }
  }

  /// <summary>Reads the header, or says what is wrong with it.</summary>
  public static PcScreenFontHeader Parse(ReadOnlySpan<byte> data) {
    if (data.StartsWith(Version2Magic))
      return _ParseVersion2(data);
    if (data.StartsWith(Version1Magic))
      return _ParseVersion1(data);

    throw new InvalidDataException("A PC Screen Font starts with 36 04 or 72 B5 4A 86 and this does not.");
  }

  private static PcScreenFontHeader _ParseVersion1(ReadOnlySpan<byte> data) {
    if (data.Length < Version1Size)
      throw new InvalidDataException("The PSF1 header is cut off.");

    var mode = data[2];
    if ((mode & ~Version1Modes) != 0)
      throw new InvalidDataException($"PSF1 defines no mode 0x{mode:X2}.");
    if (data[3] == 0)
      throw new InvalidDataException("The PSF1 header states glyphs without any height.");

    return new(
      1, Version1Size, PcScreenFontFile.Version1GlyphWidth, data[3],
      (mode & Version1Has512) != 0 ? 512 : 256,
      (mode & (Version1HasTable | Version1HasSequences)) != 0,
      mode);
  }

  private static PcScreenFontHeader _ParseVersion2(ReadOnlySpan<byte> data) {
    if (data.Length < Version2Size)
      throw new InvalidDataException("The PSF2 header is cut off.");

    static uint Word(ReadOnlySpan<byte> data, int index) => BinaryPrimitives.ReadUInt32LittleEndian(data[(index * 4)..]);

    var version = Word(data, 1);
    if (version != 0)
      throw new InvalidDataException($"PSF2 is only defined up to version 0 and this states {version}.");

    var size = Word(data, 2);
    var flags = Word(data, 3);
    var count = Word(data, 4);
    var bytesPerGlyph = Word(data, 5);
    var height = Word(data, 6);
    var width = Word(data, 7);
    if (size is < Version2Size or > int.MaxValue)
      throw new InvalidDataException($"The PSF2 header states a size of {size} bytes.");
    if (count is 0 or > int.MaxValue || height is 0 or > int.MaxValue || width is 0 or > int.MaxValue - 7)
      throw new InvalidDataException($"The PSF2 header states {count} glyphs of {width}x{height}.");

    var expected = ((ulong)width + 7) / 8 * height;
    if (bytesPerGlyph != expected)
      throw new InvalidDataException($"A glyph of {width}x{height} takes {expected} bytes and the PSF2 header states {bytesPerGlyph}.");

    var header = new PcScreenFontHeader(
      2, (int)size, (int)width, (int)height, (int)count, (flags & Version2HasTable) != 0, flags);
    var rows = (count + (ulong)PcScreenFontFile.SheetColumns - 1) / PcScreenFontFile.SheetColumns;
    if (width * (ulong)Math.Min(count, PcScreenFontFile.SheetColumns) > int.MaxValue || rows * height > int.MaxValue
        || (ulong)bytesPerGlyph * count > int.MaxValue)
      throw new InvalidDataException($"{count} glyphs of {width}x{height} make a sheet too large to draw.");

    return header;
  }
}
