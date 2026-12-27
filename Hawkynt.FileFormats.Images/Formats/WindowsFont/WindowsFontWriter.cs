using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.WindowsFont;

/// <summary>Writes Windows bitmap and vector fonts, alone (.fnt) or in a 16-bit library (.fon).</summary>
/// <remarks>Fonts read from a 32-bit library are written into a 16-bit one, which every Windows with bitmap fonts reads.</remarks>
public static class WindowsFontWriter {
  private const int _LongestLibraryName = 200;

  public static byte[] ToBytes(WindowsFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Strikes is not { Count: > 0 })
      throw new ArgumentException("There is no font to write.", nameof(file));

    if (file.Container == WindowsFontContainer.None)
      return file.Strikes.Count == 1
        ? _WriteStrike(file.Strikes[0])
        : throw new ArgumentException($"{file.Strikes.Count} fonts need a library to be kept in.", nameof(file));

    var name = file.Strikes[0].FaceName;
    return WindowsFontLibrary.Build([.. file.Strikes.Select(_WriteStrike)], name.Length > _LongestLibraryName ? name[.._LongestLibraryName] : name);
  }

  private static byte[] _WriteStrike(WindowsFontStrike strike) {
    _Validate(strike);
    var tableStart = WindowsFontHeader.TableStart(strike.Version);
    var (table, bits, widthBytes) = strike switch {
      { IsVector: true } => _WriteStrokes(strike),
      { Version: 0x100 } => _WriteRows(strike),
      _ => _WriteColumns(strike, tableStart),
    };

    // The glyphs have to start at an even place.
    var bitsStart = _Even(tableStart + (long)table.Length);
    var faceStart = bitsStart + bits.Length;
    var size = faceStart + strike.FaceName.Length + 1;
    var deviceStart = 0L;
    if (strike.DeviceName.Length != 0) {
      deviceStart = size;
      size += strike.DeviceName.Length + 1;
    }

    // FreeType reads as much as a header of version 3 takes before it looks at the version.
    size = Math.Max(size, WindowsFontHeader.TableStart(0x300));
    if (size > Array.MaxLength)
      throw new ArgumentException("The font is too large to write.");

    var font = new byte[size];
    void Put16(int offset, int value) => BinaryPrimitives.WriteUInt16LittleEndian(font.AsSpan(offset), (ushort)value);
    void Put32(int offset, long value) => BinaryPrimitives.WriteUInt32LittleEndian(font.AsSpan(offset), (uint)value);

    Put16(0, strike.Version);
    Put32(WindowsFontHeader.Size, size);
    Encoding.Latin1.GetBytes(strike.Copyright, font.AsSpan(WindowsFontHeader.Copyright));
    Put16(WindowsFontHeader.Type, strike.TypeFlags | (strike.IsVector ? WindowsFontHeader.VectorType : 0));
    Put16(WindowsFontHeader.Points, strike.Points);
    Put16(WindowsFontHeader.VerticalResolution, strike.VerticalResolution);
    Put16(WindowsFontHeader.HorizontalResolution, strike.HorizontalResolution);
    Put16(WindowsFontHeader.Ascent, strike.Ascent);
    Put16(WindowsFontHeader.InternalLeading, strike.InternalLeading);
    Put16(WindowsFontHeader.ExternalLeading, strike.ExternalLeading);
    font[WindowsFontHeader.Italic] = strike.IsItalic ? (byte)1 : (byte)0;
    font[WindowsFontHeader.Underline] = strike.IsUnderlined ? (byte)1 : (byte)0;
    font[WindowsFontHeader.StrikeOut] = strike.IsStruckOut ? (byte)1 : (byte)0;
    Put16(WindowsFontHeader.Weight, strike.Weight);
    font[WindowsFontHeader.CharacterSet] = strike.CharacterSet;
    Put16(WindowsFontHeader.PixelWidth, strike.PixelWidth);
    Put16(WindowsFontHeader.PixelHeight, strike.PixelHeight);
    font[WindowsFontHeader.PitchAndFamily] = strike.PitchAndFamily;
    Put16(WindowsFontHeader.AverageWidth, strike.AverageWidth);
    Put16(WindowsFontHeader.MaximumWidth, strike.MaximumWidth);
    font[WindowsFontHeader.FirstCharacter] = strike.FirstCharacter;
    font[WindowsFontHeader.LastCharacter] = (byte)(strike.FirstCharacter + strike.Glyphs.Count - 1);
    font[WindowsFontHeader.DefaultCharacter] = strike.DefaultCharacter;
    font[WindowsFontHeader.BreakCharacter] = strike.BreakCharacter;
    Put16(WindowsFontHeader.WidthBytes, widthBytes);
    Put32(WindowsFontHeader.Device, deviceStart);
    Put32(WindowsFontHeader.Face, faceStart);
    Put32(WindowsFontHeader.BitsOffset, bitsStart);
    if (strike.Version == 0x300) {
      Put32(WindowsFontHeader.Flags, strike.Flags);
      Put16(WindowsFontHeader.SpaceBefore, strike.SpaceBefore);
      Put16(WindowsFontHeader.SpaceWithin, strike.SpaceWithin);
      Put16(WindowsFontHeader.SpaceAfter, strike.SpaceAfter);
    }

    table.CopyTo(font, tableStart);
    bits.CopyTo(font, bitsStart);
    Encoding.Latin1.GetBytes(strike.FaceName, font.AsSpan((int)faceStart));
    if (deviceStart != 0)
      Encoding.Latin1.GetBytes(strike.DeviceName, font.AsSpan((int)deviceStart));

    return font;
  }

  private static long _Even(long value) => value + 1 & ~1L;

  private static void _Validate(WindowsFontStrike strike) {
    if (strike.Version is not (0x100 or 0x200 or 0x300))
      throw new ArgumentException($"There is no version {strike.Version:X} of Windows fonts.");
    if (strike.Glyphs is not { Count: > 0 } || strike.FirstCharacter + strike.Glyphs.Count > 256)
      throw new ArgumentException($"A Windows font has 1 to 256 characters and none past the 255th, not {strike.Glyphs?.Count ?? 0} from {strike.FirstCharacter}.");
    if (strike.PixelHeight == 0)
      throw new ArgumentException("The characters have no height.");
    if ((strike.TypeFlags & (WindowsFontHeader.VectorType | WindowsFontHeader.InMemoryType)) != 0)
      throw new ArgumentException($"The type {strike.TypeFlags:X} says that the glyphs are something else than they are.");
    if (!strike.IsVector && (strike.Flags & WindowsFontHeader.OtherGlyphFlags) != 0)
      throw new ArgumentException($"The flags {strike.Flags:X} ask for spacing of every glyph or for colours, which are not written.");
    if (strike.Copyright.Length > WindowsFontHeader.CopyrightLength)
      throw new ArgumentException($"The copyright notice has room for {WindowsFontHeader.CopyrightLength} characters, not {strike.Copyright.Length}.");
    foreach (var text in (string[])[strike.Copyright, strike.FaceName, strike.DeviceName])
      if (text.Any(character => character is '\0' or > '\u00FF'))
        throw new ArgumentException($"'{text}' has characters a Windows font cannot hold.");

    var isFixed = strike.PixelWidth != 0 && (strike.IsVector || strike.Version == 0x100);
    for (var i = 0; i < strike.Glyphs.Count; ++i) {
      var glyph = strike.Glyphs[i];
      var length = strike.IsVector ? 0 : (glyph.Width + 7L) / 8 * strike.PixelHeight;
      if (glyph.Bitmap.Length != length)
        throw new ArgumentException($"Character {i} of {glyph.Width}x{strike.PixelHeight} takes {length} bytes, not {glyph.Bitmap.Length}.");
      if (isFixed && glyph.Width != strike.PixelWidth)
        throw new ArgumentException($"Character {i} is {glyph.Width} wide in a font where all are {strike.PixelWidth}.");
      if (!strike.IsVector && glyph.Strokes.Count != 0)
        throw new ArgumentException($"Character {i} of a raster font has strokes.");
    }
  }

  private static byte[] _Table(int entries, int entrySize, Action<int, byte[]> write) {
    var table = new byte[entries * entrySize];
    for (var i = 0; i < entries; ++i)
      write(i, table);

    return table;
  }

  private static ushort _Offset(long offset) => offset <= ushort.MaxValue
    ? (ushort)offset
    : throw new ArgumentException("The glyphs take more than the 64 KiB this version of the format can reach; version 3 can.");

  /// <summary>Version 1 keeps a single picture of all characters side by side, and where in it each starts.</summary>
  private static (byte[] Table, byte[] Bits, int WidthBytes) _WriteRows(WindowsFontStrike strike) {
    var starts = new long[strike.Glyphs.Count + 1];
    for (var i = 0; i < strike.Glyphs.Count; ++i)
      starts[i + 1] = starts[i] + strike.Glyphs[i].Width;

    var rowBytes = _Offset(_Even((starts[^1] + 7) / 8));
    var bits = new byte[(long)rowBytes * strike.PixelHeight];
    for (var i = 0; i < strike.Glyphs.Count; ++i) {
      var glyph = strike.Glyphs[i];
      var stride = (glyph.Width + 7) / 8;
      for (var y = 0; y < strike.PixelHeight; ++y)
        for (var x = 0; x < glyph.Width; ++x)
          if ((glyph.Bitmap[y * stride + (x >> 3)] & (0x80 >> (x & 7))) != 0) {
            var target = starts[i] + x;
            bits[y * (long)rowBytes + (target >> 3)] |= (byte)(0x80 >> (int)(target & 7));
          }
    }

    var table = strike.PixelWidth != 0 ? [] : _Table(starts.Length, 2, (i, target)
      => BinaryPrimitives.WriteUInt16LittleEndian(target.AsSpan(i * 2), _Offset(starts[i])));
    return (table, bits, rowBytes);
  }

  /// <summary>Versions 2 and 3 keep every character on its own, eight pixels wide strips one after the other.</summary>
  private static (byte[] Table, byte[] Bits, int WidthBytes) _WriteColumns(WindowsFontStrike strike, int tableStart) {
    var height = strike.PixelHeight;
    var widths = strike.Glyphs.Select(glyph => glyph.Width).Append(strike.AbsoluteSpaceWidth).ToArray();
    var entry = strike.Version == 0x200 ? 4 : 6;
    var offsets = new long[widths.Length + 1];
    offsets[0] = _Even(tableStart + (long)widths.Length * entry);
    for (var i = 0; i < widths.Length; ++i)
      offsets[i + 1] = offsets[i] + (widths[i] + 7L) / 8 * height;

    var size = offsets[^1] - offsets[0];
    if (size > Array.MaxLength)
      throw new ArgumentException("The font is too large to write.");

    var bits = new byte[size];
    for (var i = 0; i < strike.Glyphs.Count; ++i) {
      var bitmap = strike.Glyphs[i].Bitmap;
      var stride = (widths[i] + 7) / 8;
      var start = (int)(offsets[i] - offsets[0]);
      for (var source = 0; source < bitmap.Length; ++source) {
        var (y, column) = Math.DivRem(source, stride);
        bits[start + column * height + y] = bitmap[source];
      }
    }

    var table = _Table(widths.Length, entry, (i, target) => {
      BinaryPrimitives.WriteUInt16LittleEndian(target.AsSpan(i * entry), widths[i]);
      if (entry == 4)
        BinaryPrimitives.WriteUInt16LittleEndian(target.AsSpan(i * entry + 2), _Offset(offsets[i]));
      else
        BinaryPrimitives.WriteUInt32LittleEndian(target.AsSpan(i * entry + 2), (uint)offsets[i]);
    });

    // Nothing reads the width of the rows here any more, so one that does not fit is no loss.
    return (table, bits, (int)Math.Min(_Even(size / height), ushort.MaxValue - 1));
  }

  private static (byte[] Table, byte[] Bits, int WidthBytes) _WriteStrokes(WindowsFontStrike strike) {
    if (strike.PixelHeight > WindowsFontHeader.LargestByteGrid || strike.MaximumWidth > WindowsFontHeader.LargestByteGrid)
      throw new ArgumentException($"Vector fonts are written on grids of up to {WindowsFontHeader.LargestByteGrid} pixels, not {strike.MaximumWidth}x{strike.PixelHeight}.");

    using var bits = new MemoryStream();
    var starts = new List<long>(strike.Glyphs.Count + 1);
    foreach (var glyph in strike.Glyphs) {
      starts.Add(bits.Length);
      foreach (var (isPenUp, x, y) in glyph.Strokes) {
        if (x == sbyte.MinValue)
          throw new ArgumentException($"A stroke cannot go {x} pixels across, since that number lifts the pen.");
        if (isPenUp)
          bits.WriteByte(0x80);

        bits.WriteByte((byte)x);
        bits.WriteByte((byte)y);
      }
    }

    starts.Add(bits.Length);
    var entry = strike.PixelWidth == 0 ? 4 : 2;
    var table = _Table(starts.Count, entry, (i, target) => {
      BinaryPrimitives.WriteUInt16LittleEndian(target.AsSpan(i * entry), _Offset(starts[i]));
      if (entry == 4 && i < strike.Glyphs.Count)
        BinaryPrimitives.WriteUInt16LittleEndian(target.AsSpan(i * entry + 2), strike.Glyphs[i].Width);
    });
    return (table, bits.ToArray(), 0);
  }
}
