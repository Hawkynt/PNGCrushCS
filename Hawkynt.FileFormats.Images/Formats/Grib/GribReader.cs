using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Grib;

/// <summary>Finds the messages of a GRIB file and takes them apart into sections.</summary>
internal static class GribReader {

  /// <summary>How far into a file its first message may start: bulletins have a heading.</summary>
  private const int _LARGEST_HEADING = 1024;

  private const int _SIZE_OF_FIRST = 8;
  private const int _SIZE_OF_SECOND = 16;

  /// <summary>Lengths of GRIB 1 above this are counted in units of 120 bytes, as ECMWF does for large messages.</summary>
  public const int LARGE = 0x800000;

  public const int LARGE_UNIT = 120;

  /// <summary>Finds the start of the next message, or returns -1.</summary>
  public static int Find(ReadOnlySpan<byte> data, int start) {
    while (start < data.Length) {
      var next = data[start..].IndexOf("GRIB"u8);
      if (next < 0)
        return -1;

      start += next;
      if (start + 8 <= data.Length && data[start + 7] is 1 or 2)
        return start;

      start += 4;
    }

    return -1;
  }

  /// <summary>Whether a file starts with a message, or with the heading of a bulletin and then one.</summary>
  public static bool IsGrib(ReadOnlySpan<byte> header) {
    var start = Find(header[..Math.Min(header.Length, _LARGEST_HEADING)], 0);
    return start == 0 || start > 0 && _IsHeading(header[..start]);
  }

  /// <summary>A heading of WMO's telecommunication system is text in capitals with an identifier such as <c>HPXK98 ECMG 290000</c>.</summary>
  private static bool _IsHeading(ReadOnlySpan<byte> heading) {
    foreach (var letter in heading)
      if (letter is not ((>= (byte)'0' and <= (byte)'9') or (>= (byte)'A' and <= (byte)'Z') or (byte)' ' or 1 or 3 or 10 or 13 or (byte)'*' or (byte)'#'))
        return false;

    return true;
  }

  public static GribFile FromSpan(ReadOnlySpan<byte> data) {
    var messages = new List<GribMessage>();
    var at = 0;
    for (int start; (start = Find(data, at)) >= 0;) {
      var message = _ReadMessage(data[start..], data[at..start].ToArray(), false);
      messages.Add(message);
      at = start + message.Data.Length;
    }

    return messages.Count > 0 ? new() { Messages = messages, Trailer = data[at..].ToArray() } : throw new InvalidDataException("There is no GRIB message in this file.");
  }

  /// <summary>Reads what the start of a file says about its messages, up to where it breaks off.</summary>
  public static GribFile? TryReadHeader(ReadOnlySpan<byte> header) {
    if (!IsGrib(header))
      return null;

    var messages = new List<GribMessage>();
    try {
      var at = 0;
      for (int start; (start = Find(header, at)) >= 0;) {
        var message = _ReadMessage(header[start..], [], true);
        messages.Add(message);
        at = start + message.Data.Length;
      }
    } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
      // What was seen until here counts.
    }

