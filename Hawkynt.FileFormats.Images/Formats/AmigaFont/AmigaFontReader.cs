using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.PcScreenFont;

namespace FileFormat.AmigaFont;

/// <summary>Reads fonts of AmigaOS, from the contents file with its folder or from the file of a single size.</summary>
public static class AmigaFontReader {

  internal const ushort Contents = 0x0F00;
  internal const ushort TaggedContents = 0x0F02;
  internal const ushort OutlineContents = 0x0F03;
  internal const int ContentsHeaderSize = 4;
  internal const int PathSize = 256;
  internal const int EntrySize = PathSize + 4;
  internal const int TagSize = 8;

  internal const uint HunkHeader = 0x3F3;
  internal const uint HunkCode = 0x3E9;
  internal const uint HunkData = 0x3EA;
  internal const uint HunkRelocations = 0x3EC;
  internal const uint HunkEnd = 0x3F2;
  internal const int HunkStart = 32;

  internal const ushort FontId = 0x0F80;
  internal const int FontIdOffset = 18;
  internal const int RevisionOffset = 20;
  internal const int NameOffset = 26;
  internal const int NameSize = 32;
  internal const int FontOffset = 78;
  internal const int ColorOffset = 110;
  internal const int ColorsPointerOffset = 118;
  internal const int PlanesPointerOffset = 122;
  internal const int MostPlanes = 8;
  internal const int ColorFontSize = PlanesPointerOffset + 4 * MostPlanes;

  private const int _MostColors = 256;

  /// <summary>Sheets up to this many bytes are drawn however short the file is.</summary>
  private const long _AlwaysAllowed = 1 << 21;

  /// <summary>Beyond that, how many bytes of the sheet one byte of the file may ask for.</summary>
  private const long _MaximumExpansion = 64;

  /// <summary>Reads a font with all sizes that are there, or a single size.</summary>
  public static AmigaFontFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Amiga font not found.", file.FullName);

