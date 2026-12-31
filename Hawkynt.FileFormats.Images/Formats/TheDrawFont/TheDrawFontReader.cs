using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.TheDrawFont;

/// <summary>Reads the fonts of a .tdf file. See SPEC.md.</summary>
public static class TheDrawFontReader {

  /// <summary>The bytes of a font before its letters.</summary>
  internal const int HeaderSize = 213;

  internal static ReadOnlySpan<byte> FontMark => [0x55, 0xAA, 0x00, 0xFF];

  public static TheDrawFontFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("TheDraw font not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static TheDrawFontFile FromStream(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    using var copy = new MemoryStream();
    stream.CopyTo(copy);
    return FromSpan(copy.GetBuffer().AsSpan(0, (int)copy.Length));
  }

  public static TheDrawFontFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static TheDrawFontFile FromSpan(ReadOnlySpan<byte> data) {
    if (!data.StartsWith(TheDrawFontFile.Signature))
      throw new InvalidDataException($"{TheDrawFontFile.FormatName}: the file does not start as one.");

    var rest = data[TheDrawFontFile.Signature.Length..];
    List<TheDrawFont> fonts = [];
    while (rest.StartsWith(FontMark)) {
      fonts.Add(_ReadFont(rest, out var size));
      rest = rest[size..];
    }

    return fonts.Count == 0
      ? throw new InvalidDataException($"{TheDrawFontFile.FormatName}: there is no font in the file.")
      : new() { Fonts = fonts, TrailingData = rest.ToArray() };
  }

  private static TheDrawFont _ReadFont(ReadOnlySpan<byte> data, out int size) {
    if (data.Length < HeaderSize)
      throw new InvalidDataException($"{TheDrawFontFile.FormatName}: a font is cut off in its header.");

    size = HeaderSize + BinaryPrimitives.ReadUInt16LittleEndian(data[23..]);
    if (data.Length < size)
      throw new InvalidDataException($"{TheDrawFontFile.FormatName}: a font has {size} bytes, but {data.Length} are left.");
    if (data[4] > TheDrawFont.NameSize)
      throw new InvalidDataException($"{TheDrawFontFile.FormatName}: a name of {data[4]} characters, {TheDrawFont.NameSize} is the most.");
    if (data[21] > (byte)TheDrawFontType.Color)
      throw new InvalidDataException($"{TheDrawFontFile.FormatName}: there is no type {data[21]}.");

    var offsets = new ushort[TheDrawFont.CharacterCount];
    for (var i = 0; i < offsets.Length; ++i) {
      offsets[i] = BinaryPrimitives.ReadUInt16LittleEndian(data[(25 + i * 2)..]);
      if (offsets[i] != TheDrawFont.NoLetter && HeaderSize + offsets[i] + 2 > size)
        throw new InvalidDataException($"{TheDrawFontFile.FormatName}: the letter for '{(char)(TheDrawFont.FirstCharacter + i)}' starts outside of the font.");
    }

    return new() {
      NameLength = data[4],
      NameField = data.Slice(5, TheDrawFont.NameSize).ToArray(),
      Unused = data.Slice(17, TheDrawFont.UnusedSize).ToArray(),
      Type = (TheDrawFontType)data[21],
      Spacing = data[22],
      Offsets = offsets,
      Letters = data[HeaderSize..size].ToArray(),
    };
  }
}
