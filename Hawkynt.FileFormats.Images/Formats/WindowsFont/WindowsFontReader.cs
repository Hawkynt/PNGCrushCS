using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.WindowsFont;

/// <summary>Reads Windows bitmap and vector fonts, alone or in the libraries they are kept in.</summary>
public static class WindowsFontReader {

  /// <summary>How many bytes of pictures a file may ask for however short it is.</summary>
  private const int _AlwaysAllowed = 1 << 22;

  /// <summary>How many bytes of pictures a byte of the file may stand for.</summary>
  private const int _MaximumExpansion = 64;

  public static WindowsFontFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Windows font not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static WindowsFontFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static WindowsFontFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static WindowsFontFile FromSpan(ReadOnlySpan<byte> data) {
    // Several resources and several characters may share their bytes, so what they add up to is limited.
    var budget = Math.Max(_AlwaysAllowed, (long)data.Length * _MaximumExpansion);
    if (!WindowsFontLibrary.IsExecutable(data))
      return new() { Strikes = [_ReadStrike(data, ref budget)] };

    WindowsFontContainer container;
    IReadOnlyList<int> offsets;
    try {
      (container, offsets, _) = WindowsFontLibrary.FindFonts(data);
    } catch (EndOfStreamException failure) {
      throw new InvalidDataException(failure.Message, failure);
    }

    var strikes = new WindowsFontStrike[offsets.Count];
    for (var i = 0; i < strikes.Length; ++i)
      strikes[i] = _ReadStrike(_From(data, offsets[i]), ref budget);

    return new() { Container = container, Strikes = strikes };
  }

  /// <summary>Works out how many fonts there are and the size of the first one's sheet, which takes only the start of a file.</summary>
  internal static (int Width, int Height, int Count) Measure(ReadOnlySpan<byte> data) {
    var budget = Math.Max(_AlwaysAllowed, (long)data.Length * _MaximumExpansion);
    var count = 1;
    if (WindowsFontLibrary.IsExecutable(data)) {
      var (_, offsets, _) = WindowsFontLibrary.FindFonts(data);
      count = offsets.Count;
      data = _From(data, offsets[0]);
    }

    var strike = _ReadHeader(data);
    // A raster font is measured by its table, a vector font by its strokes.
    strike = strike with { Glyphs = strike.IsVector ? _ReadStrokes(_Frame(data), strike) : _ReadWidths(data, strike, out _, out _) };
    var (width, height) = _CheckSheet(strike, budget);
    return (width, height, count);
  }

  private static ReadOnlySpan<byte> _From(ReadOnlySpan<byte> library, int offset)
    => offset < library.Length ? library[offset..] : throw new InvalidDataException("The library ends before one of its fonts.");

  private static ushort _UInt16(ReadOnlySpan<byte> data, long offset)
    => offset + 2 <= data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(data[(int)offset..]) : throw _CutOff();

  private static uint _UInt32(ReadOnlySpan<byte> data, long offset)
    => offset + 4 <= data.Length ? BinaryPrimitives.ReadUInt32LittleEndian(data[(int)offset..]) : throw _CutOff();

  private static InvalidDataException _CutOff() => new("The font ends in the middle of its tables.");

  /// <summary>Cuts a font to the size it states.</summary>
  private static ReadOnlySpan<byte> _Frame(ReadOnlySpan<byte> data) {
    var size = _UInt32(data, WindowsFontHeader.Size);
    return size <= data.Length
      ? data[..(int)size]
      : throw new InvalidDataException($"The font states a size of {size} bytes, of which there are {data.Length}.");
  }

  private static WindowsFontStrike _ReadStrike(ReadOnlySpan<byte> data, ref long budget) {
    var strike = _ReadHeader(data);
    var font = _Frame(data);
    strike = strike with {
      DeviceName = _ReadName(font, WindowsFontHeader.Device),
      FaceName = _ReadName(font, WindowsFontHeader.Face),
    };

    if (strike.IsVector) {
      strike = strike with { Glyphs = _ReadStrokes(font, strike) };
      var (width, height) = _CheckSheet(strike, budget);
      budget -= (long)width * height / 8;
      return strike;
    }

    var glyphs = _ReadWidths(font, strike, out var offsets, out var absoluteSpace);
    strike = strike with { Glyphs = glyphs, AbsoluteSpaceWidth = absoluteSpace };
    _CheckSheet(strike, budget);
    for (var i = 0; i < glyphs.Length; ++i) {
      var length = (long)((glyphs[i].Width + 7) / 8) * strike.PixelHeight;
      budget -= length;
      if (budget < 0)
        throw new InvalidDataException($"The characters up to {i} are more than the file can describe.");

      glyphs[i] = glyphs[i] with {
        Bitmap = strike.Version == 0x100
          ? _ReadRows(font, strike.PixelHeight, offsets[i], glyphs[i].Width)
          : _ReadColumns(font, strike.PixelHeight, offsets[i], glyphs[i].Width),
      };
    }

    return strike;
  }

