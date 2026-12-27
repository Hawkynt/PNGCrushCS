using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using FileFormat.Embroidery;

namespace FileFormat.TajimaTbf;

/// <summary>Serializes a Tajima TBF embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>TbfWriter.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt
/// in Formats/Embroidery): the same header lines in the same widths and at the same offsets, the
/// same padding, and the same command bytes. What pyembroidery leaves to the encoder that runs
/// before its writer is done here: a move longer than a record can carry (127 units) is split into
/// equal steps, a jump of no distance is left out because the reader takes it for a trim, and a
/// trim, stop or needle change away from the needle gets a jump to it first, because those records'
/// moves are not read. A colour change is written as a change to the next needle.
/// </remarks>
public static class TajimaTbfWriter {

  /// <summary>The longest move one record makes along either axis.</summary>
  public const int MaximumStep = 127;

  /// <summary>
  /// How many threads fit between the thread list's start and the end of the header, less the two
  /// bytes that close it. pyembroidery pads a shorter list to 0x376; the "-me" samples name 99.
  /// </summary>
  public const int MaximumThreads = (TajimaTbfReader.HeaderSize - 2 - TajimaTbfReader.ThreadsPosition) / 5;

  private const int _ThreadListEnd = 0x376;
  private const byte _Stitch = 0x80;
  private const byte _Jump = 0x90;
  private const byte _Stop = 0x40;
  private const byte _Trim = 0x86;
  private const byte _NeedleSet = 0x81;
  private const byte _End = 0x8F;

