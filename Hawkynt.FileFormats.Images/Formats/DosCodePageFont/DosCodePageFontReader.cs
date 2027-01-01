using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.PcScreenFont;

namespace FileFormat.DosCodePageFont;

/// <summary>Reads files of DOS code pages, unpacking them where they are packed.</summary>
public static class DosCodePageFontReader {

  internal const int MagicSize = 8;
  internal const int HeaderSize = 23;
  internal const int EntrySize = 28;
  internal const int BodyHeaderSize = 6;
  internal const int StrikeHeaderSize = 6;
  internal const int TableSize = 2 * DosCodePageFontFile.Characters;

  internal const ushort Screen = 1;
  internal const ushort Printer = 2;

  /// <summary>The short entry of some files, which has 16 bits for the place of its body.</summary>
  private const int _ShortEntrySize = 26;

  private const int _ShortestEntry = 18;
  private const int _LongestEntry = 200;

  /// <summary>Fonts up to this many bytes are read however short the file is.</summary>
  private const long _AlwaysAllowed = 1 << 24;

  /// <summary>Beyond that, how many bytes of fonts one byte of the file may ask for. Of the files of DR DOS each asks for 4.</summary>
  private const long _MaximumExpansion = 64;

  /// <summary>Printers that early files call screens.</summary>
  private static readonly string[] _printers = ["1050", "4201", "4208", "5202"];

  internal static ReadOnlySpan<byte> FontMagic => [0xFF, (byte)'F', (byte)'O', (byte)'N', (byte)'T', (byte)' ', (byte)' ', (byte)' '];
  internal static ReadOnlySpan<byte> FontNtMagic => [0xFF, (byte)'F', (byte)'O', (byte)'N', (byte)'T', (byte)'.', (byte)'N', (byte)'T'];
  internal static ReadOnlySpan<byte> DrFontMagic => [0x7F, (byte)'D', (byte)'R', (byte)'F', (byte)'O', (byte)'N', (byte)'T', (byte)' '];

