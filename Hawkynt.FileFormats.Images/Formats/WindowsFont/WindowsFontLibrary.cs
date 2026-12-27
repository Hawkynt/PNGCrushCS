using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.WindowsFont;

/// <summary>Finds the fonts in the resources of a Windows library, and builds a 16-bit library of fonts.</summary>
/// <remarks>
/// Finding is after FreeType's <c>winfnt.c</c>, building after Simon Tatham's <c>mkwinfont</c>. A library is an
/// MS-DOS program that prints a message, followed by a header and the resources.
/// </remarks>
internal static class WindowsFontLibrary {
  private const int _HeaderPointer = 0x3C;
  private const int _Cursor = 1;
  private const int _Bitmap = 2;
  private const int _Icon = 3;
  private const int _FontDirectory = 7;
  private const int _Font = 8;
  private const int _CursorGroup = 12;
  private const int _IconGroup = 14;
  private const int _NumberedResource = 0x8000;
  private const int _LargestShift = 16;

  /// <summary>How much of a font its entry in the font directory repeats.</summary>
  private const int _RepeatedHeader = WindowsFontHeader.BitsOffset;

  public static bool IsExecutable(ReadOnlySpan<byte> data) => data.StartsWith("MZ"u8);

  /// <summary>Whether bytes open a library that is there for its fonts, or <c>null</c> where there are too few of them to say.</summary>
  /// <remarks>A 32-bit library that holds pictures as well is left to the reader of those.</remarks>
  public static bool? Matches(ReadOnlySpan<byte> data) {
    if (data.Length < _HeaderPointer + 4)
      return null;

    var header = _UInt32(data, _HeaderPointer);
    if (header + 4L > data.Length)
      return null;

    try {
      return !FindFonts(data).HasPictures;
    } catch (EndOfStreamException) {
      return null;
    } catch (InvalidDataException) {
      return false;
    }
  }

  /// <summary>Finds where the fonts start, of which there is at least one.</summary>
  /// <exception cref="EndOfStreamException">The tables that say so go on past the end of the data.</exception>
  /// <exception cref="InvalidDataException">There are no fonts, or this is no Windows library.</exception>
  public static (WindowsFontContainer Container, IReadOnlyList<int> Offsets, bool HasPictures) FindFonts(ReadOnlySpan<byte> data) {
    var header = _UInt32(data, _HeaderPointer);
    _Require(data, header, 4);
    var signature = data.Slice((int)header, 4);
    var isPortable = signature.SequenceEqual("PE\0\0"u8);
    if (!isPortable && !signature.StartsWith("NE"u8))
      throw new InvalidDataException("This program is not a Windows library, so it holds no fonts.");

    var hasPictures = false;
    var offsets = isPortable ? _FindPortable(data, header, out hasPictures) : _FindNew(data, header);
    if (offsets.Count == 0)
      throw new InvalidDataException("This Windows library holds no fonts.");

    return (isPortable ? WindowsFontContainer.PortableExecutable : WindowsFontContainer.NewExecutable, offsets, hasPictures);
  }

  private static void _Require(ReadOnlySpan<byte> data, long offset, long length) {
    if (offset + length > data.Length)
      throw new EndOfStreamException("The library ends in the middle of its tables.");
  }

  private static ushort _UInt16(ReadOnlySpan<byte> data, long offset) {
    _Require(data, offset, 2);
    return BinaryPrimitives.ReadUInt16LittleEndian(data[(int)offset..]);
  }

  private static uint _UInt32(ReadOnlySpan<byte> data, long offset) {
    _Require(data, offset, 4);
    return BinaryPrimitives.ReadUInt32LittleEndian(data[(int)offset..]);
  }

  private static List<int> _FindNew(ReadOnlySpan<byte> data, uint header) {
    var offsets = new List<int>();
    long position = header + (long)_UInt16(data, header + 0x24L);
    var shift = _UInt16(data, position);
    if (shift > _LargestShift)
      throw new InvalidDataException($"The resources cannot be aligned to 2^{shift} bytes.");

    position += 2;
    while (_UInt16(data, position) is var type and not 0) {
      var count = _UInt16(data, position + 2);
      position += 8;
      if (type == (_NumberedResource | _Font))
        for (var i = 0; i < count; ++i)
          _Add(offsets, data, (long)_UInt16(data, position + i * 12L) << shift);

      position += count * 12L;
    }

    return offsets;
  }

