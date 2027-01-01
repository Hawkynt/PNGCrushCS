using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.PcScreenFont;

namespace FileFormat.DosCodePageFont;

/// <summary>Writes files of DOS code pages in the form they state.</summary>
public static class DosCodePageFontWriter {

  private const int _DeviceLength = 8;

  public static byte[] ToBytes(DosCodePageFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _Validate(file);

    using var output = new MemoryStream();
    switch (file.Variant) {
      case DosCodePageFontVariant.Single:
        _WriteEntry(output, file.CodePages[0], file.Variant, true, false);
        break;
      case DosCodePageFontVariant.DrFont:
        _WriteShared(output, file);
        break;
      default:
        _WriteHead(output, file, []);
        for (var i = 0; i < file.CodePages.Count; ++i)
          _WriteEntry(output, file.CodePages[i], file.Variant, i == file.CodePages.Count - 1, file.TrailingData.Length > 0);

        break;
    }

    output.Write(file.TrailingData);
    return file.IsCompressed ? PcScreenFontWriter.Pack(output) : output.ToArray();
  }

  private static void _Validate(DosCodePageFontFile file) {
    if (file.CodePages.Count is 0 or > ushort.MaxValue || file.CodePages.All(static page => page.Strikes.Count == 0))
      throw new ArgumentException("A code page file needs at least one font for a screen.", nameof(file));
    if (file.Variant == DosCodePageFontVariant.Single && (file.CodePages.Count != 1 || file.LeadingData.Length > 0))
      throw new ArgumentException("A file without a head holds a single code page and nothing in front of it.", nameof(file));

    foreach (var page in file.CodePages)
      _Validate(page);

    if (file.Variant != DosCodePageFontVariant.DrFont)
      return;

    var sizes = file.CodePages[0].Strikes;
    if (sizes.Count > byte.MaxValue || sizes.Any(static strike => strike.Width > DosCodePageFontFile.NormalWidth || strike.CharacterCount > DosCodePageFontFile.Characters))
      throw new ArgumentException("DRFONT holds up to 255 fonts for a code page, with 256 characters at most 8 pixels wide.", nameof(file));
    if (file.CodePages.Any(page => page.PrinterData != null || !page.Strikes.Select(static strike => strike.Height).SequenceEqual(sizes.Select(static strike => strike.Height))))
      throw new ArgumentException("In DRFONT each code page has fonts for a screen, of the same heights in the same order.", nameof(file));
  }

  private static void _Validate(DosCodePage page) {
    if (page.Device.Length > _DeviceLength || page.Device.Any(static letter => letter > 'ÿ'))
      throw new ArgumentException($"'{page.Device}' is no name of a device, which has up to 8 characters of one byte.");
    if (page.PrinterData is { } data) {
      if (page.Strikes.Count > 0 || data.Length is < 4 or > ushort.MaxValue)
        throw new ArgumentException($"Code page {page.Number} is for a printer and needs 4 to 65535 bytes for it and no fonts.");

      return;
    }

    var size = 0L;
    foreach (var strike in page.Strikes) {
      var bytes = (long)strike.BytesPerCharacter * strike.CharacterCount;
      if (bytes == 0 || strike.Bitmap.Length != bytes)
        throw new ArgumentException($"{strike.CharacterCount} characters of {strike.Width}x{strike.Height} take {bytes} bytes, not {strike.Bitmap.Length}, and no font may be empty.");

      size += DosCodePageFontReader.StrikeHeaderSize + bytes;
    }

    if (page.Strikes.Count > ushort.MaxValue || size > ushort.MaxValue)
      throw new ArgumentException($"The fonts of code page {page.Number} take {size} bytes, more than the 65535 the format can state.");
  }

  private static void _WriteHead(MemoryStream output, DosCodePageFontFile file, ReadOnlySpan<byte> extension) {
    output.Write(file.Variant switch {
      DosCodePageFontVariant.Font => DosCodePageFontReader.FontMagic,
      DosCodePageFontVariant.FontNt => DosCodePageFontReader.FontNtMagic,
      DosCodePageFontVariant.DrFont => DosCodePageFontReader.DrFontMagic,
      _ => throw new ArgumentException($"There is no form {file.Variant} of code page files.", nameof(file)),
    });
    output.Write(stackalloc byte[8]);
    _Write(output, 1);
    output.WriteByte(1);
    _WriteLong(output, DosCodePageFontReader.HeaderSize + extension.Length + file.LeadingData.Length);
    output.Write(extension);
    output.Write(file.LeadingData);
    _Write(output, file.CodePages.Count);
  }

