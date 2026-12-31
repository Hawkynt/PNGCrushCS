using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.TheDrawFont;

/// <summary>Writes fonts as a .tdf file. See SPEC.md.</summary>
public static class TheDrawFontWriter {

  public static byte[] ToBytes(TheDrawFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Fonts.Count == 0)
      throw new ArgumentException("A file needs at least one font.", nameof(file));

    using var target = new MemoryStream();
    target.Write(TheDrawFontFile.Signature);
    Span<byte> header = stackalloc byte[TheDrawFontReader.HeaderSize];
    foreach (var font in file.Fonts) {
      if (font.NameField.Length != TheDrawFont.NameSize || font.NameLength > TheDrawFont.NameSize || font.Unused.Length != TheDrawFont.UnusedSize || font.Offsets.Length != TheDrawFont.CharacterCount)
        throw new ArgumentException("A font has fields of a wrong size.", nameof(file));
      if (font.Letters.Length > ushort.MaxValue)
        throw new ArgumentException($"The letters of a font take {font.Letters.Length} bytes, {ushort.MaxValue} is the most.", nameof(file));

      TheDrawFontReader.FontMark.CopyTo(header);
      header[4] = font.NameLength;
      font.NameField.CopyTo(header[5..]);
      font.Unused.CopyTo(header[17..]);
      header[21] = (byte)font.Type;
      header[22] = font.Spacing;
      BinaryPrimitives.WriteUInt16LittleEndian(header[23..], (ushort)font.Letters.Length);
      for (var i = 0; i < font.Offsets.Length; ++i)
        BinaryPrimitives.WriteUInt16LittleEndian(header[(25 + i * 2)..], font.Offsets[i]);

      target.Write(header);
      target.Write(font.Letters);
    }

    target.Write(file.TrailingData);
    return target.ToArray();
  }
}