  private static List<int> _FindPortable(ReadOnlySpan<byte> data, uint header, out bool hasPictures) {
    hasPictures = false;
    var offsets = new List<int>();
    var sections = _UInt16(data, header + 6L);
    var optional = header + 24L;
    var table = optional + _UInt16(data, header + 20L);
    var directories = optional + _UInt16(data, optional) switch {
      0x10B => 96,
      0x20B => 112,
      var magic => throw new InvalidDataException($"Windows has no libraries of kind {magic:X}."),
    };
    if (_UInt32(data, directories - 4) < 3)
      return offsets;

    var resources = _UInt32(data, directories + 16);
    for (var i = 0; i < sections && resources != 0; ++i, table += 40) {
      var (address, length, start) = (_UInt32(data, table + 12), _UInt32(data, table + 16), _UInt32(data, table + 20));
      if (resources < address || resources - address >= length)
        continue;

      // Types hold names, names hold languages, and those point at the data. Places are counted from the
      // first directory, but the data from where the library is loaded.
      var root = start + (long)(resources - address);
      foreach (var (type, names) in _Entries(data, root, root)) {
        hasPictures |= type is _Cursor or _Bitmap or _Icon or _CursorGroup or _IconGroup;
        if (type != _Font)
          continue;

        foreach (var (_, languages) in _Entries(data, root, _Directory(root, names)))
          foreach (var (_, leaf) in _Entries(data, root, _Directory(root, languages)))
            _Add(offsets, data, _UInt32(data, root + leaf) - (long)address + start);
      }

      break;
    }

    return offsets;
  }

  private static long _Directory(long root, uint target)
    => (target & 0x80000000) != 0 ? root + (target & 0x7FFFFFFF) : throw new InvalidDataException("The library has a resource where a directory belongs.");

  private static List<(uint Name, uint Target)> _Entries(ReadOnlySpan<byte> data, long root, long directory) {
    var count = _UInt16(data, directory + 12) + _UInt16(data, directory + 14);
    _Require(data, directory + 16, count * 8L);
    var entries = new List<(uint, uint)>(count);
    for (var i = 0; i < count; ++i)
      entries.Add((_UInt32(data, directory + 16 + i * 8L), _UInt32(data, directory + 20 + i * 8L)));

    return entries;
  }

  private static void _Add(List<int> offsets, ReadOnlySpan<byte> data, long offset) {
    if (offset < 0 || offset > int.MaxValue)
      throw new InvalidDataException("The library has a font outside of itself.");

    // Directories may be shared, so a short file could name any number of fonts.
    if ((offsets.Count + 1L) * WindowsFontHeader.CommonLength > data.Length)
      throw new EndOfStreamException("The library names more fonts than it has room for.");

    offsets.Add((int)offset);
  }

  /// <summary>Puts fonts into a 16-bit library.</summary>
  public static byte[] Build(IReadOnlyList<byte[]> fonts, string name) {
    // Offsets have sixteen bits and count in units, which grow until the last font can be reached.
    var directory = _BuildDirectory(fonts);
    for (var shift = 4; shift <= _LargestShift; ++shift)
      if (_TryBuild(fonts, directory, name, shift) is { } library)
        return library;

    throw new ArgumentException("The fonts are too large for a 16-bit library.");
  }