    var data = File.ReadAllBytes(file.FullName);
    return _IsContents(data) ? _ReadContents(data, file) : FromSpan(data);
  }

  public static AmigaFontFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static AmigaFontFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads the file of a single size. A contents file has no glyphs and needs <see cref="FromFile"/>.</summary>
  public static AmigaFontFile FromSpan(ReadOnlySpan<byte> data)
    => _IsContents(data)
      ? throw new InvalidDataException("The contents file of an Amiga font has its glyphs in a folder beside it and must be opened by its path.")
      : new() { IsSizeFile = true, Sizes = [ReadSize(data)] };

  /// <summary>Whether a file that starts like this is a font; <c>null</c> where there is too little of it.</summary>
  internal static bool? Matches(ReadOnlySpan<byte> header) {
    if (header.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(header) == HunkHeader)
      return header.Length < HunkStart + FontIdOffset + 2
        ? null
        : BinaryPrimitives.ReadUInt16BigEndian(header[(HunkStart + FontIdOffset)..]) == FontId;

    if (!_IsContents(header) || header.Length <= ContentsHeaderSize || header[2] == 0 && header[3] == 0)
      return false;

    // Two bytes are little to go by, so a path of letters has to follow: a folder and a file.
    var path = header[ContentsHeaderSize..Math.Min(header.Length, ContentsHeaderSize + PathSize)];
    var end = path.IndexOf((byte)0);
    var text = end < 0 ? path : path[..end];
    foreach (var letter in text)
      if (letter < ' ' || letter is >= 0x7F and < 0xA0)
        return false;

    return text.IndexOf((byte)'/') > 0 ? true : end < 0 && path.Length < PathSize ? null : false;
  }

  private static bool _IsContents(ReadOnlySpan<byte> data)
    => data.Length >= 2 && BinaryPrimitives.ReadUInt16BigEndian(data) is Contents or TaggedContents or OutlineContents;

  #region contents file

  private static AmigaFontFile _ReadContents(ReadOnlySpan<byte> data, FileInfo file) {
    var kind = BinaryPrimitives.ReadUInt16BigEndian(data);
    if (kind == OutlineContents)
      throw new InvalidDataException("The font is an outline font, which has no bitmaps.");
    if (data.Length < ContentsHeaderSize)
      throw new InvalidDataException("The contents file of the font ends in its head.");

    var count = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
    var sizes = new List<AmigaFontSize>();
    var skipped = new List<string>();
    var known = new Dictionary<string, AmigaFontSize>();
    for (var i = 0; i < count; ++i) {
      var start = ContentsHeaderSize + i * EntrySize;
      var entry = start < data.Length ? data[start..Math.Min(data.Length, start + EntrySize)] : [];
      var end = entry[..Math.Min(entry.Length, PathSize)].IndexOf((byte)0);
      if (end < 0 || entry.Length < EntrySize && i < count - 1)
        throw new InvalidDataException($"The contents file of the font ends in entry {i + 1} of {count}.");

      var path = Encoding.Latin1.GetString(entry[..end]);
      if (!known.TryGetValue(path, out var size)) {
        if (_FindSize(file, path) is not { } found) {
          skipped.Add(path);
          continue;
        }

        known.Add(path, size = _ReadSize(File.ReadAllBytes(found.FullName)));
      }

      // Some fonts have a size whose glyphs have no width.
      if (size.Cell.IsEmpty) {
        skipped.Add(path);
        continue;
      }

      sizes.Add(size with { FileName = path, Tags = kind == TaggedContents ? _ReadTags(entry, end) : [] });
    }

    return sizes.Count == 0
      ? throw new FileNotFoundException($"None of the {count} sizes that the font names is beside it with anything to draw.", file.FullName)
      : new() { Sizes = sizes, SkippedFiles = skipped };
  }

  private static List<AmigaFontTag> _ReadTags(ReadOnlySpan<byte> entry, int pathEnd) {
    var tags = new List<AmigaFontTag>();
    if (entry.Length < PathSize)
      return tags;

    var count = BinaryPrimitives.ReadUInt16BigEndian(entry[(PathSize - 2)..]);
    var start = PathSize - count * TagSize;
    if (count > 0 && start <= pathEnd)
      throw new InvalidDataException($"A size of the font has {count} tags, which are more than fit behind its path.");

    for (var i = 0; i < count - 1; ++i, start += TagSize)
      tags.Add(new(BinaryPrimitives.ReadUInt32BigEndian(entry[start..]), BinaryPrimitives.ReadUInt32BigEndian(entry[(start + 4)..])));

    return tags;
  }

  /// <summary>Whether a path stays below the folder it starts in.</summary>
  internal static bool IsInside(string path)
    => path.Split('/').All(static part => part is not ("" or "." or "..") && !part.AsSpan().ContainsAny("\\:\0"));

  /// <summary>Finds the file of a size where the font says, or else in a folder named like the contents file, or right beside it.</summary>
  private static FileInfo? _FindSize(FileInfo contents, string path) {
    var name = path[(path.LastIndexOf('/') + 1)..];
    return _Find(contents.Directory!, path)
      ?? _Find(contents.Directory!, $"{Path.GetFileNameWithoutExtension(contents.Name)}/{name}")
      ?? _Find(contents.Directory!, name);
  }

  /// <summary>Finds a file by its path, whose letters may differ in case.</summary>
  private static FileInfo? _Find(DirectoryInfo folder, string path) {
    if (!IsInside(path))
      return null;

    var options = new EnumerationOptions { MatchType = MatchType.Simple, AttributesToSkip = FileAttributes.None };
    var parts = path.Split('/');
    for (var i = 0; i < parts.Length; ++i) {
      if (!folder.Exists)
        return null;

      var part = parts[i];
      var found = folder.EnumerateFileSystemInfos("*", options)
        .Where(entry => entry is DirectoryInfo == i < parts.Length - 1 && entry.Name.Equals(part, StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(entry => entry.Name == part)
        .ThenBy(static entry => entry.Name, StringComparer.Ordinal)
        .FirstOrDefault();
      switch (found) {
        case FileInfo file:
          return file;
        case DirectoryInfo next:
          folder = next;
          break;
        default:
          return null;
      }
    }

    return null;
  }

  #endregion

  #region size file

  /// <summary>Reads the file of a single size, which has to have something to draw.</summary>
  internal static AmigaFontSize ReadSize(ReadOnlySpan<byte> data)
    => _ReadSize(data) is { Cell.IsEmpty: false } size
      ? size
      : throw new InvalidDataException("The font has no glyph with any pixels.");

  private static AmigaFontSize _ReadSize(ReadOnlySpan<byte> data) {
    var hunk = _ReadHunk(data);
    var font = hunk[FontOffset..];
    var (first, last) = (font[12], font[13]);
    var size = new AmigaFontSize {
      Name = _ReadName(hunk.Slice(NameOffset, NameSize)),
      Revision = BinaryPrimitives.ReadUInt16BigEndian(hunk[RevisionOffset..]),
      Height = BinaryPrimitives.ReadUInt16BigEndian(font),
      Styles = (AmigaFontStyles)font[2],
      Traits = (AmigaFontTraits)font[3],
      NominalWidth = BinaryPrimitives.ReadUInt16BigEndian(font[4..]),
      Baseline = BinaryPrimitives.ReadUInt16BigEndian(font[6..]),
      BoldSmear = BinaryPrimitives.ReadUInt16BigEndian(font[8..]),
      FirstCharacter = first,
      LastCharacter = last,
      BytesPerRow = BinaryPrimitives.ReadUInt16BigEndian(font[18..]),
    };
    if (last < first)
      throw new InvalidDataException($"The last character of the font, {last}, is in front of the first, {first}.");

    uint[] planes = [BinaryPrimitives.ReadUInt32BigEndian(font[14..])];
    if (size.Styles.HasFlag(AmigaFontStyles.Color)) {
      size = size with { Colors = _ReadColors(hunk) };
      planes = new uint[hunk[ColorOffset + 2]];
      for (var i = 0; i < planes.Length; ++i)
        planes[i] = BinaryPrimitives.ReadUInt32BigEndian(hunk[(PlanesPointerOffset + 4 * i)..]);
    }

    var bitmaps = new byte[planes.Length][];
    for (var i = 0; i < planes.Length; ++i)
      bitmaps[i] = _Slice(hunk, planes[i], (long)size.BytesPerRow * size.Height, "bitmap").ToArray();

    var tables = _ReadTables(hunk, size, font);
    return _CheckSheet(tables with { Planes = bitmaps }, data.Length);
  }

  private static ReadOnlySpan<byte> _ReadHunk(ReadOnlySpan<byte> data) {
    if (data.Length < HunkStart || BinaryPrimitives.ReadUInt32BigEndian(data) != HunkHeader)
      throw new InvalidDataException("An Amiga font starts with the head of a program file.");
    if (BinaryPrimitives.ReadUInt32BigEndian(data[4..]) != 0
        || BinaryPrimitives.ReadUInt32BigEndian(data[8..]) != 1
        || BinaryPrimitives.ReadUInt64BigEndian(data[12..]) != 0
        || BinaryPrimitives.ReadUInt32BigEndian(data[24..]) is not (HunkCode or HunkData))
      throw new InvalidDataException("An Amiga font is a program file with a single hunk of code or data.");

    var length = (BinaryPrimitives.ReadUInt32BigEndian(data[28..]) & 0x3FFFFFFFL) * 4;
    if (length > data.Length - HunkStart)
      throw new InvalidDataException($"The font needs {length} bytes, but only {data.Length - HunkStart} are there.");

    var hunk = data.Slice(HunkStart, (int)length);
    return length < ColorOffset || BinaryPrimitives.ReadUInt16BigEndian(hunk[FontIdOffset..]) != FontId
      ? throw new InvalidDataException("The program file holds no Amiga font.")
      : hunk;
  }

  private static string _ReadName(ReadOnlySpan<byte> field) {
    var end = field.IndexOf((byte)0);
    return Encoding.Latin1.GetString(end < 0 ? field : field[..end]);
  }

  private static AmigaFontColors _ReadColors(ReadOnlySpan<byte> hunk) {
    if (hunk.Length < ColorFontSize)
      throw new InvalidDataException("The colour font ends in its head.");

    var head = hunk[ColorOffset..];
    if (head[2] is 0 or > MostPlanes)
      throw new InvalidDataException($"A colour font has 1 to {MostPlanes} planes, not {head[2]}.");

    return new() {
      Kinds = (AmigaFontColorKinds)BinaryPrimitives.ReadUInt16BigEndian(head),
      ForegroundColor = head[3],
      LowestColor = head[4],
      HighestColor = head[5],
      PlanePick = head[6],
      PlaneOnOff = head[7],
      ColorTable = _ReadColorTable(hunk, BinaryPrimitives.ReadUInt32BigEndian(hunk[ColorsPointerOffset..])),
    };
  }

  private static ushort[] _ReadColorTable(ReadOnlySpan<byte> hunk, uint pointer) {
    if (pointer == 0)
      return [];

    var head = _Slice(hunk, pointer, 8, "colours");
    var count = Math.Min((int)BinaryPrimitives.ReadUInt16BigEndian(head[2..]), _MostColors);
    return count == 0 ? [] : _ReadNumbers(_Slice(hunk, BinaryPrimitives.ReadUInt32BigEndian(head[4..]), 2L * count, "colours"));
  }

  private static AmigaFontSize _ReadTables(ReadOnlySpan<byte> hunk, AmigaFontSize size, ReadOnlySpan<byte> font) {
    Span<uint> starts = [
      BinaryPrimitives.ReadUInt32BigEndian(font[20..]),
      BinaryPrimitives.ReadUInt32BigEndian(font[24..]),
      BinaryPrimitives.ReadUInt32BigEndian(font[28..]),
      BinaryPrimitives.ReadUInt32BigEndian(font[14..]),
    ];

    // Some fonts have no entry for missing characters; what follows belongs to another table then.
    var count = size.CharacterCount + 1;
    for (var i = 0; i < 3; ++i) {
      if (starts[i] == 0)
        continue;

      var end = starts[i] + (long)count * (i == 0 ? 4 : 2);
      var isCut = end > hunk.Length;
      foreach (var other in starts)
        isCut |= other > starts[i] && other < end;

      if (!isCut)
        continue;

      --count;
      break;
    }

    var numbers = _ReadNumbers(_Slice(hunk, starts[0], 4L * count, "places of the glyphs"));
    var places = new AmigaFontPlace[count];
    for (var i = 0; i < count; ++i)
      places[i] = new(numbers[2 * i], numbers[2 * i + 1]);

    return size with {
      Places = places,
      Spacing = _ReadSigned(hunk, starts[1], count, "spacing"),
      Kerning = _ReadSigned(hunk, starts[2], count, "kerning"),
    };
  }

  /// <remarks>Some fonts end one or two numbers too early; those count as 0.</remarks>
  private static short[]? _ReadSigned(ReadOnlySpan<byte> hunk, uint start, int count, string what) {
    if (start == 0)
      return null;

    var there = Math.Clamp((hunk.Length - (long)start) / 2, Math.Max(0, count - 2), count);
    var numbers = _ReadNumbers(_Slice(hunk, start, 2 * there, what));
    Array.Resize(ref numbers, count);
    return Array.ConvertAll(numbers, static number => unchecked((short)number));
  }

  private static ushort[] _ReadNumbers(ReadOnlySpan<byte> data) {
    var numbers = new ushort[data.Length / 2];
    for (var i = 0; i < numbers.Length; ++i)
      numbers[i] = BinaryPrimitives.ReadUInt16BigEndian(data[(2 * i)..]);

    return numbers;
  }

  private static ReadOnlySpan<byte> _Slice(ReadOnlySpan<byte> hunk, uint start, long length, string what)
    => start + length > hunk.Length
      ? throw new InvalidDataException($"The {what} of the font, {length} bytes at {start}, lie outside of its {hunk.Length} bytes.")
      : hunk.Slice((int)start, (int)length);

  /// <summary>Refuses fonts whose sheet is out of all proportion to the file.</summary>
  private static AmigaFontSize _CheckSheet(AmigaFontSize size, int length) {
    // At most 17 rows of 16 cells, each below 2^17 pixels wide and 2^16 high.
    var (width, height) = size.SheetSize;
    return (long)width * height / (size.Colors == null ? 8 : 1) > Math.Max(_AlwaysAllowed, length * _MaximumExpansion)
      ? throw new InvalidDataException($"A sheet of {width}x{height} pixels is more than {length} bytes can describe.")
      : size;
  }

  #endregion
}