  private static WindowsFontStrike _ReadHeader(ReadOnlySpan<byte> data) {
    switch (WindowsFontHeader.Matches(data)) {
      case false: throw new InvalidDataException("This is not a Windows font: its header makes no sense.");
      case null: throw new InvalidDataException("The font ends in its header.");
    }

    var version = _UInt16(data, 0);
    if (data.Length < WindowsFontHeader.TableStart(version))
      throw _CutOff();

    var type = _UInt16(data, WindowsFontHeader.Type);
    if ((type & WindowsFontHeader.InMemoryType) != 0)
      throw new InvalidDataException("The glyphs of this font are at an address in memory and not in the file.");

    var copyright = data.Slice(WindowsFontHeader.Copyright, WindowsFontHeader.CopyrightLength);
    var strike = new WindowsFontStrike {
      Version = version,
      Copyright = _Text(copyright),
      IsVector = (type & WindowsFontHeader.VectorType) != 0,
      TypeFlags = (ushort)(type & ~WindowsFontHeader.VectorType),
      Points = _UInt16(data, WindowsFontHeader.Points),
      VerticalResolution = _UInt16(data, WindowsFontHeader.VerticalResolution),
      HorizontalResolution = _UInt16(data, WindowsFontHeader.HorizontalResolution),
      Ascent = _UInt16(data, WindowsFontHeader.Ascent),
      InternalLeading = _UInt16(data, WindowsFontHeader.InternalLeading),
      ExternalLeading = _UInt16(data, WindowsFontHeader.ExternalLeading),
      IsItalic = data[WindowsFontHeader.Italic] != 0,
      IsUnderlined = data[WindowsFontHeader.Underline] != 0,
      IsStruckOut = data[WindowsFontHeader.StrikeOut] != 0,
      Weight = _UInt16(data, WindowsFontHeader.Weight),
      CharacterSet = data[WindowsFontHeader.CharacterSet],
      PixelWidth = _UInt16(data, WindowsFontHeader.PixelWidth),
      PixelHeight = _UInt16(data, WindowsFontHeader.PixelHeight),
      PitchAndFamily = data[WindowsFontHeader.PitchAndFamily],
      AverageWidth = _UInt16(data, WindowsFontHeader.AverageWidth),
      MaximumWidth = _UInt16(data, WindowsFontHeader.MaximumWidth),
      FirstCharacter = data[WindowsFontHeader.FirstCharacter],
      DefaultCharacter = data[WindowsFontHeader.DefaultCharacter],
      BreakCharacter = data[WindowsFontHeader.BreakCharacter],
    };

    if (version != 0x300)
      return strike;

    var flags = _UInt32(data, WindowsFontHeader.Flags);
    if (!strike.IsVector && (flags & WindowsFontHeader.OtherGlyphFlags) != 0)
      throw new InvalidDataException($"Fonts with spacing for every glyph or with colours (flags {flags:X}) were announced for Windows 3 but never supported by it, and are not read.");

    return strike with {
      Flags = flags,
      SpaceBefore = _UInt16(data, WindowsFontHeader.SpaceBefore),
      SpaceWithin = _UInt16(data, WindowsFontHeader.SpaceWithin),
      SpaceAfter = _UInt16(data, WindowsFontHeader.SpaceAfter),
    };
  }

  private static string _ReadName(ReadOnlySpan<byte> font, int field) {
    var offset = _UInt32(font, field);
    return offset == 0 ? "" : _Text(font[(int)offset..]);
  }

  private static string _Text(ReadOnlySpan<byte> data) {
    var end = data.IndexOf((byte)0);
    return Encoding.Latin1.GetString(end < 0 ? data : data[..end]);
  }

  private static int _CountOf(ReadOnlySpan<byte> data) => data[WindowsFontHeader.LastCharacter] - data[WindowsFontHeader.FirstCharacter] + 1;

  /// <summary>Reads how wide each character of a raster font is and where its bitmap starts.</summary>
  /// <param name="offsets">Pixels from the left of the picture of all characters in version 1, and bytes from the start of the font in the others.</param>
  private static WindowsFontGlyph[] _ReadWidths(ReadOnlySpan<byte> data, WindowsFontStrike strike, out uint[] offsets, out ushort absoluteSpace) {
    var glyphs = new WindowsFontGlyph[_CountOf(data)];
    offsets = new uint[glyphs.Length];
    absoluteSpace = 0;
    var table = WindowsFontHeader.TableStart(strike.Version);
    if (strike.Version == 0x100) {
      for (var i = 0; i < glyphs.Length; ++i) {
        if (strike.PixelWidth != 0) {
          offsets[i] = (uint)i * strike.PixelWidth;
          glyphs[i] = new() { Width = strike.PixelWidth };
          continue;
        }

        offsets[i] = _UInt16(data, table + i * 2);
        var next = _UInt16(data, table + i * 2 + 2);
        if (next < offsets[i])
          throw new InvalidDataException($"Character {i} ends before it starts.");

        glyphs[i] = new() { Width = (ushort)(next - offsets[i]) };
      }

      return glyphs;
    }

    var entry = strike.Version == 0x200 ? 4 : 6;
    for (var i = 0; i < glyphs.Length; ++i, table += entry) {
      glyphs[i] = new() { Width = _UInt16(data, table) };
      offsets[i] = entry == 4 ? _UInt16(data, table + 2) : _UInt32(data, table + 2);
    }

    absoluteSpace = _UInt16(data, table);
    return glyphs;
  }

