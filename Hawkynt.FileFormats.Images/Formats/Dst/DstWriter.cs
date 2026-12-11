using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Dst;

/// <summary>Serializes a Tajima DST embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>DstWriter.py</c> (MIT, see THIRD-PARTY-NOTICE.pyembroidery.txt):
/// the same header lines in the same widths, the same balanced-ternary record encoding, and a trim
/// written as the same three jumps out and back. Two things pyembroidery leaves to a normalisation
/// pass before its writer runs are done here instead: a move longer than one record can carry is
/// split into equal steps, and a colour change, sequin toggle or trim that is not where the needle
/// already is gets a jump to it first, because those records carry no move of their own.
/// <para/>
/// The header extents are measured, not taken from the model: the records written are read back
/// the way <see cref="DstReader"/> reads them and the frame of that stitch list is what the header
/// states, so the header and a full decode of the file always agree. <c>+Y</c> is the reach upward
/// and <c>-Y</c> downward, as every file of the sample corpus has it; pyembroidery's writer states
/// the two the other way round.
/// </remarks>
public static class DstWriter {

  private const int _ThreadLineLength = 13; // "TC:#rrggbb,,\r"
  private const int _FixedFieldsLength = 11 + 7 + 4 * 9 + 2 * 10 + 2 * 10 + 10; // ST CO ±X ±Y AX AY MX MY PD
  private const byte _EndOfText = 0x1A;

  private const byte _JumpFlags = 0b1000_0011;
  private const byte _StitchFlags = 0b0000_0011;
  private const byte _ColorChangeRecord = 0b1100_0011;
  private const byte _SequinModeRecord = 0b0100_0011;
  private const byte _EndRecord = 0b1111_0011;

  /// <summary>How many <c>TC:</c> lines with no name fit in the header beside a label.</summary>
  public static int ThreadCapacity(string label)
    => (DstFile.HeaderSize - _LabelLine(label).Length - _FixedFieldsLength - 1) / _ThreadLineLength;

  public static byte[] ToBytes(DstFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!DstRenderer.Sews(file))
      throw new ArgumentException("DST requires at least one stitch.", nameof(file));

    var records = _Records(file, out var recordCount, out var colorChanges);

    // The stitch list exactly as a reader will see it, so the header can describe that.
    var seen = DstReader.ReadRecords(records);
    DstReader.InterpolateTrims(seen);
    var measured = new DstFile { Stitches = seen };
    var end = seen[^1];

    var header = new StringBuilder();
    header.Append(_LabelLine(file.Label));
    header.Append(CultureInfo.InvariantCulture, $"ST:{recordCount,7}\r");
    header.Append(CultureInfo.InvariantCulture, $"CO:{colorChanges,3}\r");
    header.Append(CultureInfo.InvariantCulture, $"+X:{measured.MaxX,5}\r");
    header.Append(CultureInfo.InvariantCulture, $"-X:{-measured.MinX,5}\r");
    header.Append(CultureInfo.InvariantCulture, $"+Y:{-measured.MinY,5}\r");
    header.Append(CultureInfo.InvariantCulture, $"-Y:{measured.MaxY,5}\r");
    header.Append(_Signed("AX", end.X));
    header.Append(_Signed("AY", -end.Y));
    header.Append(_Signed("MX", file.PreviousEndX));
    header.Append(_Signed("MY", file.PreviousEndY));
    header.Append(CultureInfo.InvariantCulture, $"PD:{_Clean(file.PreviousFile),6}\r");

    if (file.Author != null)
      header.Append("AU:").Append(_Clean(file.Author)).Append('\r');
    if (file.Copyright != null)
      header.Append("CP:").Append(_Clean(file.Copyright)).Append('\r');
    foreach (var thread in file.Threads)
      header.Append(CultureInfo.InvariantCulture,
        $"TC:#{(thread.Color >> 16) & 0xFF:x2}{(thread.Color >> 8) & 0xFF:x2}{thread.Color & 0xFF:x2},{_CleanField(thread.Description)},{_CleanField(thread.Catalog)}\r");
    foreach (var (key, value) in file.ExtraFields)
      header.Append(_Clean(key)).Append(':').Append(_Clean(value)).Append('\r');

    var text = Encoding.UTF8.GetBytes(header.ToString());
    if (text.Length + 1 > DstFile.HeaderSize)
      throw new ArgumentException(
        $"DST header fields need {text.Length + 1} bytes and the header holds {DstFile.HeaderSize}; name fewer threads or shorter fields.", nameof(file));