    return new() { Messages = messages };
  }

  private static GribMessage _ReadMessage(ReadOnlySpan<byte> data, byte[] preamble, bool isPart) {
    var edition = data[7];
    var length = edition == 1 ? _LengthOfFirst(data) : _LengthOfSecond(data);
    if (length > data.Length && !isPart)
      throw new InvalidDataException($"A GRIB message of {length} bytes breaks off after {data.Length}.");

    var bytes = data[..(int)Math.Min(length, data.Length)].ToArray();
    if (bytes.Length == length && !bytes.AsSpan().EndsWith("7777"u8))
      throw new InvalidDataException($"A GRIB message of {length} bytes does not end with 7777.");

    var message = new GribMessage(edition, bytes) { Preamble = preamble };
    var fields = new List<GribField>();
    message.Fields = fields;
    try {
      if (edition == 1)
        fields.Add(_ReadFirst(message, bytes, bytes.Length < length));
      else
        _ReadSecond(message, bytes, fields, bytes.Length < length);
    } catch (InvalidDataException) when (isPart && bytes.Length < length) {
      // The start of a file may end in the middle of a section.
    }

    return message;
  }

  private static ReadOnlyMemory<byte> _Section(byte[] message, int start, int sizeOfLength, bool isPart) {
    var length = GribNumbers.Unsigned(message, start, sizeOfLength);
    if (length <= sizeOfLength || length > message.Length - start - (isPart ? 0 : 4))
      if (!isPart || length <= sizeOfLength)
        throw new InvalidDataException($"A GRIB section at byte {start} of {message.Length} states {length} bytes.");

    return message.AsMemory(start, (int)Math.Min(length, message.Length - start));
  }

  // ------------------------------------------------------------------------------------------
  // GRIB 1
  // ------------------------------------------------------------------------------------------

  private static long _LengthOfFirst(ReadOnlySpan<byte> data) {
    var length = GribNumbers.Unsigned(data, 4, 3);
    if (length < LARGE)
      return length >= _SIZE_OF_FIRST + 4 ? length : throw new InvalidDataException($"A GRIB 1 message states {length} bytes.");

    // The data section of a large message states by how much the length was rounded up.
    var start = _StartOfData(data);
    var rounded = GribNumbers.Unsigned(data, start, 3);
    return rounded < LARGE_UNIT ? (length & LARGE - 1) * (long)LARGE_UNIT - rounded + 4 : length;
  }

  private static int _StartOfData(ReadOnlySpan<byte> data) {
    var at = _SIZE_OF_FIRST + (int)GribNumbers.Unsigned(data, _SIZE_OF_FIRST, 3);
    var flags = GribNumbers.Unsigned(data, _SIZE_OF_FIRST + 7, 1);
    if ((flags & 0x80) != 0)
      at += (int)GribNumbers.Unsigned(data, at, 3);
    if ((flags & 0x40) != 0)
      at += (int)GribNumbers.Unsigned(data, at, 3);

    return at;
  }

  private static GribField _ReadFirst(GribMessage message, byte[] bytes, bool isPart) {
    var identification = _Section(bytes, _SIZE_OF_FIRST, 3, isPart);
    var product = GribProduct.ReadFirst(identification.Span);
    var flags = identification.Span[7];
    var at = _SIZE_OF_FIRST + identification.Length;
    ReadOnlyMemory<byte> definition = default;
    if ((flags & 0x80) != 0) {
      definition = _Section(bytes, at, 3, isPart);
      at += definition.Length;
    }

    ReadOnlyMemory<byte>? bitmap = null;
    var stated = -1L;
    if ((flags & 0x40) != 0) {
      var section = _Section(bytes, at, 3, isPart);
      at += section.Length;
      if (GribNumbers.Unsigned(section.Span, 4, 2) is not 0 and var number)
        throw new NotSupportedException($"A GRIB 1 message uses the bitmap {number} of its centre, which is not in the file.");

      bitmap = section[6..];
      stated = Math.Max(0, (section.Length - 6) * 8L - section.Span[3]);
    }

    // Of a large message the length of this section stands for something else.
    var isLarge = GribNumbers.Unsigned(bytes, 4, 3) >= LARGE && GribNumbers.Unsigned(bytes, at, 3) < LARGE_UNIT;
    var data = isLarge ? bytes.AsMemory(at, Math.Max(0, bytes.Length - at - (isPart ? 0 : 4))) : _Section(bytes, at, 3, isPart);
    if (definition.IsEmpty)
      throw new NotSupportedException($"A GRIB 1 message names the grid {identification.Span[6]} of its centre, which is not in the file.");

    if (data.Length < 11 && !isPart)
      throw new InvalidDataException($"The data section of a GRIB 1 message has {data.Length} bytes.");

    if (bitmap == null && !isPart)
      stated = GribUnpacker1.CountOf(data.Span);

    return new(message, new(1, definition.Span, stated, identification.Span[4]), product, data, bitmap, default) { Identification = identification };
  }

  // ------------------------------------------------------------------------------------------
  // GRIB 2
  // ------------------------------------------------------------------------------------------

  private static long _LengthOfSecond(ReadOnlySpan<byte> data) {
    var length = (ulong)GribNumbers.Unsigned(data, 8, 4) << 32 | GribNumbers.Unsigned(data, 12, 4);
    return length is >= _SIZE_OF_SECOND + 4 and <= int.MaxValue ? (long)length : throw new InvalidDataException($"A GRIB 2 message states {length} bytes.");
  }

  private static void _ReadSecond(GribMessage message, byte[] bytes, List<GribField> fields, bool isPart) {
    int discipline = bytes[6];
    ReadOnlyMemory<byte> identification = default, local = default, product = default, packing = default;
    ReadOnlyMemory<byte>? bitmap = null, before = null;
    GribGrid? grid = null;
    var last = 0;
    for (var at = _SIZE_OF_SECOND; ;) {
      if (at == bytes.Length - 4 && !isPart)
        break;

      var section = _Section(bytes, at, 4, isPart);
      var number = (int)GribNumbers.Unsigned(section.Span, 4, 1);

      // Sections come in their order, and after the data the message goes on at any from 2 to 4.
      if (number is 0 or > 7 || number <= last && last != 7 || last == 0 && number != 1 || last == 7 && number is not (2 or 3 or 4))
        throw new InvalidDataException($"A GRIB 2 message has section {number} after {last}.");

      switch (number) {
        case 1:
          if (section.Length < 21)
            throw new InvalidDataException("The identification of a GRIB 2 message is too short.");

          identification = section;
          break;
        case 2:
          local = section;
          break;
        case 3:
          grid = new(2, section.Span);
          break;
        case 4:
          product = section;
          break;
        case 5:
          packing = section;
          break;
        case 6:
          bitmap = GribNumbers.Unsigned(section.Span, 5, 1) switch {
            0 => before = section[6..],
            254 => before ?? throw new InvalidDataException("A GRIB 2 field uses the bitmap of the one before, and there is none."),
            255 => null,
            var other => throw new NotSupportedException($"A GRIB 2 message uses the bitmap {other} of its centre, which is not in the file."),
          };
          break;
        default:
          if (grid == null || product.IsEmpty || packing.IsEmpty)
            throw new InvalidDataException("A GRIB 2 message has data without saying what they are.");

          _Add();
          break;
      }

      last = number;
      at += section.Length;

      // The start of a file is enough to know the field as soon as its packing is.
      if (isPart && at >= bytes.Length && number is 5 or 6 && grid != null && !product.IsEmpty) {
        section = default;
        _Add();
        return;
      }

      void _Add() => fields.Add(new(message, grid!, GribProduct.ReadSecond(discipline, identification.Span, product.Span), packing, bitmap, section.Length > 5 ? section[5..] : default) {
        Discipline = discipline, Identification = identification, LocalSection = local, ProductSection = product,
      });
    }

    if (last != 7)
      throw new InvalidDataException("A GRIB 2 message ends before its data.");
  }
}
