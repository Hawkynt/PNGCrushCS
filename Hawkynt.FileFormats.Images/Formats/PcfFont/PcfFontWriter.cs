using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using FileFormat.BdfFont;
using FileFormat.PcScreenFont;

namespace FileFormat.PcfFont;

/// <summary>Writes PCF fonts, byte for byte as <c>bdftopcf</c> would.</summary>
/// <remarks>
/// The bounds and flags the X server wants to know in advance, and the measures of the ink where the glyphs are
/// all the same size, are worked out from the glyphs.
/// </remarks>
public static class PcfFontWriter {

  /// <summary>The size an entry states for accelerators, which is more than they take.</summary>
  private const int _StatedAcceleratorSize = 100;

  public static byte[] ToBytes(PcfFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _Validate(file);

    var layout = file.Layout;
    var format = (uint)(BitOperations.Log2((uint)layout.RowAlignment)
      | (layout.IsBigEndian ? 4 : 0)
      | (layout.IsLeftmostHighest ? 8 : 0)
      | BitOperations.Log2((uint)layout.ScanUnit) << 4);

    var boxes = file.Glyphs.Select(PcfFontBounds.BoxOf).ToArray();
    var ink = file.Glyphs.Select(PcfFontBounds.InkOf).ToArray();
    var bounds = PcfFontBounds.Of(boxes);
    var encodedBounds = PcfFontBounds.Of(file.Characters.Select(character => boxes[character.Glyph]));
    var hasInk = file.Characters.Count > 0 && encodedBounds.IsConstant;
    var acceleratorVariant = hasInk ? PcfFontTable.AcceleratorsWithInkBounds : 0;

    var tables = new List<(uint Type, uint Format, byte[] Content, int? StatedSize)>();
    void Add(uint type, uint variant, Action<_Output> write, int? statedSize = null) {
      using var output = new _Output(layout.IsBigEndian);
      // The format word is little-endian whatever it says.
      var word = new byte[4];
      BinaryPrimitives.WriteUInt32LittleEndian(word, format | variant);
      output.Bytes(word);
      write(output);
      tables.Add((type, format | variant, output.ToArray(), statedSize));
    }

    Add(PcfFontTable.Properties, 0, output => _WriteProperties(output, file.Properties));
    Add(PcfFontTable.Accelerators, acceleratorVariant,
      output => _WriteAccelerators(output, file, bounds, hasInk ? PcfFontBounds.Of(ink) : null), _StatedAcceleratorSize);
    AddMeasures(PcfFontTable.Metrics, boxes);
    Add(PcfFontTable.Bitmaps, 0, output => _WriteBitmaps(output, file));
    if (hasInk)
      AddMeasures(PcfFontTable.InkMetrics, ink);

    Add(PcfFontTable.Encodings, 0, output => _WriteEncodings(output, file));
    if (file.Glyphs.Any(glyph => glyph.ScalableWidth != null))
      Add(PcfFontTable.ScalableWidths, 0, output => {
        output.Int32(file.Glyphs.Count);
        foreach (var glyph in file.Glyphs)
          output.Int32(glyph.ScalableWidth ?? 0);
      });

    if (file.Glyphs.Any(glyph => glyph.Name != null))
      Add(PcfFontTable.GlyphNames, 0, output => _WriteNames(output, file.Glyphs));

    Add(PcfFontTable.BdfAccelerators, acceleratorVariant,
      output => _WriteAccelerators(output, file, encodedBounds, hasInk ? PcfFontBounds.Of(file.Characters.Select(character => ink[character.Glyph])) : null), _StatedAcceleratorSize);

    var font = _Assemble(tables);
    return file.IsCompressed ? PcScreenFontWriter.Pack(font) : font.ToArray();

    void AddMeasures(uint type, PcfFontMeasure[] measures) {
      var compressed = measures.Length <= ushort.MaxValue && Array.TrueForAll(measures, measure => measure.IsCompressible);
      Add(type, compressed ? PcfFontTable.CompressedMetrics : 0, output => _WriteMeasures(output, measures, compressed));
    }
  }

  private static MemoryStream _Assemble(List<(uint Type, uint Format, byte[] Content, int? StatedSize)> tables) {
    var font = new MemoryStream();
    font.Write(PcfFontReader.Magic);
    Span<byte> word = stackalloc byte[4];
    _WriteWord(font, word, tables.Count);

    var offset = PcfFontTable.HeaderSize + PcfFontTable.EntrySize * tables.Count;
    foreach (var (type, format, content, statedSize) in tables) {
      var size = statedSize ?? _RoundUp(content.Length);
      _WriteWord(font, word, (int)type);
      _WriteWord(font, word, (int)format);
      _WriteWord(font, word, size);
      _WriteWord(font, word, offset);
      offset = checked(offset + size);
    }

    for (var i = 0; i < tables.Count; ++i) {
      var (_, _, content, statedSize) = tables[i];
      font.Write(content);
      // What fills a table up is written only when another follows, as bdftopcf does.
      if (i < tables.Count - 1)
        font.Write(new byte[(statedSize ?? _RoundUp(content.Length)) - content.Length]);
    }

    return font;
  }