  private static byte[]? _TryBuild(IReadOnlyList<byte[]> fonts, byte[] directory, string name, int shift) {
    const int headerSize = 0x40;
    var program = _BuildProgram();
    var module = new string([.. name.Where(char.IsAsciiLetterOrDigit).Take(8)]);
    var moduleName = _Named(module.Length == 0 ? "FONTS" : module.ToUpperInvariant());
    var description = _Named("FONTRES 100,96,96 : " + name);

    // A shift count, a type with one name, a type with a name for each font, a zero, and the name FONTDIR.
    var tableSize = 2 + 20 + 8 + 12 * fonts.Count + 2 + 8;
    var names = headerSize + tableSize;
    var entries = names + moduleName.Length;
    var descriptions = entries + 2;
    var position = _Align((long)program.Length + descriptions + description.Length, shift);

    using var table = new MemoryStream();
    using var resources = new MemoryStream();
    var fits = true;
    void Add(byte[] content, int flags, int id) {
      var (start, length) = (position + resources.Length, _Align(content.Length, shift));
      fits &= start >> shift <= ushort.MaxValue && length >> shift <= ushort.MaxValue;
      _Words(table, (int)(start >> shift), (int)(length >> shift), flags, id, 0, 0);
      resources.Write(content);
      resources.Write(new byte[length - content.Length]);
    }

    _Words(table, shift, _NumberedResource | _FontDirectory, 1, 0, 0);
    Add(directory, 0x0C50, tableSize - 8);
    _Words(table, _NumberedResource | _Font, fonts.Count, 0, 0);
    for (var i = 0; i < fonts.Count && fits; ++i)
      Add(fonts[i], 0x1C30, _NumberedResource | (i + 1));

    if (!fits)
      return null;

    _Words(table, 0);
    table.Write("\u0007FONTDIR"u8);

    using var library = new MemoryStream();
    library.Write(program);
    library.Write("NE\u0005\u000A"u8);
    _Words(library, entries, 2, 0, 0, 0x8308, 0, 0, 0, 0, 0, 0, 0, 0, 0, description.Length);
    _Words(library, headerSize, headerSize, names, entries, entries);
    var absolute = program.Length + descriptions;
    _Words(library, absolute & 0xFFFF, absolute >> 16, 0, shift, 0, 0x0802, 0, 0, 0, 0x0300);
    table.WriteTo(library);
    library.Write(moduleName);
    _Words(library, 0);
    library.Write(description);
    library.SetLength(position);
    library.Position = position;
    resources.WriteTo(library);
    return library.ToArray();
  }

  private static long _Align(long length, int shift) => (length + (1L << shift) - 1) >> shift << shift;

  private static void _Words(Stream target, params ReadOnlySpan<int> values) {
    foreach (var value in values) {
      target.WriteByte((byte)value);
      target.WriteByte((byte)(value >> 8));
    }
  }

  /// <summary>A table of one name: its length, itself, an ordinal, and the end of the table.</summary>
  private static byte[] _Named(string name) {
    var text = Encoding.Latin1.GetBytes(name.Length > byte.MaxValue ? name[..byte.MaxValue] : name);
    return [(byte)text.Length, .. text, 0, 0, 0];
  }

  /// <summary>What Windows looks at to learn which fonts there are without loading them.</summary>
  private static byte[] _BuildDirectory(IReadOnlyList<byte[]> fonts) {
    using var directory = new MemoryStream();
    _Words(directory, fonts.Count);
    for (var i = 0; i < fonts.Count; ++i) {
      var font = fonts[i];
      _Words(directory, i + 1);
      directory.Write(font, 0, _RepeatedHeader);
      foreach (var field in (ReadOnlySpan<int>)[WindowsFontHeader.Device, WindowsFontHeader.Face]) {
        var offset = BinaryPrimitives.ReadInt32LittleEndian(font.AsSpan(field));
        if (offset != 0) {
          var text = font.AsSpan(offset);
          directory.Write(text[..text.IndexOf((byte)0)]);
        }

        directory.WriteByte(0);
      }
    }

    return directory.ToArray();
  }

  /// <summary>The program MS-DOS runs when the library is started there.</summary>
  private static byte[] _BuildProgram() {
    const int size = 0x80;
    using var program = new MemoryStream();
    program.Write("MZ"u8);
    // Bytes in the last page, pages, relocations, paragraphs of header, least and most memory, stack at 0:100h,
    // checksum, start at 0:0, relocations after the header.
    _Words(program, size, 1, 0, 4, 0x10, 0xFFFF, 0, 0x100, 0, 0, 0, 0x40);
    program.SetLength(_HeaderPointer);
    program.Position = _HeaderPointer;
    _Words(program, size, 0);
    // mov dx,14; push cs; pop ds; mov ah,9; int 21h; mov ax,4C01h; int 21h
    program.Write([0xBA, 0x0E, 0x00, 0x0E, 0x1F, 0xB4, 0x09, 0xCD, 0x21, 0xB8, 0x01, 0x4C, 0xCD, 0x21]);
    program.Write("This is a library of fonts for Windows.\r\n$"u8);
    program.SetLength(size);
    return program.ToArray();
  }
}
