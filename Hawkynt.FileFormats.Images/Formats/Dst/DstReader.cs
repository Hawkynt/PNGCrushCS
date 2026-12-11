using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Dst;

/// <summary>Reads the stitches out of a Tajima DST embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>DstReader.py</c> and the <c>interpolate_trims</c> step of its
/// <c>EmbPattern.py</c> (MIT, see THIRD-PARTY-NOTICE.pyembroidery.txt), so the stitch list read
/// here is the one pyembroidery reads from the same bytes. It is stricter in three places, each a
/// file pyembroidery would turn into a plausible wrong design: the header has to begin with
/// <c>LA:</c>, every record has to carry the two bits DST sets in every record, and the records
/// have to finish with an end record rather than run out.
/// </remarks>
public static class DstReader {

  private const int _RecordSize = 3;

  // The byte-2 patterns, tested in the order pyembroidery tests them. Bits 0 and 1 are set in
  // every DST record, which is what the "set bits" check below relies on.
  private const byte _SetBits = 0b0000_0011;
  private const byte _EndMask = 0b1111_0011;
  private const byte _ColorChangeMask = 0b1100_0011;
  private const byte _SequinModeMask = 0b0100_0011;
  private const byte _JumpMask = 0b1000_0011;

  // pyembroidery's DST default: three jumps in a row after sewing mean a trim.
  private const int _JumpsPerTrim = 3;

  private static readonly UTF8Encoding _StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

  public static DstFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("DST file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static DstFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static DstFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static DstFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < DstFile.HeaderSize)
      throw new InvalidDataException($"Data too small for the {DstFile.HeaderSize}-byte DST header.");
    if (!LooksLikeHeader(data))
      throw new InvalidDataException("Not a DST: the header does not begin with an LA: label line followed by an ST: line.");

    var fields = ReadHeaderFields(data[..DstFile.HeaderSize]);
    var stitches = ReadRecords(data[DstFile.HeaderSize..]);
    InterpolateTrims(stitches);

    if (!DstRenderer.Sews(stitches))
      throw new InvalidDataException("DST carries no stitches.");

    var file = _Build(fields, stitches);
    if ((long)file.Width * file.Height > DstFile.MaximumCanvasPixels)
      throw new InvalidDataException(
        $"DST design spans {file.Width}x{file.Height} units, more than the {DstFile.MaximumCanvasPixels} pixels this reader draws.");

    return file;
  }

  /// <summary>Whether the bytes start the way every DST header does.</summary>
  internal static bool LooksLikeHeader(ReadOnlySpan<byte> header) {
    if (header.Length < 3 || header[0] != (byte)'L' || header[1] != (byte)'A' || header[2] != (byte)':')
      return false;

    // The label is free text, normally padded to 16; the ST: line must follow its line break.
    var limit = Math.Min(header.Length, DstFile.HeaderSize) - 3;
    for (var i = 3; i < limit; ++i) {
      var b = header[i];
      if (b is (byte)'\r' or (byte)'\n')
        return header[i + 1] == (byte)'S' && header[i + 2] == (byte)'T' && header[i + 3] == (byte)':';
      if (b < 0x20 && b != (byte)'\t')
        return false;
    }

    return false;
  }

  /// <summary>Splits the header into its <c>XX:value</c> fields the way pyembroidery does.</summary>
  /// <remarks>
  /// A field ends at CR or LF. The separator stays at the front of the next field and is trimmed
  /// off with the rest of the white space, a field of three characters or fewer is skipped, as is
  /// one that is not UTF-8, and whatever follows the last separator (the 0x1A and the padding) is
  /// never a field.
  /// </remarks>
  internal static List<KeyValuePair<string, string>> ReadHeaderFields(ReadOnlySpan<byte> header) {
    var fields = new List<KeyValuePair<string, string>>();
    var start = 0;
    for (var i = 0; i < header.Length; ++i) {
      if (header[i] is not ((byte)'\r' or (byte)'\n'))
        continue;

      var data = header[start..i];
      start = i;

      string line;
      try {
        line = _PythonStrip(_StrictUtf8.GetString(data));
      } catch (DecoderFallbackException) {
        continue;
      }

      if (line.Length > 3)
        fields.Add(new(_PythonStrip(line[..2]), _PythonStrip(line[3..])));
    }

    return fields;
  }