  private static void _WriteWord(Stream target, Span<byte> word, int value) {
    BinaryPrimitives.WriteInt32LittleEndian(word, value);
    target.Write(word);
  }

  private static int _RoundUp(int length) => checked(length + 3) & ~3;

  private static void _Validate(PcfFontFile file) {
    var layout = file.Layout;
    if (layout.RowAlignment is not (1 or 2 or 4 or 8) || layout.ScanUnit is not (1 or 2 or 4 or 8))
      throw new ArgumentException($"PCF fills rows up to 1, 2, 4 or 8 bytes and has units of as many, not {layout.RowAlignment} and {layout.ScanUnit}.", nameof(file));
    if (file.Glyphs is not { Count: > 0 })
      throw new ArgumentException("A PCF font needs at least one glyph.", nameof(file));

    for (var i = 0; i < file.Glyphs.Count; ++i) {
      var glyph = file.Glyphs[i];
      var box = glyph.Box;
      if (box.Width < 0 || box.Height < 0 || !_Fits(box.X) || !_Fits(box.Y) || !_Fits(-(long)box.Y)
          || !_Fits((long)box.X + box.Width) || !_Fits((long)box.Y + box.Height))
        throw new ArgumentException($"PCF cannot place glyph {i} of {box.Width}x{box.Height} at {box.X}, {box.Y}.", nameof(file));

      var length = box.IsEmpty ? 0 : (long)box.Stride(1) * box.Height;
      if (glyph.Bitmap == null || glyph.Bitmap.Length != length)
        throw new ArgumentException($"Glyph {i} of {box.Width}x{box.Height} takes {length} bytes, not {glyph.Bitmap?.Length ?? 0}.", nameof(file));
    }

    foreach (var (code, glyph) in file.Characters)
      if (glyph < 0 || glyph >= file.Glyphs.Count || glyph == PcfFontTable.NoGlyph || glyph > ushort.MaxValue)
        throw new ArgumentException($"Character {code:X4} cannot be glyph {glyph} of {file.Glyphs.Count}.", nameof(file));
  }

  private static bool _Fits(long value) => value is >= short.MinValue and <= short.MaxValue;

