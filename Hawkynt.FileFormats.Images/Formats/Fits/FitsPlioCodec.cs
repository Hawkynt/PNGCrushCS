using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Fits;

/// <summary>The PLIO_1 tile codec: IRAF's pixel-list "line list" run-length code for non-negative integer masks.</summary>
/// <remarks>
/// Converted from CFITSIO's <c>pliocomp.c</c> (prototype by Doug Tody, NRAO, machine-translated from
/// IRAF SPP by f2c; NASA licence, see THIRD-PARTY-NOTICE.Cfitsio.txt). A line list is a sequence of
/// 16-bit words, each a 4-bit opcode and 12 bits of data: runs of zeros, runs of the current
/// value, single pixels, and changes of the current value by a delta or to a new 24-bit value.
/// The first seven words are a header; word 3 is -100 to mark the long form, whose length is in
/// words 4 and 5 and whose first instruction follows word 2.
/// </remarks>
internal static class FitsPlioCodec {

  /// <summary>The largest value a line list can hold.</summary>
  internal const int MaximumValue = (1 << 24) - 1;

  /// <summary>Expands a line list into <paramref name="output"/>; pixels the list does not reach are zero.</summary>
  internal static void Decode(ReadOnlySpan<short> list, Span<long> output) {
    output.Clear();
    if (list.Length < 3)
      throw new InvalidDataException("PLIO_1 line list is shorter than its header.");


    int length, first;
    if (_Word(list, 3) > 0) {
      length = _Word(list, 3);
      first = 4;
    } else {
      if (list.Length < 5)
        throw new InvalidDataException("PLIO_1 line list is shorter than its header.");
      length = (_Word(list, 5) << 15) + _Word(list, 4);
      first = _Word(list, 2) + 1;
    }

    var npix = output.Length;
    if (npix == 0 || length <= 0)
      return;

    var op = 0;
    var x1 = 1;
    var pv = 1;
    for (var ip = first; ip <= length; ++ip) {
      var word = _Word(list, ip);
      var opcode = word / 4096;
      var data = word & 4095;
      switch (opcode) {
        case 0 or 4 or 5: {
          // A run of zeros (0), of the current value (4), or of zeros ending in the current value (5).
          var x2 = x1 + data - 1;
          var i2 = Math.Min(x2, npix);
          var count = i2 - Math.Max(x1, 1) + 1;
          if (count > 0) {
            output.Slice(op, count).Fill(opcode == 4 ? pv : 0);
            if (opcode == 5 && i2 == x2)
              output[op + count - 1] = pv;
            op += count;
          }
          x1 = x2 + 1;
          break;
        }
        case 1:
          // A new current value: 12 low bits here, the high bits in the next word.
          pv = (_Word(list, ip + 1) << 12) + data;
          ++ip;
          break;
        case 2:
          pv += data;
          break;
        case 3:
          pv -= data;
          break;
        case 6 or 7:
          // Change the current value and emit it as a single pixel.
          pv += opcode == 6 ? data : -data;
          if (x1 >= 1 && x1 <= npix)
            output[op++] = pv;
          ++x1;
          break;
      }

      if (x1 > npix)
        break;
    }
  }

  /// <summary>One-based word access, as the line list format numbers its words.</summary>
  private static int _Word(ReadOnlySpan<short> list, int index) => index >= 1 && index <= list.Length
    ? list[index - 1]
    : throw new InvalidDataException("PLIO_1 line list ends inside an instruction.");

  /// <summary>Codes <paramref name="pixels"/> as a line list.</summary>
  /// <exception cref="NotSupportedException">A pixel is negative or above 2^24 - 1.</exception>
  internal static short[] Encode(ReadOnlySpan<long> pixels) {
    var npix = pixels.Length;
    if (npix == 0)
      return [];
    foreach (var value in pixels)
      if (value is < 0 or > MaximumValue)
        throw new NotSupportedException($"PLIO_1 holds only values from 0 to {MaximumValue}; the tile has {value}.");

    var list = new List<short> { 0, 7, -100, 0, 0, 0, 0 };

    var pv = Math.Max(0, (int)pixels[0]);
    var nv = 0;
    var x1 = 1;
    var iz = 1;
    var hi = 1;
    for (var ip = 1; ip <= npix; ++ip) {
      if (ip < npix) {
        nv = Math.Max(0, (int)pixels[ip]);
        if (nv == pv)
          continue;
        if (pv == 0) {
          // The end of a run of zeros: the next run starts here.
          pv = nv;
          x1 = ip + 1;
          continue;
        }
      } else if (pv == 0)
        x1 = npix + 1;

      // Flush the run [x1, ip] of value pv and the zeros [iz, x1) before it.
      var np = ip - x1 + 1;
      var nz = x1 - iz;
      var finished = false;
      if (pv > 0) {
        var dv = pv - hi;
        if (dv != 0) {
          hi = pv;
          if (Math.Abs(dv) > 4095) {
            list.Add((short)((pv & 4095) + 4096));
            list.Add((short)(pv / 4096));
          } else {
            list.Add((short)(dv < 0 ? -dv + 12288 : dv + 8192));
            if (np == 1 && nz == 0) {
              // A single pixel straight after the change: fold it into the change instruction.
              list[^1] = (short)(list[^1] | 16384);
              finished = true;
            }
          }
        }
      }

      if (!finished && nz > 0) {
        for (; nz > 0; nz -= 4095)
          list.Add((short)Math.Min(4095, nz));
        if (np == 1 && pv > 0) {
          // A single pixel straight after zeros: turn the last zero run into "zeros then pv".
          list[^1] = (short)(list[^1] + 20481);
          finished = true;
        }
      }

      if (!finished)
        for (; np > 0; np -= 4095)
          list.Add((short)(Math.Min(4095, np) + 16384));

      x1 = ip + 1;
      iz = x1;
      pv = nv;
    }

    var words = list.Count;
    list[3] = (short)(words % 32768);
    list[4] = (short)(words / 32768);
    return [.. list];
  }
}
