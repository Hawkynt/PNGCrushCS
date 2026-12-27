using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;
using FileFormat.BdfFont;
using FileFormat.PcScreenFont;

namespace FileFormat.PcfFont;

/// <summary>Reads PCF fonts of any byte order, bit order and row alignment, under gzip or not.</summary>
/// <remarks>
/// Every table is held to what it says of itself and not to the size its entry states: <c>bdftopcf</c> has
/// always stated a size for the accelerators that runs past the end of the file.
/// </remarks>
public static class PcfFontReader {

  /// <summary>Bitmaps up to this many bytes are drawn however short the file is.</summary>
  private const int _AlwaysAllowed = 1 << 20;

  /// <summary>Beyond that, how many bytes of sheet one byte of the file may ask for.</summary>
  /// <remarks>Of 415 real fonts the most any asks for is 5, by one with a few very large glyphs.</remarks>
  private const int _MaximumExpansion = 64;

  internal static ReadOnlySpan<byte> Magic => [0x01, (byte)'f', (byte)'c', (byte)'p'];

  public static PcfFontFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PCF font not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static PcfFontFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static PcfFontFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static PcfFontFile FromSpan(ReadOnlySpan<byte> data)
    => PcScreenFontReader.IsGzip(data) ? _Parse(PcScreenFontReader.Unpack(data)) with { IsCompressed = true } : _Parse(data);

  private static PcfFontFile _Parse(ReadOnlySpan<byte> data) {
    var glyphs = ReadMetrics(data);
    var count = glyphs.Length;
    var budget = Math.Max(_AlwaysAllowed, (long)data.Length * _MaximumExpansion);
    _CheckSheet(glyphs, budget, data.Length);
    var layout = _ReadBitmaps(data, glyphs, budget);

    if (_Open(data, PcfFontTable.ScalableWidths, "scalable widths", out var widths)) {
      widths.Count(count);
      for (var i = 0; i < count; ++i)
        glyphs[i] = glyphs[i] with { ScalableWidth = widths.Int32() };
    }

    if (_Open(data, PcfFontTable.GlyphNames, "glyph names", out var names)) {
      names.Count(count);
      var offsets = names.Take((long)count * 4);
      var strings = names.Take(names.Int32());
      for (var i = 0; i < count; ++i)
        glyphs[i] = glyphs[i] with { Name = names.Text(strings, offsets.Int32(), ref budget) };
    }

    var file = new PcfFontFile {
      Layout = layout,
      Glyphs = glyphs,
      Properties = _ReadProperties(data, budget),
    };
    if (_Open(data, PcfFontTable.BdfAccelerators, "BDF accelerators", out var accelerators)
        || _Open(data, PcfFontTable.Accelerators, "accelerators", out accelerators)) {
      // Seven flags and a filling byte; like the bounds further on they follow from the glyphs.
      accelerators.Take(8);
      file = file with { Ascent = accelerators.Int32(), Descent = accelerators.Int32() };
      accelerators.Take(4 + (accelerators.Variant == PcfFontTable.AcceleratorsWithInkBounds ? 4 : 2) * 12);
    }

    return _ReadEncodings(data, file);
  }

  /// <summary>Reads the size and place of every glyph, which is all the size of the sheet depends on.</summary>
  internal static PcfFontGlyph[] ReadMetrics(ReadOnlySpan<byte> data) {
    if (!data.StartsWith(Magic))
      throw new InvalidDataException("A PCF font starts with 01 'fcp' and this does not.");
    if (!_Open(data, PcfFontTable.Metrics, "metrics", out var table, PcfFontTable.CompressedMetrics))
      throw new InvalidDataException("The font has no metrics.");

    var compressed = table.Variant == PcfFontTable.CompressedMetrics;
    var count = compressed ? table.UInt16() : table.Int32();
    if (count < 1)
      throw new InvalidDataException($"A font of {count} glyphs cannot be drawn.");

    table = table.Take((long)count * (compressed ? 5 : 12));
    var glyphs = new PcfFontGlyph[count];
    for (var i = 0; i < count; ++i) {
      var (left, right, advance, ascent, descent) = compressed
        ? (table.Offset128(), table.Offset128(), table.Offset128(), table.Offset128(), table.Offset128())
        : (table.Int16(), table.Int16(), table.Int16(), table.Int16(), table.Int16());
      var attributes = compressed ? (ushort)0 : table.UInt16();
      if (right < left || ascent + descent < 0)
        throw new InvalidDataException($"Glyph {i} states a size of {right - left}x{ascent + descent}.");

      glyphs[i] = new() {
        Box = new(right - left, ascent + descent, left, -descent),
        Advance = advance,
        Attributes = attributes,
      };
    }

    return glyphs;
  }