  public static DosCodePageFontFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("DOS code page font not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static DosCodePageFontFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static DosCodePageFontFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static DosCodePageFontFile FromSpan(ReadOnlySpan<byte> data)
    => PcScreenFontReader.IsGzip(data) ? _Parse(PcScreenFontReader.Unpack(data)) with { IsCompressed = true }
      : UpxProgram.Find(data) is { } program ? _Parse(program.Unpack(data))
      : _Parse(data);

  /// <summary>Whether a file that starts like this holds code pages; <c>null</c> where there is too little of it.</summary>
  internal static bool? Matches(ReadOnlySpan<byte> header) {
    if (PcScreenFontReader.IsGzip(header))
      header = PcScreenFontReader.PeekGzip(header, EntrySize + BodyHeaderSize + StrikeHeaderSize);
    else if (UpxProgram.Find(header) is { } program) {
      // The head of the packed file leaves room for only a few of its bytes in the window of the detection.
      var start = program.Peek(header, MagicSize);
      return start.Length == 0 ? null : FontMagic.StartsWith(start) || FontNtMagic.StartsWith(start) || DrFontMagic.StartsWith(start);
    }

    return _VariantOf(header) != null || _IsSingle(header) ? true : header.Length < EntrySize + BodyHeaderSize + StrikeHeaderSize ? null : false;
  }

  private static DosCodePageFontVariant? _VariantOf(ReadOnlySpan<byte> data)
    => data.StartsWith(FontMagic) ? DosCodePageFontVariant.Font
      : data.StartsWith(FontNtMagic) ? DosCodePageFontVariant.FontNt
      : data.StartsWith(DrFontMagic) ? DosCodePageFontVariant.DrFont
      : null;

  /// <summary>Whether this is an entry of a screen with a body that starts with a font 8 pixels wide.</summary>
  private static bool _IsSingle(ReadOnlySpan<byte> data) {
    if (data.Length < EntrySize + BodyHeaderSize + StrikeHeaderSize)
      return false;

    var body = data[EntrySize..];
    var (size, height, count) = (_Short(body, 4), body[6], _Short(body, 10));
    return _Short(data, 0) is >= _ShortEntrySize and <= 32 && _Short(data, 6) == Screen
      && _Short(body, 0) <= 1 && _Short(body, 2) is > 0 and <= 16
      && height > 0 && body[7] == DosCodePageFontFile.NormalWidth && _Short(body, 8) == 0 && count is 256 or 512
      && size >= StrikeHeaderSize + height * count;
  }

  private static ushort _Short(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);

  private static uint _Long(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

  private static DosCodePageFontFile _Parse(ReadOnlySpan<byte> data) {
    if (_VariantOf(data) is { } variant)
      return new _Parser(data, variant).ReadFile();
    if (!_IsSingle(data))
      throw new InvalidDataException("This is no file of DOS code pages.");

    var parser = new _Parser(data, DosCodePageFontVariant.Single);
    var page = parser.ReadEntry(0, EntrySize);
    return new() { Variant = DosCodePageFontVariant.Single, CodePages = [page], TrailingData = data[parser.End..].ToArray() };
  }

  private ref struct _Parser(ReadOnlySpan<byte> data, DosCodePageFontVariant variant) {

    private readonly ReadOnlySpan<byte> _data = data;
    private byte[] _sizes = [];
    private uint[] _starts = [];
    private long _taken;
    private long _drawn;

    /// <summary>Where the last byte that belongs to something ends.</summary>
    public int End { get; private set; }

    public DosCodePageFontFile ReadFile() {
      this._Need(HeaderSize, 0);
      if (_Short(this._data, 16) == 0 || this._data[18] != 1)
        throw new InvalidDataException("The head of the code page file does not point to its entries.");

      var head = HeaderSize;
      if (variant == DosCodePageFontVariant.DrFont) {
        this._Need(1, head);
        var sizes = this._data[head++];
        this._Need(5 * sizes, head);
        this._sizes = this._data.Slice(head, sizes).ToArray();
        this._starts = new uint[sizes];
        for (var i = 0; i < sizes; ++i)
          this._starts[i] = _Long(this._data, head + sizes + 4 * i);

        head += 5 * sizes;
      }

      var list = _Long(this._data, HeaderSize - 4);
      if (list < head)
        throw new InvalidDataException("The entries of the code page file lie inside its head.");

      this._Need(2, list);
      var pages = this._ReadEntries((int)list + 2, _Short(this._data, (int)list));
      if (pages.All(static page => page.Strikes.Count == 0))
        throw new InvalidDataException("The code page file has no fonts for a screen, so there is nothing to draw.");

      return new() {
        Variant = variant,
        CodePages = pages,
        LeadingData = this._data[head..(int)list].ToArray(),
        TrailingData = this._data[this.End..].ToArray(),
      };
    }

    private List<DosCodePage> _ReadEntries(int start, int count) {
      var pages = new List<DosCodePage>();
      if (count > 0 && !this._IsEntry(start))
        throw new InvalidDataException("The code page file has no entry where the first should be.");

      for (long entry = start; ;) {
        pages.Add(this.ReadEntry((int)entry, null));
        if (pages.Count >= count)
          return pages;

        var stored = _Long(this._data, (int)entry + 2);
        if (stored is 0 or uint.MaxValue)
          return pages;

        var next = this._Resolve(stored, entry, true);
        if (!this._IsEntry(next))
          return this._IsText(next) ? pages : throw new InvalidDataException($"The code page file has no entry at {next}, where number {pages.Count + 1} should be.");
        if (next <= entry)
          throw new InvalidDataException("An entry of the code page file leads back.");

        entry = next;
      }
    }

    /// <summary>Reads an entry and its body, which is where the entry says unless that is given.</summary>
    public DosCodePage ReadEntry(int entry, int? body) {
      var size = _Short(this._data, entry);
      var isShort = body == null && size == _ShortEntrySize;
      var head = isShort ? _ShortEntrySize : EntrySize;
      this._Need(head, entry);
      var device = Encoding.Latin1.GetString(this._data.Slice(entry + 8, 8)).TrimEnd(' ', '\0');
      var isPrinter = _Short(this._data, entry + 6) == Printer;
      var place = body ?? (isShort ? _Short(this._data, entry + 24) : this._Resolve(_Long(this._data, entry + 24), entry, false));
      this._Need(BodyHeaderSize, place);

      var start = (int)place;
      if (start < entry + _ShortEntrySize)
        throw new InvalidDataException("An entry of the code page file has its fonts in front of it.");

      var (form, count, length) = (_Short(this._data, start), _Short(this._data, start + 2), _Short(this._data, start + 4));
      start += BodyHeaderSize;
      isPrinter |= _printers.Contains(device) && length >= 2 && start + 2 <= this._data.Length && _Short(this._data, start) is 1 or 2;
      var expected = variant == DosCodePageFontVariant.DrFont ? 2 : 1;
      if (isPrinter ? expected != 1 : Math.Max(form, (ushort)1) != expected)
        throw new InvalidDataException($"Code page {_Short(this._data, entry + 16)} is of a form that does not belong into this file.");

      var page = new DosCodePage { Number = _Short(this._data, entry + 16), Device = device };
      if (isPrinter) {
        this._Need(length, start);
        this._Take(head + BodyHeaderSize + length, start + length);
        return page with { PrinterData = this._data.Slice(start, length).ToArray() };
      }

      var strikes = new DosCodePageFontStrike[count];
      this._Take(head + BodyHeaderSize, start);
      if (expected == 2)
        this._ReadShared(strikes, start);
      else
        foreach (ref var strike in strikes.AsSpan()) {
          strike = this._ReadStrikeHeader(start);
          start += StrikeHeaderSize;
          var bytes = strike.BytesPerCharacter * strike.CharacterCount;
          this._Need(bytes, start);
          strike = strike with { Bitmap = this._data.Slice(start, bytes).ToArray() };
          start += bytes;
          this._Take(StrikeHeaderSize + bytes, start);
        }

      return page with { Strikes = strikes };
    }

    /// <summary>Reads fonts whose glyphs a table takes from those all code pages share.</summary>
    private void _ReadShared(DosCodePageFontStrike[] strikes, int start) {
      if (strikes.Length > this._sizes.Length)
        throw new InvalidDataException($"A code page has {strikes.Length} fonts, but the file glyphs for {this._sizes.Length}.");

      var table = start + strikes.Length * StrikeHeaderSize;
      this._Need(TableSize, table);
      this._Take(strikes.Length * StrikeHeaderSize + TableSize, table + TableSize);
      for (var i = 0; i < strikes.Length; ++i) {
        var strike = this._ReadStrikeHeader(start + i * StrikeHeaderSize);
        var bytes = strike.BytesPerCharacter;
        if (bytes != this._sizes[i] || strike.CharacterCount > DosCodePageFontFile.Characters)
          throw new InvalidDataException($"A font of {strike.CharacterCount} characters of {strike.Width}x{strike.Height} does not fit glyphs of {this._sizes[i]} bytes.");

        var bitmap = new byte[bytes * strike.CharacterCount];
        this._drawn += bitmap.Length;
        if (this._drawn > Math.Max(_AlwaysAllowed, this._data.Length * _MaximumExpansion))
          throw new InvalidDataException("The code pages have more fonts than a file of this size can describe.");

        for (var character = 0; character < strike.CharacterCount; ++character) {
          var glyph = this._starts[i] + (long)_Short(this._data, table + 2 * character) * bytes;
          this._Need(bytes, glyph);
          this._data.Slice((int)glyph, bytes).CopyTo(bitmap.AsSpan(character * bytes));
          this.End = Math.Max(this.End, (int)glyph + bytes);
        }

        strikes[i] = strike with { Bitmap = bitmap };
      }
    }

    private readonly DosCodePageFontStrike _ReadStrikeHeader(int offset) {
      this._Need(StrikeHeaderSize, offset);
      var head = this._data.Slice(offset, StrikeHeaderSize);
      var strike = new DosCodePageFontStrike {
        Height = head[0],
        Width = head[1],
        VerticalAspect = head[2],
        HorizontalAspect = head[3],
        CharacterCount = _Short(head, 4),
      };
      return strike.BytesPerCharacter * strike.CharacterCount > 0
        ? strike
        : throw new InvalidDataException($"{strike.CharacterCount} characters of {strike.Width}x{strike.Height} are no font.");
    }

    /// <summary>Finds what a stored place means. Some files of DOS store it as segment and offset, which shows only in where it leads.</summary>
    private readonly long _Resolve(uint stored, long entry, bool isEntry) {
      var plain = variant == DosCodePageFontVariant.FontNt ? entry + stored : stored;
      if (variant != DosCodePageFontVariant.Font || this._LeadsTo(plain, isEntry))
        return plain;

      var segmented = (stored >> 16) * 16L + (ushort)stored;
      return this._LeadsTo(segmented, isEntry) ? segmented : plain;
    }

    private readonly bool _LeadsTo(long offset, bool isEntry) => isEntry ? this._IsEntry(offset) : this._IsBody(offset);

    private readonly bool _IsEntry(long offset)
      => offset >= 0 && offset <= this._data.Length - _ShortEntrySize
         && _Short(this._data, (int)offset) is >= _ShortestEntry and <= _LongestEntry
         && _Short(this._data, (int)offset + 6) is Screen or Printer;

    private readonly bool _IsBody(long offset)
      => offset >= 0 && offset <= this._data.Length - BodyHeaderSize
         && _Short(this._data, (int)offset) <= 2 && _Short(this._data, (int)offset + 2) is > 0 and <= byte.MaxValue;

    private readonly bool _IsText(long offset) {
      if (offset < 0 || offset > this._data.Length - MagicSize)
        return false;

      foreach (var value in this._data.Slice((int)offset, MagicSize))
        if (value is not (>= 0x20 and < 0x7F or (byte)'\t' or (byte)'\r' or (byte)'\n' or 0x1A))
          return false;

      return true;
    }

    /// <summary>Counts bytes that belong to something. Entries that share them could make far more of a file than it holds.</summary>
    private void _Take(int bytes, int end) {
      this._taken += bytes;
      if (this._taken > this._data.Length)
        throw new InvalidDataException("The entries of the code page file take more bytes than there are.");

      this.End = Math.Max(this.End, end);
    }

    private readonly void _Need(long count, long offset) {
      if (offset < 0 || offset > this._data.Length - count)
        throw new InvalidDataException($"The code page file is cut off: {count} bytes at {offset} lie outside of its {this._data.Length}.");
    }
  }
}