  /// <summary>Parses a header number, allowing the sign to be separated from the digits by padding.</summary>
  internal static bool TryParseNumber(string text, out int value)
    => int.TryParse(text.Replace(" ", string.Empty, StringComparison.Ordinal), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

  /// <summary>Decodes the stitch records into absolute positions with Y pointing down.</summary>
  internal static List<DstStitch> ReadRecords(ReadOnlySpan<byte> records) {
    var stitches = new List<DstStitch>(records.Length / _RecordSize + 1);
    var x = 0L;
    var y = 0L;
    var sequinMode = false;

    for (var at = 0; ; at += _RecordSize) {
      if (at + _RecordSize > records.Length)
        throw new InvalidDataException(
          $"DST stitch data ends after {at / _RecordSize} records without an end record; the file is truncated.");

      var b0 = records[at];
      var b1 = records[at + 1];
      var b2 = records[at + 2];
      if ((b2 & _SetBits) != _SetBits)
        throw new InvalidDataException(
          $"DST record {at / _RecordSize} (0x{b0:X2} 0x{b1:X2} 0x{b2:X2}) lacks the two bits every record sets; this is not DST stitch data.");

      if ((b2 & _EndMask) == _EndMask)
        break;

      x += DecodeDx(b0, b1, b2);
      y += DecodeDy(b0, b1, b2);
      if (x is < int.MinValue or > int.MaxValue || y is < int.MinValue or > int.MaxValue)
        throw new InvalidDataException("DST stitch coordinates overflow the supported integer range.");

      DstCommand command;
      if ((b2 & _ColorChangeMask) == _ColorChangeMask)
        command = DstCommand.ColorChange;
      else if ((b2 & _SequinModeMask) == _SequinModeMask) {
        command = DstCommand.SequinMode;
        sequinMode = !sequinMode;
      } else if ((b2 & _JumpMask) == _JumpMask)
        command = sequinMode ? DstCommand.SequinEject : DstCommand.Jump;
      else
        command = DstCommand.Stitch;

      stitches.Add(new((int)x, (int)y, command));
    }

    // pyembroidery places the end where the needle is and ignores the end record's own move.
    stitches.Add(new((int)x, (int)y, DstCommand.End));
    return stitches;
  }

  /// <summary>The X move of one record, in the balanced ternary DST spreads over its three bytes.</summary>
  internal static int DecodeDx(byte b0, byte b1, byte b2)
    => _Bit(b2, 2) * 81 - _Bit(b2, 3) * 81
       + _Bit(b1, 2) * 27 - _Bit(b1, 3) * 27
       + _Bit(b0, 2) * 9 - _Bit(b0, 3) * 9
       + _Bit(b1, 0) * 3 - _Bit(b1, 1) * 3
       + _Bit(b0, 0) - _Bit(b0, 1);

  /// <summary>The Y move of one record, negated so that it points down.</summary>
  internal static int DecodeDy(byte b0, byte b1, byte b2)
    => -(_Bit(b2, 5) * 81 - _Bit(b2, 4) * 81
         + _Bit(b1, 5) * 27 - _Bit(b1, 4) * 27
         + _Bit(b0, 5) * 9 - _Bit(b0, 4) * 9
         + _Bit(b1, 7) * 3 - _Bit(b1, 6) * 3
         + _Bit(b0, 7) - _Bit(b0, 6));

  /// <summary>
  /// Turns runs of jumps after sewing into trims and drops jump runs that go nowhere, exactly as
  /// pyembroidery's <c>interpolate_trims(3, None, True)</c> does after reading a DST.
  /// </summary>
  /// <remarks>
  /// The bookkeeping is kept as pyembroidery has it, including the state it carries across a
  /// clipped run, because the point of the conversion is to arrive at the same list.
  /// </remarks>
  internal static void InterpolateTrims(List<DstStitch> stitches) {
    var i = -1;
    var last = stitches.Count - 1;
    var x = 0;
    var y = 0;
    var jumpCount = 0;
    var jumpStart = 0;
    var jumpDx = 0L;
    var jumpDy = 0L;
    var jumping = false;
    var trimmed = true;

    while (i < last) {
      ++i;
      var stitch = stitches[i];
      var dx = stitch.X - (long)x;
      var dy = stitch.Y - (long)y;
      x = stitch.X;
      y = stitch.Y;

      switch (stitch.Command) {
        case DstCommand.Stitch or DstCommand.SequinEject:
          trimmed = false;
          jumping = false;
          break;
        case DstCommand.ColorChange or DstCommand.Trim:
          trimmed = true;
          jumping = false;
          break;
      }

      if (stitch.Command != DstCommand.Jump)
        continue;

      if (!jumping) {
        jumpDx = 0;
        jumpDy = 0;
        jumpCount = 0;
        jumpStart = i;
        jumping = true;
      }

      ++jumpCount;
      jumpDx += dx;
      jumpDy += dy;

      if (!trimmed && jumpCount == _JumpsPerTrim) {
        // A trim is inserted where the run began, at the position of the entry before it.
        var at = jumpStart == 0 ? (0, 0) : (stitches[jumpStart - 1].X, stitches[jumpStart - 1].Y);
        stitches.Insert(jumpStart, new(at.Item1, at.Item2, DstCommand.Trim));
        ++jumpStart;
        ++i;
        ++last;
        trimmed = true;
      }

      if (jumpDx != 0 || jumpDy != 0)
        continue;

      // The run came back to where it began: it moved nothing, so it is dropped.
      stitches.RemoveRange(jumpStart, i - jumpStart + 1);
      i = jumpStart - 1;
      last = stitches.Count - 1;
    }
  }

  private static DstFile _Build(List<KeyValuePair<string, string>> fields, List<DstStitch> stitches) {
    var label = "Untitled";
    string? author = null;
    string? copyright = null;
    var threads = new List<DstThread>();
    var extra = new List<KeyValuePair<string, string>>();
    int recordCount = 0, colorChanges = 0, plusX = 0, minusX = 0, plusY = 0, minusY = 0;
    int endX = 0, endY = 0, previousX = 0, previousY = 0;
    var previousFile = "******";

    foreach (var (key, value) in fields)
      switch (key) {
        case "LA": label = value; break;
        case "AU": author = value; break;
        case "CP": copyright = value; break;
        case "TC": threads.Add(_ParseThread(value)); break;
        case "ST" when TryParseNumber(value, out recordCount): break;
        case "CO" when TryParseNumber(value, out colorChanges): break;
        case "+X" when TryParseNumber(value, out plusX): break;
        case "-X" when TryParseNumber(value, out minusX): break;
        case "+Y" when TryParseNumber(value, out plusY): break;
        case "-Y" when TryParseNumber(value, out minusY): break;
        case "AX" when TryParseNumber(value, out endX): break;
        case "AY" when TryParseNumber(value, out endY): break;
        case "MX" when TryParseNumber(value, out previousX): break;
        case "MY" when TryParseNumber(value, out previousY): break;
        case "PD": previousFile = value; break;
        default: extra.Add(new(key, value)); break;
      }

    return new DstFile {
      Label = label,
      Author = author,
      Copyright = copyright,
      Threads = threads,
      ExtraFields = extra,
      Stitches = stitches,
      StatedRecordCount = recordCount,
      StatedColorChanges = colorChanges,
      StatedPlusX = plusX,
      StatedMinusX = minusX,
      StatedPlusY = plusY,
      StatedMinusY = minusY,
      StatedEndX = endX,
      StatedEndY = endY,
      PreviousEndX = previousX,
      PreviousEndY = previousY,
      PreviousFile = previousFile,
    };
  }

  /// <summary>A <c>TC:</c> value: <c>#rrggbb,description,catalog</c>.</summary>
  /// <remarks>
  /// The colour follows pyembroidery's <c>color_hex</c>: six or eight hex digits use the first six,
  /// three or four are doubled. Anything else leaves the colour black rather than refusing a file
  /// whose stitches are intact over a name it cannot read.
  /// </remarks>
  private static DstThread _ParseThread(string value) {
    var parts = value.Split(',');
    var hex = _PythonStrip(parts[0]).TrimStart('#');
    var color = hex.Length switch {
      6 or 8 => _Hex(hex[..6]),
      3 or 4 => _Hex(string.Concat(hex[0], hex[0], hex[1], hex[1], hex[2], hex[2])),
      _ => 0,
    };

    return new DstThread(
      color,
      parts.Length > 1 ? _PythonStrip(parts[1]) : string.Empty,
      parts.Length > 2 ? _PythonStrip(parts[2]) : string.Empty);
  }

  private static int _Hex(string digits)
    => int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value) ? value : 0;

  private static int _Bit(byte b, int position) => (b >> position) & 1;

  /// <summary>Python's <c>str.strip()</c>, which counts the four information separators as space too.</summary>
  private static string _PythonStrip(string text)
    => text.Trim().Trim('\x1C', '\x1D', '\x1E', '\x1F').Trim();
}