  private static void _CheckSheet(PcfFontGlyph[] glyphs, long budget, int fileSize) {
    var cell = PcfFontFile.CellOf(glyphs);
    if (cell.IsEmpty)
      throw new InvalidDataException("No glyph of this font has a single pixel.");

    // A cell is at most 131070 pixels either way, so none of this can leave the range of a long.
    var rows = (glyphs.LongLength + PcfFontFile.SheetColumns - 1) / PcfFontFile.SheetColumns;
    var bits = Math.Min(glyphs.LongLength, PcfFontFile.SheetColumns) * cell.Width * (rows * cell.Height);
    if (bits / 8 > budget || rows * cell.Height > int.MaxValue)
      throw new InvalidDataException($"{glyphs.Length} glyphs in cells of {cell.Width}x{cell.Height} are more than {fileSize} bytes can describe.");
  }

  private static PcfFontLayout _ReadBitmaps(ReadOnlySpan<byte> data, PcfFontGlyph[] glyphs, long budget) {
    if (!_Open(data, PcfFontTable.Bitmaps, "bitmaps", out var table))
      throw new InvalidDataException("The font has no bitmaps.");

    table.Count(glyphs.Length);
    var layout = table.Layout;
    var offsets = table.Take((long)glyphs.Length * 4);
    var sizes = table.Take(PcfFontTable.Alignments * 4);
    sizes.Take(BitOperations.Log2((uint)layout.RowAlignment) * 4);
    var bitmaps = table.Take(sizes.Int32()).Rest;

    for (var i = 0; i < glyphs.Length; ++i) {
      var offset = offsets.Int32();
      var box = glyphs[i].Box;
      if (box.IsEmpty)
        continue;

      var stride = box.Stride(1);
      var padded = Padded(stride, layout.RowAlignment);
      var length = (long)padded * box.Height;
      if (offset < 0 || offset + length > bitmaps.Length)
        throw new InvalidDataException($"The bitmap of glyph {i} lies outside the {bitmaps.Length} bytes there are.");

      // Glyphs may share a bitmap, so a short file could still ask for a great many bytes.
      budget -= (long)stride * box.Height;
      if (budget < 0)
        throw new InvalidDataException($"The glyphs up to {i} are more than the file can describe.");

      var stored = bitmaps.Slice(offset, (int)length);
      var bitmap = new byte[stride * box.Height];
      var spare = (byte)(0xFF << (stride * 8 - box.Width));
      for (var target = 0; target < bitmap.Length; ++target) {
        var (row, column) = Math.DivRem(target, stride);
        var value = stored[Swapped(row * padded + column, stored.Length, layout.SwapUnit)];
        bitmap[target] = layout.IsLeftmostHighest ? value : Mirrored(value);
        if (column == stride - 1)
          bitmap[target] &= spare;
      }

      glyphs[i] = glyphs[i] with { Bitmap = bitmap };
    }

    return layout;
  }

  /// <summary>How many bytes a row takes once it is filled up.</summary>
  internal static int Padded(int stride, int alignment) => (stride + alignment - 1) / alignment * alignment;

  /// <summary>Where a byte of a glyph is found when the bytes of each unit are in reverse.</summary>
  /// <remarks>Bytes at the end that do not fill a unit stay in place, as FreeType has it.</remarks>
  internal static int Swapped(int index, int length, int unit) => index >= length / unit * unit ? index : index ^ (unit - 1);

  /// <summary>The byte with its bits in reverse.</summary>
  internal static byte Mirrored(byte value) {
    value = (byte)((value >> 4) | (value << 4));
    value = (byte)(((value >> 2) & 0x33) | ((value & 0x33) << 2));
    return (byte)(((value >> 1) & 0x55) | ((value & 0x55) << 1));
  }

  private static List<BdfFontProperty> _ReadProperties(ReadOnlySpan<byte> data, long budget) {
    var properties = new List<BdfFontProperty>();
    if (!_Open(data, PcfFontTable.Properties, "properties", out var table))
      return properties;

    var count = table.Int32();
    var entries = table.Take(count * 9L);
    table.Take(-count & 3);
    var strings = table.Take(table.Int32());
    for (var i = 0; i < count; ++i) {
      var name = table.Text(strings, entries.Int32(), ref budget);
      var isString = entries.Byte() != 0;
      var value = entries.Int32();
      properties.Add(new(name, isString ? table.Text(strings, value, ref budget) : value.ToString(CultureInfo.InvariantCulture), isString));
    }

    return properties;
  }