  /// <summary>Cuts a character out of the picture version 1 keeps of all of them side by side.</summary>
  private static byte[] _ReadRows(ReadOnlySpan<byte> font, int height, uint left, int width) {
    var start = _UInt32(font, WindowsFontHeader.BitsOffset);
    var rowBytes = _UInt16(font, WindowsFontHeader.WidthBytes);
    if (left + (long)width > rowBytes * 8L || start + (long)rowBytes * height > font.Length)
      throw new InvalidDataException("A character lies outside the picture the font keeps of all of them.");

    var stride = (width + 7) / 8;
    var bitmap = new byte[stride * height];
    for (var y = 0; y < height; ++y) {
      var row = font.Slice((int)(start + (long)y * rowBytes), rowBytes);
      for (var x = 0; x < width; ++x) {
        var source = (int)left + x;
        if ((row[source >> 3] & (0x80 >> (source & 7))) != 0)
          bitmap[y * stride + (x >> 3)] |= (byte)(0x80 >> (x & 7));
      }
    }

    return bitmap;
  }

  /// <summary>Reads a character of versions 2 and 3, which go down the first eight pixels of all rows, then down the next.</summary>
  private static byte[] _ReadColumns(ReadOnlySpan<byte> font, int height, uint offset, int width) {
    if (width == 0)
      return [];

    var stride = (width + 7) / 8;
    var length = (long)stride * height;
    if (offset + length > font.Length)
      throw new InvalidDataException($"A character of {width}x{height} at {offset} lies outside the {font.Length} bytes of the font.");

    var stored = font.Slice((int)offset, (int)length);
    var spare = (byte)(0xFF << (stride * 8 - width));
    var bitmap = new byte[length];
    for (var column = 0; column < stride; ++column)
      for (var y = 0; y < height; ++y) {
        var value = stored[column * height + y];
        bitmap[y * stride + column] = column == stride - 1 ? (byte)(value & spare) : value;
      }

    return bitmap;
  }

  private static WindowsFontGlyph[] _ReadStrokes(ReadOnlySpan<byte> font, WindowsFontStrike strike) {
    if (strike.PixelHeight > WindowsFontHeader.LargestByteGrid || strike.MaximumWidth > WindowsFontHeader.LargestByteGrid)
      throw new InvalidDataException($"The strokes of a vector font on a grid of {strike.MaximumWidth}x{strike.PixelHeight} take two bytes a coordinate; Microsoft's documents disagree on how such a font counts its offsets, so it is not read.");

    var glyphs = new WindowsFontGlyph[_CountOf(font)];
    var table = WindowsFontHeader.TableStart(strike.Version);
    var entry = strike.PixelWidth == 0 ? 4 : 2;
    var bits = _UInt32(font, WindowsFontHeader.BitsOffset);
    for (var i = 0; i < glyphs.Length; ++i, table += entry) {
      var (start, end) = (bits + (long)_UInt16(font, table), bits + (long)_UInt16(font, table + entry));
      if (end < start || end > font.Length)
        throw new InvalidDataException($"The strokes of character {i} lie outside the font.");

      glyphs[i] = new() {
        Width = entry == 4 ? _UInt16(font, table + 2) : strike.PixelWidth,
        Strokes = _ReadPen(font[(int)start..(int)end], i),
      };
    }

    return glyphs;
  }

  private static List<WindowsFontStroke> _ReadPen(ReadOnlySpan<byte> data, int character) {
    var strokes = new List<WindowsFontStroke>(data.Length / 2);
    for (var i = 0; i < data.Length; i += 2) {
      var isPenUp = (sbyte)data[i] == sbyte.MinValue;
      if (isPenUp)
        ++i;
      if (i + 2 > data.Length)
        throw new InvalidDataException($"The strokes of character {character} end in the middle of one.");

      strokes.Add(new(isPenUp, (sbyte)data[i], (sbyte)data[i + 1]));
    }

    return strokes;
  }

  private static (int Width, int Height) _CheckSheet(WindowsFontStrike strike, long budget) {
    var (columns, rows, cell) = WindowsFontSheet.Layout(strike);
    if (cell.IsEmpty)
      throw new InvalidDataException("No character of this font has a single pixel.");

    var (width, height) = ((long)columns * cell.Width, (long)rows * cell.Height);
    return width * height / 8 <= budget
      ? ((int)width, (int)height)
      : throw new InvalidDataException($"{strike.Glyphs.Count} characters in cells of {cell.Width}x{cell.Height} are more than the file can describe.");
  }
}
