using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.UnifontHex;

namespace FileFormat.GrubFont;

/// <summary>Writes fonts of GRUB 2.</summary>
public static class GrubFontWriter {

  /// <summary>The length <c>DATA</c> states: whatever follows.</summary>
  private const uint _ToTheEnd = 0xFFFFFFFF;

  public static byte[] ToBytes(GrubFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Glyphs.Count == 0)
      throw new ArgumentException("A font needs a glyph.", nameof(file));

    var glyphs = file.Glyphs.OrderBy(static glyph => glyph.Code).ToArray();
    for (var i = 0; i < glyphs.Length; ++i) {
      _Check(glyphs[i]);
      if (i > 0 && glyphs[i - 1].Code == glyphs[i].Code)
        throw new ArgumentException($"There are two glyphs of {glyphs[i].Code:X4}.", nameof(file));
    }

    using var stream = new MemoryStream();
    stream.Write(GrubFontReader.Magic);
    _WriteText(stream, "NAME", file.Name);
    _WriteText(stream, "FAMI", file.Family);
    _WriteText(stream, "WEIG", file.Weight);
    _WriteText(stream, "SLAN", file.Slant);
    _WriteNumber(stream, "PTSZ", file.PointSize);
    _WriteNumber(stream, "MAXW", glyphs.Max(static glyph => glyph.Box.Width));
    _WriteNumber(stream, "MAXH", glyphs.Max(static glyph => glyph.Box.Height));
    _WriteNumber(stream, "ASCE", file.Ascent);
    _WriteNumber(stream, "DESC", file.Descent);
    foreach (var (name, data) in file.OtherSections) {
      if (name.Length != 4 || name.Any(static letter => letter > 0xFF) || GrubFontReader.IsKnown(name))
        throw new ArgumentException($"A section cannot be added under the name \"{name}\".", nameof(file));

      _WriteSection(stream, name, data);
    }

    var index = new byte[checked(glyphs.Length * GrubFontReader.IndexEntrySize)];
    var offset = stream.Position + 2 * GrubFontReader.SectionHeaderSize + index.Length;
    for (var i = 0; i < glyphs.Length; ++i) {
      var entry = index.AsSpan(i * GrubFontReader.IndexEntrySize);
      var box = glyphs[i].Box;
      BinaryPrimitives.WriteUInt32BigEndian(entry, glyphs[i].Code);
      BinaryPrimitives.WriteUInt32BigEndian(entry[5..], checked((uint)offset));
      offset += GrubFontReader.GlyphHeaderSize + PackedRows.Size(box.Width, box.Height);
    }

    _WriteSection(stream, "CHIX", index);
    _WriteHeader(stream, "DATA", _ToTheEnd);
    Span<byte> head = stackalloc byte[GrubFontReader.GlyphHeaderSize];
    foreach (var glyph in glyphs) {
      var box = glyph.Box;
      BinaryPrimitives.WriteUInt16BigEndian(head, (ushort)box.Width);
      BinaryPrimitives.WriteUInt16BigEndian(head[2..], (ushort)box.Height);
      BinaryPrimitives.WriteInt16BigEndian(head[4..], (short)box.X);
      BinaryPrimitives.WriteInt16BigEndian(head[6..], (short)box.Y);
      BinaryPrimitives.WriteInt16BigEndian(head[8..], (short)glyph.AdvanceWidth);
      stream.Write(head);
      if (!box.IsEmpty)
        stream.Write(PackedRows.Pack(glyph.Bitmap, box.Width, box.Height));
    }

    return stream.ToArray();
  }

  private static void _Check(GrubFontGlyph glyph) {
    var box = glyph.Box;
    if (glyph.CodePoint is < 0 or > UnicodeNumbering.Last || (uint)glyph.Joining > 3)
      throw new ArgumentException($"There is no character {glyph.CodePoint:X4} with a joining of {glyph.Joining}.");
    if (box.Width is < 0 or > ushort.MaxValue || box.Height is < 0 or > ushort.MaxValue
        || box.X != (short)box.X || box.Y != (short)box.Y || glyph.AdvanceWidth != (short)glyph.AdvanceWidth)
      throw new ArgumentException($"The glyph of {glyph.CodePoint:X4} cannot have a box of {box} and an advance of {glyph.AdvanceWidth}.");
    if (!box.IsEmpty && glyph.Bitmap.Length < (long)box.Stride(1) * box.Height)
      throw new ArgumentException($"The bitmap of {glyph.CodePoint:X4} is shorter than {box.Width}x{box.Height} pixels.");
  }

  private static void _WriteHeader(Stream stream, string name, uint length) {
    Span<byte> header = stackalloc byte[GrubFontReader.SectionHeaderSize];
    Encoding.Latin1.GetBytes(name, header);
    BinaryPrimitives.WriteUInt32BigEndian(header[4..], length);
    stream.Write(header);
  }

  private static void _WriteSection(Stream stream, string name, ReadOnlySpan<byte> data) {
    _WriteHeader(stream, name, (uint)data.Length);
    stream.Write(data);
  }

  private static void _WriteText(Stream stream, string name, string? text) {
    if (text == null)
      return;
    if (text.Contains('\0'))
      throw new ArgumentException($"The text of {name} holds a zero, which would end it.");

    _WriteSection(stream, name, [.. Encoding.UTF8.GetBytes(text), 0]);
  }

  private static void _WriteNumber(Stream stream, string name, int? number) {
    if (number is not { } value)
      return;
    if (value is < 0 or > ushort.MaxValue)
      throw new ArgumentException($"{name} cannot be {value}.");

    _WriteSection(stream, name, [(byte)(value >> 8), (byte)value]);
  }
}
