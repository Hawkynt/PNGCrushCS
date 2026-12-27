using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace FileFormat.PcScreenFont;

/// <summary>Writes a console font in the version it states, under gzip where it was read from there.</summary>
public static class PcScreenFontWriter {

  public static byte[] ToBytes(PcScreenFontFile file) {
    _Validate(file);

    using var output = new MemoryStream();
    if (file.Version == 1)
      _WriteVersion1Header(output, file);
    else
      _WriteVersion2Header(output, file);

    output.Write(file.GlyphData);
    if (file.UnicodeTable is { } table)
      foreach (var entry in table)
        if (file.Version == 1)
          _WriteVersion1Entry(output, entry);
        else
          _WriteVersion2Entry(output, entry);

    output.Write(file.TrailingData ?? []);
    return file.IsCompressed ? Pack(output) : output.ToArray();
  }

  private static void _Validate(PcScreenFontFile file) {
    if (file.Version is not (1 or 2))
      throw new ArgumentException($"There is no PSF version {file.Version}.", nameof(file));
    if (file.GlyphWidth < 1 || file.GlyphHeight < 1 || file.GlyphCount < 1)
      throw new ArgumentException($"{file.GlyphCount} glyphs of {file.GlyphWidth}x{file.GlyphHeight} are no font.", nameof(file));
    if (file.Version == 1 && (file.GlyphWidth != PcScreenFontFile.Version1GlyphWidth || file.GlyphHeight > byte.MaxValue || file.GlyphCount is not (256 or 512)))
      throw new ArgumentException($"PSF1 holds 256 or 512 glyphs, 8 wide and at most 255 tall, not {file.GlyphCount} of {file.GlyphWidth}x{file.GlyphHeight}.", nameof(file));
    if (file.GlyphData == null || file.GlyphData.Length != (long)file.BytesPerGlyph * file.GlyphCount)
      throw new ArgumentException($"{file.GlyphCount} glyphs of {file.GlyphWidth}x{file.GlyphHeight} take {(long)file.BytesPerGlyph * file.GlyphCount} bytes, not {file.GlyphData?.Length ?? 0}.", nameof(file));
    if (file.UnicodeTable is { } table && table.Count != file.GlyphCount)
      throw new ArgumentException($"The Unicode table has {table.Count} entries for {file.GlyphCount} glyphs.", nameof(file));
  }

  private static void _WriteVersion1Header(MemoryStream output, PcScreenFontFile file) {
    var mode = file.GlyphCount == 512 ? PcScreenFontHeader.Version1Has512 : 0;
    if (file.UnicodeTable != null) {
      // Either bit announces a table, and a file may state the one for sequences alone.
      var stated = (int)file.Flags & (PcScreenFontHeader.Version1HasTable | PcScreenFontHeader.Version1HasSequences);
      mode |= stated != 0 ? stated : PcScreenFontHeader.Version1HasTable;
    }

    output.Write(PcScreenFontHeader.Version1Magic);
    output.WriteByte((byte)mode);
    output.WriteByte((byte)file.GlyphHeight);
  }

  private static void _WriteVersion2Header(MemoryStream output, PcScreenFontFile file) {
    var extension = file.HeaderExtension ?? [];
    ReadOnlySpan<uint> words = [
      0,
      (uint)(PcScreenFontHeader.Version2Size + extension.Length),
      (file.Flags & ~PcScreenFontHeader.Version2HasTable) | (file.UnicodeTable != null ? PcScreenFontHeader.Version2HasTable : 0),
      (uint)file.GlyphCount,
      (uint)file.BytesPerGlyph,
      (uint)file.GlyphHeight,
      (uint)file.GlyphWidth,
    ];

    output.Write(PcScreenFontHeader.Version2Magic);
    Span<byte> bytes = stackalloc byte[4];
    foreach (var word in words) {
      BinaryPrimitives.WriteUInt32LittleEndian(bytes, word);
      output.Write(bytes);
    }

    output.Write(extension);
  }

  private static void _WriteVersion1Entry(MemoryStream output, PcScreenFontCharacters entry) {
    _WriteVersion1(output, entry.CodePoints);
    foreach (var sequence in entry.Sequences ?? []) {
      _WriteUnit(output, PcScreenFontReader.Version1Sequence);
      _WriteVersion1(output, sequence);
    }

    _WriteUnit(output, PcScreenFontReader.Version1End);
  }

  private static void _WriteVersion1(MemoryStream output, IReadOnlyList<int>? codePoints) {
    foreach (var codePoint in codePoints ?? []) {
      if (codePoint is < 0 or >= PcScreenFontReader.Version1Sequence)
        throw new ArgumentException($"A PSF1 Unicode table cannot name U+{codePoint:X4}.");

      _WriteUnit(output, (ushort)codePoint);
    }
  }

  private static void _WriteUnit(MemoryStream output, ushort unit) {
    output.WriteByte((byte)unit);
    output.WriteByte((byte)(unit >> 8));
  }

  private static void _WriteVersion2Entry(MemoryStream output, PcScreenFontCharacters entry) {
    _WriteVersion2(output, entry.CodePoints);
    foreach (var sequence in entry.Sequences ?? []) {
      output.WriteByte(PcScreenFontReader.Version2Sequence);
      _WriteVersion2(output, sequence);
    }

    output.WriteByte(PcScreenFontReader.Version2End);
  }

  private static void _WriteVersion2(MemoryStream output, IReadOnlyList<int>? codePoints) {
    Span<byte> bytes = stackalloc byte[4];
    foreach (var codePoint in codePoints ?? []) {
      if (!Rune.TryCreate(codePoint, out var rune))
        throw new ArgumentException($"A PSF2 Unicode table cannot name U+{codePoint:X4}.");

      output.Write(bytes[..rune.EncodeToUtf8(bytes)]);
    }
  }

  /// <summary>Puts a font under gzip.</summary>
  internal static byte[] Pack(MemoryStream font) {
    using var packed = new MemoryStream();
    using (var gzip = new GZipStream(packed, CompressionLevel.SmallestSize, true)) {
      font.Position = 0;
      font.CopyTo(gzip);
    }

    return packed.ToArray();
  }
}