  public static byte[] ToBytes(TajimaTbfFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var pattern = file.Pattern;
    if (!pattern.Sews)
      throw new ArgumentException("TBF requires at least one stitch.", nameof(file));
    if (pattern.Threads.Count > MaximumThreads)
      throw new ArgumentException($"TBF names at most {MaximumThreads} threads; this design has {pattern.Threads.Count}.", nameof(file));

    var records = new MemoryStream(pattern.Stitches.Count * 3 + 3);
    var needles = new List<byte>();
    int x = 0, y = 0;
    int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
    var recordCount = 0;
    var lastNeedle = 0;

    void Record(int dx, int dy, byte command) {
      x += dx;
      y += dy;
      minX = Math.Min(minX, x);
      minY = Math.Min(minY, y);
      maxX = Math.Max(maxX, x);
      maxY = Math.Max(maxY, y);
      records.WriteByte((byte)dx);
      records.WriteByte((byte)-dy);
      records.WriteByte(command);
      ++recordCount;
    }

    void MoveTo(int targetX, int targetY, byte command) {
      var dx = (long)targetX - x;
      var dy = (long)targetY - y;
      if (dx == 0 && dy == 0) {
        if (command == _Stitch)
          Record(0, 0, _Stitch);
        return;
      }

      var steps = Math.Max(_Steps(dx), _Steps(dy));
      long previousX = 0, previousY = 0;
      for (var step = 1L; step <= steps; ++step) {
        var reachedX = _Scaled(dx, step, steps);
        var reachedY = _Scaled(dy, step, steps);
        Record((int)(reachedX - previousX), (int)(reachedY - previousY), command);
        previousX = reachedX;
        previousY = reachedY;
      }
    }

    void Needle(int needle) {
      if (needle is < 1 or > 255)
        throw new ArgumentException($"TBF needles are numbered 1 to 255; needle {needle} cannot be written.", nameof(file));
      if (needles.Count == TajimaTbfReader.NeedleOrderLength)
        throw new ArgumentException($"TBF holds at most {TajimaTbfReader.NeedleOrderLength} needle changes.", nameof(file));

      needles.Add((byte)needle);
      lastNeedle = needle;
      Record(0, 0, _NeedleSet);
    }

    foreach (var stitch in pattern.Stitches) {
      switch (stitch.Command) {
        case EmbroideryCommand.Stitch or EmbroideryCommand.SequinEject:
          MoveTo(EmbroideryCanvas.Round(stitch.X), EmbroideryCanvas.Round(stitch.Y), _Stitch);
          continue;
        case EmbroideryCommand.Jump:
          MoveTo(EmbroideryCanvas.Round(stitch.X), EmbroideryCanvas.Round(stitch.Y), _Jump);
          continue;
        case EmbroideryCommand.Trim:
          MoveTo(EmbroideryCanvas.Round(stitch.X), EmbroideryCanvas.Round(stitch.Y), _Jump);
          Record(0, 0, _Trim);
          continue;
        case EmbroideryCommand.Stop:
          MoveTo(EmbroideryCanvas.Round(stitch.X), EmbroideryCanvas.Round(stitch.Y), _Jump);
          Record(0, 0, _Stop);
          continue;
        case EmbroideryCommand.NeedleSet:
          MoveTo(EmbroideryCanvas.Round(stitch.X), EmbroideryCanvas.Round(stitch.Y), _Jump);
          Needle(stitch.Needle);
          continue;
        case EmbroideryCommand.ColorChange:
          MoveTo(EmbroideryCanvas.Round(stitch.X), EmbroideryCanvas.Round(stitch.Y), _Jump);
          Needle(lastNeedle + 1);
          continue;
        case EmbroideryCommand.SequinMode:
          continue;
        case EmbroideryCommand.End:
          break;
        default:
          throw new ArgumentOutOfRangeException(nameof(file), $"TBF has no record for command {stitch.Command}.");
      }

      break;
    }

    Record(0, 0, _End);

    var header = new MemoryStream(TajimaTbfReader.HeaderSize);
    void Text(string text) {
      var bytes = Encoding.UTF8.GetBytes(text);
      header.Write(bytes, 0, bytes.Length);
    }

    void PadTo(int position) {
      while (header.Length < position)
        header.WriteByte((byte)' ');
    }

    Text("3.00");
    PadTo(0x80);
    Text(string.Create(CultureInfo.InvariantCulture, $"LA:{_Label(pattern.Label),-16}\r"));
    Text(string.Create(CultureInfo.InvariantCulture, $"ST:{recordCount,7}\r"));
    Text(string.Create(CultureInfo.InvariantCulture, $"CO:{needles.Count,3}\r"));
    Text(string.Create(CultureInfo.InvariantCulture, $"+X:{Math.Abs(maxX),5}\r"));
    Text(string.Create(CultureInfo.InvariantCulture, $"-X:{Math.Abs(minX),5}\r"));
    Text(string.Create(CultureInfo.InvariantCulture, $"+Y:{Math.Abs(maxY),5}\r"));
    Text(string.Create(CultureInfo.InvariantCulture, $"-Y:{Math.Abs(minY),5}\r"));
    var ax = x;
    var ay = -y;
    Text(string.Create(CultureInfo.InvariantCulture, $"AX:{(ax >= 0 ? '+' : '-')}{Math.Abs(ax),5}\r"));
    Text(string.Create(CultureInfo.InvariantCulture, $"AY:{(ay >= 0 ? '+' : '-')}{Math.Abs(ay),5}\r"));
    Text(string.Create(CultureInfo.InvariantCulture, $"TP:{"EG/",-32}\r"));
    Text("JC:3\r");
    Text("DO:");
    if (header.Length != TajimaTbfReader.NeedleOrderPosition)
      throw new ArgumentException("TBF header fields overran the needle order; use a label of at most 16 characters.", nameof(file));

    var order = new byte[TajimaTbfReader.NeedleOrderLength];
    needles.CopyTo(order);
    header.Write(order, 0, order.Length);
    Text("\r");
    Text("DA:");
    foreach (var thread in pattern.Threads) {
      header.WriteByte(TajimaTbfReader.ThreadMarker);
      header.WriteByte((byte)(thread.Color >> 16));
      header.WriteByte((byte)(thread.Color >> 8));
      header.WriteByte((byte)thread.Color);
      header.WriteByte((byte)' ');
    }

    PadTo(_ThreadListEnd);
    header.WriteByte(0x0D);
    header.WriteByte(0x1A);
    PadTo(TajimaTbfReader.HeaderSize);

    records.WriteByte(0x1A);
    var output = new byte[header.Length + records.Length];
    header.ToArray().CopyTo(output, 0);
    records.ToArray().CopyTo(output, (int)header.Length);
    return output;
  }

  /// <summary>The label, cut to the 16 characters its field holds, with line breaks and non-ASCII replaced.</summary>
  private static string _Label(string label) {
    var builder = new StringBuilder(16);
    foreach (var c in label) {
      if (builder.Length == 16)
        break;
      builder.Append(c is >= ' ' and <= '~' ? c : '_');
    }

    return builder.ToString();
  }

  private static long _Steps(long distance) => (Math.Abs(distance) + MaximumStep - 1) / MaximumStep;

  private static long _Scaled(long distance, long step, long steps) => distance * step / steps;
}