  private static void _WriteEntry(MemoryStream output, DosCodePage page, DosCodePageFontVariant variant, bool isLast, bool hasText) {
    var length = page.PrinterData?.Length ?? page.Strikes.Sum(static strike => DosCodePageFontReader.StrikeHeaderSize + strike.Bitmap.Length);
    var end = DosCodePageFontReader.EntrySize + DosCodePageFontReader.BodyHeaderSize + length;
    _WriteEntryHead(output, page, variant, isLast && !hasText && variant != DosCodePageFontVariant.FontNt ? null : end);
    _WriteBodyHead(output, 1, page.PrinterData == null ? page.Strikes.Count : 1, length);
    output.Write(page.PrinterData ?? []);
    foreach (var strike in page.Strikes) {
      _WriteStrikeHead(output, strike);
      output.Write(strike.Bitmap);
    }
  }

  /// <param name="next">How far the next entry is from this one, or <c>null</c> if there is none.</param>
  private static void _WriteEntryHead(MemoryStream output, DosCodePage page, DosCodePageFontVariant variant, int? next) {
    var start = variant == DosCodePageFontVariant.FontNt ? 0 : (int)output.Position;
    _Write(output, DosCodePageFontReader.EntrySize);
    _WriteLong(output, next is { } distance ? start + distance : 0);
    _Write(output, page.PrinterData == null ? DosCodePageFontReader.Screen : DosCodePageFontReader.Printer);
    output.Write(Encoding.Latin1.GetBytes(page.Device.PadRight(_DeviceLength)));
    _Write(output, page.Number);
    output.Write(stackalloc byte[6]);
    _WriteLong(output, start + DosCodePageFontReader.EntrySize);
  }

  private static void _WriteBodyHead(MemoryStream output, int form, int count, int length) {
    _Write(output, form);
    _Write(output, count);
    _Write(output, length);
  }

  private static void _WriteStrikeHead(MemoryStream output, DosCodePageFontStrike strike) {
    output.Write([strike.Height, strike.Width, strike.VerticalAspect, strike.HorizontalAspect]);
    _Write(output, strike.CharacterCount);
  }

  /// <summary>Writes <c>DRFONT</c>: characters that look the same in all sizes share their glyphs.</summary>
  private static void _WriteShared(MemoryStream output, DosCodePageFontFile file) {
    var heights = file.CodePages[0].Strikes.Select(static strike => strike.Height).ToArray();
    var glyphs = Array.ConvertAll(heights, static _ => new MemoryStream());
    var numbers = new Dictionary<string, ushort>();
    var tables = new ushort[file.CodePages.Count][];
    for (var i = 0; i < tables.Length; ++i) {
      var strikes = file.CodePages[i].Strikes;
      tables[i] = new ushort[DosCodePageFontFile.Characters];
      for (var character = 0; character < strikes.Max(static strike => strike.CharacterCount); ++character) {
        var looks = strikes.Select(strike => _Character(strike, character)).ToArray();
        var key = string.Concat(looks.Select(Convert.ToHexString));
        if (!numbers.TryGetValue(key, out var number)) {
          if (numbers.Count > ushort.MaxValue)
            throw new ArgumentException("DRFONT has room for 65536 different glyphs.", nameof(file));

          numbers.Add(key, number = (ushort)numbers.Count);
          for (var size = 0; size < looks.Length; ++size)
            glyphs[size].Write(looks[size]);
        }

        tables[i][character] = number;
      }
    }

    var body = heights.Length * DosCodePageFontReader.StrikeHeaderSize;
    var entry = DosCodePageFontReader.EntrySize + DosCodePageFontReader.BodyHeaderSize + body + DosCodePageFontReader.TableSize;
    var extension = new byte[1 + 5 * heights.Length];
    extension[0] = (byte)heights.Length;
    heights.CopyTo(extension, 1);
    var start = DosCodePageFontReader.HeaderSize + extension.Length + file.LeadingData.Length + 2 + (long)entry * tables.Length;
    for (var size = 0; size < heights.Length; ++size) {
      BinaryPrimitives.WriteUInt32LittleEndian(extension.AsSpan(1 + heights.Length + 4 * size), checked((uint)start));
      start += glyphs[size].Length;
    }

    _WriteHead(output, file, extension);
    for (var i = 0; i < tables.Length; ++i) {
      _WriteEntryHead(output, file.CodePages[i], file.Variant, i == tables.Length - 1 ? null : entry);
      _WriteBodyHead(output, 2, heights.Length, body);
      foreach (var strike in file.CodePages[i].Strikes)
        _WriteStrikeHead(output, strike);
      foreach (var number in tables[i])
        _Write(output, number);
    }

    foreach (var size in glyphs)
      size.WriteTo(output);
  }

  /// <summary>A character of a font, blank where the font has fewer.</summary>
  private static byte[] _Character(DosCodePageFontStrike strike, int character)
    => character < strike.CharacterCount ? strike.Bitmap.AsSpan(character * strike.Height, strike.Height).ToArray() : new byte[strike.Height];

  private static void _Write(MemoryStream output, int value) {
    output.WriteByte((byte)value);
    output.WriteByte((byte)(value >> 8));
  }

  private static void _WriteLong(MemoryStream output, int value) {
    _Write(output, value);
    _Write(output, value >> 16);
  }
}