    var output = new byte[DstFile.HeaderSize + records.Length];
    text.CopyTo(output, 0);
    output[text.Length] = _EndOfText;
    output.AsSpan(text.Length + 1, DstFile.HeaderSize - text.Length - 1).Fill((byte)' ');
    records.CopyTo(output, DstFile.HeaderSize);
    return output;
  }

  private static byte[] _Records(DstFile file, out int recordCount, out int colorChanges) {
    using var stream = new MemoryStream(file.Stitches.Count * 3 + 3);
    var x = 0;
    var y = 0;
    var sequinMode = false;
    colorChanges = 0;

    void Record(int dx, int dy, byte flags) {
      _Encode(stream, dx, dy, flags);
    }

    void MoveTo(int targetX, int targetY, DstCommand command, bool always) {
      if (command == DstCommand.Jump && sequinMode)
        throw new ArgumentException("DST cannot jump while sequin mode is on: the record would read back as a sequin drop.", nameof(file));
      if (command == DstCommand.SequinEject && !sequinMode)
        throw new ArgumentException("DST can drop a sequin only while sequin mode is on.", nameof(file));

      var dx = (long)targetX - x;
      var dy = (long)targetY - y;
      if (dx == 0 && dy == 0) {
        if (always)
          Record(0, 0, command == DstCommand.Stitch ? _StitchFlags : _JumpFlags);
        return;
      }

      var steps = Math.Max(_Steps(dx), _Steps(dy));
      var flags = command == DstCommand.Stitch ? _StitchFlags : _JumpFlags;
      var previousX = 0L;
      var previousY = 0L;
      for (var step = 1L; step <= steps; ++step) {
        var reachedX = _Scaled(dx, step, steps);
        var reachedY = _Scaled(dy, step, steps);
        Record((int)(reachedX - previousX), (int)(reachedY - previousY), flags);
        previousX = reachedX;
        previousY = reachedY;
      }

      x = targetX;
      y = targetY;
    }

    foreach (var stitch in file.Stitches) {
      switch (stitch.Command) {
        case DstCommand.Stitch or DstCommand.Jump or DstCommand.SequinEject:
          MoveTo(stitch.X, stitch.Y, stitch.Command, always: true);
          continue;

        case DstCommand.Trim:
          MoveTo(stitch.X, stitch.Y, DstCommand.Jump, always: false);
          if (sequinMode)
            throw new ArgumentException("DST cannot trim while sequin mode is on: its trim is a run of jumps.", nameof(file));
          // pyembroidery's trim_at = 3: out two, back four, out two.
          Record(2, 2, _JumpFlags);
          Record(-4, -4, _JumpFlags);
          Record(2, 2, _JumpFlags);
          continue;

        case DstCommand.ColorChange:
          MoveTo(stitch.X, stitch.Y, sequinMode ? DstCommand.SequinEject : DstCommand.Jump, always: false);
          Record(0, 0, _ColorChangeRecord);
          ++colorChanges;
          continue;

        case DstCommand.SequinMode:
          MoveTo(stitch.X, stitch.Y, sequinMode ? DstCommand.SequinEject : DstCommand.Jump, always: false);
          Record(0, 0, _SequinModeRecord);
          sequinMode = !sequinMode;
          continue;

        case DstCommand.End:
          break;

        default:
          throw new ArgumentOutOfRangeException(nameof(file), $"DST has no record for command {stitch.Command}.");
      }

      break;
    }

    Record(0, 0, _EndRecord);
    recordCount = checked((int)(stream.Length / 3));
    return stream.ToArray();
  }

  /// <summary>One record, as pyembroidery's <c>encode_record</c> builds it.</summary>
  private static void _Encode(Stream stream, int x, int y, byte flags) {
    byte b0 = 0, b1 = 0, b2 = flags;
    if (flags is _JumpFlags or _StitchFlags) {
      y = -y; // DST's Y points up.

      _Digit(ref x, 81, ref b2, 2, 3);
      _Digit(ref x, 27, ref b1, 2, 3);
      _Digit(ref x, 9, ref b0, 2, 3);
      _Digit(ref x, 3, ref b1, 0, 1);
      _Digit(ref x, 1, ref b0, 0, 1);
      if (x != 0)
        throw new InvalidOperationException("A DST record cannot move more than 121 units along X.");

      _Digit(ref y, 81, ref b2, 5, 4);
      _Digit(ref y, 27, ref b1, 5, 4);
      _Digit(ref y, 9, ref b0, 5, 4);
      _Digit(ref y, 3, ref b1, 7, 6);
      _Digit(ref y, 1, ref b0, 7, 6);
      if (y != 0)
        throw new InvalidOperationException("A DST record cannot move more than 121 units along Y.");
    }

    stream.WriteByte(b0);
    stream.WriteByte(b1);
    stream.WriteByte(b2);
  }

  /// <summary>
  /// Takes one balanced-ternary digit of weight <paramref name="weight"/> off <paramref name="value"/>.
  /// </summary>
  /// <remarks>
  /// pyembroidery's thresholds: a digit is used once the remainder is more than half its weight,
  /// which leaves the smaller weights able to carry the rest.
  /// </remarks>
  private static void _Digit(ref int value, int weight, ref byte target, int plusBit, int minusBit) {
    var half = weight / 2;
    if (value > half) {
      target |= (byte)(1 << plusBit);
      value -= weight;
    }

    if (value < -half) {
      target |= (byte)(1 << minusBit);
      value += weight;
    }
  }

  private static long _Steps(long delta) => (Math.Abs(delta) + DstFile.MaximumStep - 1) / DstFile.MaximumStep;

  private static long _Scaled(long delta, long step, long steps)
    => (long)Math.Round((double)delta * step / steps, MidpointRounding.AwayFromZero);

  private static string _LabelLine(string label) => $"LA:{_Clean(label),-16}\r";

  private static string _Signed(string key, int value)
    => string.Create(CultureInfo.InvariantCulture, $"{key}:{(value >= 0 ? '+' : '-')}{Math.Abs((long)value),5}\r");

  /// <summary>A field value with nothing in it that would end the field early.</summary>
  private static string _Clean(string? value) {
    if (string.IsNullOrEmpty(value))
      return string.Empty;

    var builder = new StringBuilder(value.Length);
    foreach (var c in value)
      builder.Append(c < ' ' || c == '\x7F' ? ' ' : c);
    return builder.ToString();
  }

  /// <summary>A <c>TC:</c> sub-field, which a comma would split.</summary>
  private static string _CleanField(string? value) => _Clean(value).Replace(',', ' ');
}