  private static PcfFontFile _ReadEncodings(ReadOnlySpan<byte> data, PcfFontFile file) {
    if (!_Open(data, PcfFontTable.Encodings, "encodings", out var table))
      throw new InvalidDataException("The font does not say which characters it has.");

    var (firstColumn, lastColumn, firstRow, lastRow) = (table.UInt16(), table.UInt16(), table.UInt16(), table.UInt16());
    var defaultCharacter = table.UInt16();
    if (firstColumn > lastColumn || firstRow > lastRow || lastColumn > byte.MaxValue || lastRow > byte.MaxValue)
      throw new InvalidDataException($"The font's characters cannot run from {firstRow}, {firstColumn} to {lastRow}, {lastColumn}.");

    var characters = new List<PcfFontCharacter>();
    for (var row = firstRow; row <= lastRow; ++row)
      for (var column = firstColumn; column <= lastColumn; ++column) {
        var glyph = table.UInt16();
        if (glyph == PcfFontTable.NoGlyph)
          continue;
        if (glyph >= file.Glyphs.Count)
          throw new InvalidDataException($"Character {row:X2}{column:X2} is glyph {glyph} of {file.Glyphs.Count}.");

        characters.Add(new((ushort)(row << 8 | column), glyph));
      }

    return file with { Characters = characters, DefaultCharacter = defaultCharacter };
  }

  /// <summary>Goes to a table and reads its format word, or says that the font has no such table.</summary>
  /// <param name="data">The font.</param>
  /// <param name="type">Which table.</param>
  /// <param name="name">What to call it when something is wrong with it.</param>
  /// <param name="table">The table from behind its format word.</param>
  /// <param name="variant">A variant that is understood besides the plain one.</param>
  private static bool _Open(ReadOnlySpan<byte> data, uint type, string name, out _Table table, uint variant = 0) {
    var contents = new _Table(data, PcfFontLayout.FromFormat(0), 0, "table of contents");
    contents.Take(Magic.Length);
    var entries = contents.Take((uint)contents.Int32() * (long)PcfFontTable.EntrySize);
    table = default;
    while (!entries.Rest.IsEmpty) {
      var found = (uint)entries.Int32();
      entries.Take(8);
      var offset = (uint)entries.Int32();
      if (found != type)
        continue;
      if (offset > data.Length - 4)
        throw new InvalidDataException($"The font's {name} would start at {offset} and the file has {data.Length} bytes.");

      // The entry repeats the format, but it is the word in the table that the X server goes by.
      var format = BinaryPrimitives.ReadUInt32LittleEndian(data[(int)offset..]);
      table = new(data[((int)offset + 4)..], PcfFontLayout.FromFormat(format), format & PcfFontTable.VariantMask, name);
      if (type is PcfFontTable.Accelerators or PcfFontTable.BdfAccelerators)
        variant = PcfFontTable.AcceleratorsWithInkBounds;
      if (table.Variant != 0 && table.Variant != variant)
        throw new InvalidDataException($"The font's {name} are of an unknown format 0x{format:X}.");

      return true;
    }

    return false;
  }

  /// <summary>Walks a table, keeping within the file.</summary>
  private ref struct _Table(ReadOnlySpan<byte> data, PcfFontLayout layout, uint variant, string name) {
    private readonly string _name = name;

    public readonly PcfFontLayout Layout => layout;

    public readonly uint Variant => variant;

    /// <summary>What has not been read yet.</summary>
    public ReadOnlySpan<byte> Rest { get; private set; } = data;

    /// <summary>Splits off the next so many bytes.</summary>
    public _Table Take(long length) {
      if (length < 0 || length > this.Rest.Length)
        throw new InvalidDataException($"The font's {this._name} need {length} bytes where {this.Rest.Length} are left.");

      var part = new _Table(this.Rest[..(int)length], layout, variant, this._name);
      this.Rest = this.Rest[(int)length..];
      return part;
    }

    /// <summary>Reads how many glyphs the table covers, which has to be all of them.</summary>
    public void Count(int expected) {
      var count = this.Int32();
      if (count != expected)
        throw new InvalidDataException($"The font's {this._name} are for {count} glyphs and there are {expected}.");
    }

    public byte Byte() => this.Take(1).Rest[0];

    public short Offset128() => (short)(this.Byte() - 128);

    public ushort UInt16() {
      var bytes = this.Take(2).Rest;
      return layout.IsBigEndian ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    }

    public short Int16() => (short)this.UInt16();

    public int Int32() {
      var bytes = this.Take(4).Rest;
      return layout.IsBigEndian ? BinaryPrimitives.ReadInt32BigEndian(bytes) : BinaryPrimitives.ReadInt32LittleEndian(bytes);
    }

    /// <summary>Looks up a string, which ends with a zero or with the strings.</summary>
    /// <remarks>Strings may overlap, so all of them together are held to a budget.</remarks>
    public readonly string Text(_Table strings, int offset, ref long budget) {
      if (offset < 0 || offset > strings.Rest.Length)
        throw new InvalidDataException($"The font's {this._name} name a string at {offset} of {strings.Rest.Length}.");

      var text = strings.Rest[offset..];
      var end = text.IndexOf((byte)0);
      if (end >= 0)
        text = text[..end];
      budget -= text.Length;
      if (budget < 0)
        throw new InvalidDataException($"The font's {this._name} name more text than the file can describe.");

      return Encoding.Latin1.GetString(text);
    }
  }
}