  private static void _WriteProperties(_Output output, IReadOnlyList<BdfFontProperty> properties) {
    var strings = new MemoryStream();
    output.Int32(properties.Count);
    foreach (var (name, value, isQuoted) in properties) {
      output.Int32(_AddText(strings, name));
      output.Byte(isQuoted ? 1 : 0);
      if (isQuoted)
        output.Int32(_AddText(strings, value));
      else if (int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
        output.Int32(number);
      else
        throw new ArgumentException($"Property {name} is '{value}', which is neither a string nor a 32-bit number.");
    }

    output.Bytes(new byte[-properties.Count & 3]);
    output.Int32((int)strings.Length);
    output.Bytes(strings.ToArray());
  }

  private static void _WriteNames(_Output output, IReadOnlyList<PcfFontGlyph> glyphs) {
    var strings = new MemoryStream();
    output.Int32(glyphs.Count);
    foreach (var glyph in glyphs)
      output.Int32(_AddText(strings, glyph.Name ?? ""));

    output.Int32((int)strings.Length);
    output.Bytes(strings.ToArray());
  }

  /// <summary>Appends a string and its closing zero, and returns where it starts.</summary>
  private static int _AddText(MemoryStream strings, string text) {
    foreach (var character in text)
      if (character is '\0' or > '\u00FF')
        throw new ArgumentException($"PCF text is Latin-1 ended by a zero and cannot hold U+{(int)character:X4}.");

    var start = checked((int)strings.Length);
    strings.Write(Encoding.Latin1.GetBytes(text));
    strings.WriteByte(0);
    return start;
  }

  private static void _WriteMeasures(_Output output, PcfFontMeasure[] measures, bool compressed) {
    if (compressed)
      output.Int16(measures.Length);
    else
      output.Int32(measures.Length);

    foreach (var measure in measures)
      if (compressed)
        foreach (var value in (ReadOnlySpan<int>)[measure.Left, measure.Right, measure.Advance, measure.Ascent, measure.Descent])
          output.Byte(value + 128);
      else
        _WriteMeasure(output, measure);
  }

  private static void _WriteMeasure(_Output output, PcfFontMeasure measure) {
    foreach (var value in (ReadOnlySpan<int>)[measure.Left, measure.Right, measure.Advance, measure.Ascent, measure.Descent, measure.Attributes])
      output.Int16(value);
  }

  private static void _WriteAccelerators(_Output output, PcfFontFile file, PcfFontBounds bounds, PcfFontBounds? ink) {
    var (least, greatest) = (bounds.Least, bounds.Greatest);
    var fillsLine = bounds.IsConstant && greatest.Left == 0 && greatest.Right == greatest.Advance
      && greatest.Ascent == file.Ascent && greatest.Descent == file.Descent;
    var staysInside = least.Left >= 0 && bounds.Overlap <= 0
      && least.Ascent >= -file.Descent && greatest.Ascent <= file.Ascent
      && -least.Descent <= file.Ascent && greatest.Descent <= file.Descent;

    foreach (var flag in (ReadOnlySpan<bool>)[
      bounds.Overlap <= least.Left, bounds.IsConstant, fillsLine, least.Advance == greatest.Advance,
      staysInside, ink != null, bounds.IsRightToLeft, false,
    ])
      output.Byte(flag ? 1 : 0);

    output.Int32(file.Ascent);
    output.Int32(file.Descent);
    output.Int32(bounds.Overlap);
    _WriteMeasure(output, least);
    _WriteMeasure(output, greatest);
    if (ink == null)
      return;

    _WriteMeasure(output, ink.Least);
    _WriteMeasure(output, ink.Greatest);
  }

  private static void _WriteBitmaps(_Output output, PcfFontFile file) {
    var layout = file.Layout;
    Span<int> sizes = stackalloc int[PcfFontTable.Alignments];
    var chosen = BitOperations.Log2((uint)layout.RowAlignment);
    output.Int32(file.Glyphs.Count);
    foreach (var glyph in file.Glyphs) {
      output.Int32(sizes[chosen]);
      for (var i = 0; i < sizes.Length; ++i)
        sizes[i] = checked(sizes[i] + PcfFontReader.Padded(glyph.Box.Stride(1), 1 << i) * glyph.Box.Height);
    }

    foreach (var size in sizes)
      output.Int32(size);

    foreach (var glyph in file.Glyphs) {
      var stride = glyph.Box.Stride(1);
      var padded = PcfFontReader.Padded(stride, layout.RowAlignment);
      var stored = new byte[padded * glyph.Box.Height];
      for (var source = 0; source < glyph.Bitmap.Length; ++source) {
        var (row, column) = Math.DivRem(source, stride);
        var value = glyph.Bitmap[source];
        stored[PcfFontReader.Swapped(row * padded + column, stored.Length, layout.SwapUnit)] = layout.IsLeftmostHighest ? value : PcfFontReader.Mirrored(value);
      }

      output.Bytes(stored);
    }
  }

  private static void _WriteEncodings(_Output output, PcfFontFile file) {
    var glyphs = new Dictionary<ushort, int>();
    var (firstColumn, lastColumn, firstRow, lastRow) = file.Characters.Count == 0 ? (0, 0, 0, 0) : (255, 0, 255, 0);
    foreach (var (code, glyph) in file.Characters) {
      if (!glyphs.TryAdd(code, glyph))
        throw new ArgumentException($"Character {code:X4} has more than one glyph.");

      var (row, column) = (code >> 8, code & 0xFF);
      (firstColumn, lastColumn) = (Math.Min(firstColumn, column), Math.Max(lastColumn, column));
      (firstRow, lastRow) = (Math.Min(firstRow, row), Math.Max(lastRow, row));
    }

    foreach (var value in (ReadOnlySpan<int>)[firstColumn, lastColumn, firstRow, lastRow, file.DefaultCharacter])
      output.Int16(value);

    for (var row = firstRow; row <= lastRow; ++row)
      for (var column = firstColumn; column <= lastColumn; ++column)
        output.Int16(glyphs.GetValueOrDefault((ushort)(row << 8 | column), PcfFontTable.NoGlyph));
  }

  /// <summary>Collects a table in the byte order of the font.</summary>
  private sealed class _Output(bool isBigEndian) : IDisposable {
    private readonly MemoryStream _stream = new();

    public void Byte(int value) => this._stream.WriteByte((byte)value);

    public void Bytes(byte[] bytes) => this._stream.Write(bytes);

    public void Int16(int value) {
      this.Byte(isBigEndian ? value >> 8 : value);
      this.Byte(isBigEndian ? value : value >> 8);
    }

    public void Int32(int value) {
      this.Int16(isBigEndian ? value >> 16 : value);
      this.Int16(isBigEndian ? value : value >> 16);
    }

    public byte[] ToArray() => this._stream.ToArray();

    public void Dispose() => this._stream.Dispose();
  }
}
